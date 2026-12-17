using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using HotChocolate.Execution;
using HotChocolate.Fusion.Converters;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Planning.Partitioners;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Types;
using HotChocolate.Fusion.Types.Directives;
using HotChocolate.Fusion.Types.Metadata;
using HotChocolate.Fusion.Types.Rewriters;
using HotChocolate.Language;
using HotChocolate.Language.Visitors;
using HotChocolate.Types;
using ArgumentNode = HotChocolate.Language.ArgumentNode;
using IValueNode = HotChocolate.Language.IValueNode;
using NameNode = HotChocolate.Language.NameNode;

namespace HotChocolate.Fusion.Planning;

public sealed partial class OperationPlanner
{
    private const string ReservedVariableNamePrefix = "__fusion_";

    private readonly FusionSchemaDefinition _schema;
    private readonly OperationCompiler _operationCompiler;
    private readonly MergeSelectionSetRewriter _mergeRewriter;
    private readonly SelectionSetPartitioner _partitioner;
    private readonly SelectionSetByTypePartitioner _selectionSetByTypePartitioner;
    private readonly NodeFieldSelectionSetPartitioner _nodeFieldSelectionSetPartitioner;
    private readonly SourceSchemaNodeCandidateResolver _sourceSchemaNodeCandidateResolver;
    private readonly OperationPlannerOptions _options;
    private readonly IPolicyResolver _policyResolver;
    private readonly FrozenSet<string>? _protectedFieldNames;
    private bool? _schemaHasDivergentInterfaceFields;

    public OperationPlanner(
        FusionSchemaDefinition schema,
        OperationCompiler operationCompiler,
        IPolicyResolver policyResolver)
        : this(schema, operationCompiler, OperationPlannerOptions.Default, policyResolver)
    {
    }

    public OperationPlanner(
        FusionSchemaDefinition schema,
        OperationCompiler operationCompiler,
        OperationPlannerOptions options,
        IPolicyResolver policyResolver)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(operationCompiler);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(policyResolver);

        _schema = schema;
        _operationCompiler = operationCompiler;
        _mergeRewriter = new MergeSelectionSetRewriter(schema);
        _partitioner = new SelectionSetPartitioner(schema);
        _selectionSetByTypePartitioner = new SelectionSetByTypePartitioner(schema);
        _nodeFieldSelectionSetPartitioner = new NodeFieldSelectionSetPartitioner(schema);
        _sourceSchemaNodeCandidateResolver = new SourceSchemaNodeCandidateResolver(schema);
        _options = options;
        _policyResolver = policyResolver;

        if (schema.Features.Get<FusionPolicyUsage>() is { IsUsed: true })
        {
            _protectedFieldNames = CollectProtectedFieldNames(schema);
        }
    }

    public static Version Version { get; } = new(2, 20, 0);

    private static FrozenSet<string> CollectProtectedFieldNames(FusionSchemaDefinition schema)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);

        foreach (var type in schema.Types)
        {
            if (type is not FusionComplexTypeDefinition complexType)
            {
                continue;
            }

            foreach (var field in complexType.Fields)
            {
                if (field.HasPolicy)
                {
                    names.Add(field.Name);
                }
            }
        }

        return names.ToFrozenSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Collects the names that start with <c>__fusion_</c> of the variables that the operation
    /// declares or uses.
    /// </summary>
    private static FrozenSet<string> CollectReservedVariableNames(
        OperationDefinitionNode operationDefinition)
    {
        HashSet<string>? names = null;
        var nodes = new Stack<ISyntaxNode>();
        nodes.Push(operationDefinition);

        while (nodes.TryPop(out var node))
        {
            if (node is VariableNode variable)
            {
                var name = variable.Name.Value;

                if (name.StartsWith(ReservedVariableNamePrefix, StringComparison.Ordinal))
                {
                    names ??= [with(StringComparer.Ordinal)];
                    names.Add(name);
                }

                continue;
            }

            foreach (var child in node.GetNodes())
            {
                nodes.Push(child);
            }
        }

        return names is null
#if NET9_0_OR_GREATER
            ? []
#else
            ? FrozenSet<string>.Empty
#endif
            : names.ToFrozenSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Gets the requirement IDs that variable names of the form
    /// <c>__fusion_{id}_{argument}</c> use.
    /// </summary>
    private static FrozenSet<uint> GetReservedRequirementIds(FrozenSet<string> variableNames)
    {
        HashSet<uint>? requirementIds = null;

        foreach (var variableName in variableNames)
        {
            var suffix = variableName.AsSpan(ReservedVariableNamePrefix.Length);
            var separator = suffix.IndexOf('_');

            if (separator > 0
                && uint.TryParse(
                    suffix[..separator],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var requirementId))
            {
                requirementIds ??= [];
                requirementIds.Add(requirementId);
            }
        }

        return requirementIds is null
#if NET9_0_OR_GREATER
            ? []
#else
            ? FrozenSet<uint>.Empty
#endif
            : requirementIds.ToFrozenSet();
    }

    internal OperationPlannerOptions Options => _options;

    /// <summary>
    /// Creates an operation plan for the given operation definition.
    /// </summary>
    /// <param name="id">The unique identifier for operation.</param>
    /// <param name="hash">The hash of the operation document.</param>
    /// <param name="shortHash">The short hash of the operation document.</param>
    /// <param name="operationDefinition">The operation definition to create a plan for.</param>
    /// <param name="cancellationToken">A token that can be used to cancel planning.</param>
    /// <returns>The operation plan.</returns>
    public OperationPlan CreatePlan(
        string id,
        string hash,
        string shortHash,
        OperationDefinitionNode operationDefinition,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentException.ThrowIfNullOrEmpty(hash);
        ArgumentException.ThrowIfNullOrEmpty(shortHash);
        ArgumentNullException.ThrowIfNull(operationDefinition);

        // We make sire that the cancellation token is observed right at the beginning of the method,
        // so that if the caller passed in an already canceled token we don't do any unnecessary work.
        cancellationToken.ThrowIfCancellationRequested();

        var eventSource = PlannerEventSource.Log;
        var eventSourceEnabled = eventSource.IsEnabled();
        var operationType = operationDefinition.Operation.ToString();
        var rootSelectionCount = operationDefinition.SelectionSet.Selections.Count;
        var startedAt = eventSourceEnabled ? Stopwatch.GetTimestamp() : 0L;
        var budget = new PlanningBudget(_options, eventSourceEnabled);
        var searchSpace = 0;
        var expandedNodes = 0;
        var stepCount = 0;

        if (eventSourceEnabled)
        {
            eventSource.PlanStart(id, operationType, rootSelectionCount);
        }

        try
        {
            var reservedVariableNames = CollectReservedVariableNames(operationDefinition);
            var reservedRequirementIds = GetReservedRequirementIds(reservedVariableNames);
            var policyContext = _protectedFieldNames is null
                ? null
                : new PolicyPlanContext(
                    _policyResolver,
                    _protectedFieldNames,
                    reservedVariableNames);

            // Interface fields whose ownership diverges across concrete types (for example after an
            // @override) are expanded into per-concrete inline fragments up front. This runs before
            // the defer split so deferred selections carry the expansion too, and before selection
            // set indexing so the synthesized fragments receive stable ids like any query-authored
            // fragment (the lookup requirement inlining later resolves ids against this operation).
            // The __typename injection for abstract selections runs after planning and naturally
            // covers the expanded fragments. The schema-level guard skips the walk entirely for the
            // common case where no interface field diverges.
            if (SchemaHasDivergentInterfaceFields())
            {
                operationDefinition = ExpandDivergentInterfaceFields(
                    operationDefinition,
                    _schema.GetOperationType(operationDefinition.Operation));
            }

            // Split deferred selections into a main operation and incremental
            // plan descriptors before planning.
            ImmutableArray<DeliveryGroup> deliveryGroups = [];
            ImmutableArray<IncrementalPlan> incrementalPlans = [];
            DeferSplitResult? deferSplit = null;
            DeferPartitioningResult? partitioning = null;
            var mainOperationDefinition = operationDefinition;

            if (_options.EnableDefer && DeferOperationRewriter.HasDeferDirective(operationDefinition))
            {
                // The partitioner walks the original AST once and hands every
                // @defer fragment a canonical DeliveryGroup instance (with Id,
                // Path and IfVariable populated). The rewriter consumes the
                // same instances so its per-set grouping and the compiler's
                // later Selection._deliveryGroups entries share object identity.
                var deferConditions = new DeferConditionCollection(_operationCompiler.MaxAllowedDeferConditions);
                partitioning = DeferPartitioner.Partition(operationDefinition, deferConditions);

                var rewriter = new DeferOperationRewriter(_options.InlineUnlabeledDeferFragments);
                var splitResult = rewriter.Split(operationDefinition, partitioning);

                if (!splitResult.IncrementalPlanDescriptors.IsEmpty)
                {
                    deferSplit = splitResult;
                    mainOperationDefinition = splitResult.MainOperation;
                }
            }

            // We first need to create an index to keep track of the logical selections
            // sets before we can branch them. This allows us to inline requirements later
            // into the right place.
            var index = SelectionSetIndexer.Create(mainOperationDefinition);

            // Next, we create the seed plan with a set of initial work items exploring the root selection set.
            var (node, selectionSet) = mainOperationDefinition.Operation switch
            {
                OperationType.Query => CreateQueryPlanBase(
                    mainOperationDefinition,
                    shortHash,
                    index,
                    reservedRequirementIds),
                OperationType.Mutation => CreateMutationPlanBase(
                    mainOperationDefinition,
                    shortHash,
                    index,
                    reservedRequirementIds),
                OperationType.Subscription => CreateSubscriptionPlanBase(
                    mainOperationDefinition,
                    shortHash,
                    index,
                    reservedRequirementIds),
                _ => throw new ArgumentOutOfRangeException()
            };

            var internalOperationDefinition = mainOperationDefinition;
            ImmutableList<PlanStep> planSteps = [];

            // The backlog is only empty for pure introspection queries, which the
            // gateway serves directly without planning against any source schema.
            if (!node.Backlog.IsEmpty)
            {
                var possiblePlans = new PlanQueue(_schema);

                if (mainOperationDefinition.Operation == OperationType.Subscription
                    && TryResolveEventStream(selectionSet, out var subscriptionField))
                {
                    var eventStreamPlan = PlanEventStreamSubscription(
                        id,
                        node,
                        subscriptionField,
                        budget,
                        cancellationToken);

                    internalOperationDefinition = eventStreamPlan.InternalOperationDefinition;
                    planSteps = eventStreamPlan.Steps;
                    searchSpace = eventStreamPlan.SearchSpace;
                    expandedNodes = eventStreamPlan.ExpandedNodes;
                    stepCount = eventStreamPlan.StepCount;
                }
                else
                {
                    // Enqueue a seed plan per candidate schema, each represents a possible plan branch.
                    foreach (var (schemaName, resolutionCost) in _schema.GetPossibleSchemas(selectionSet))
                    {
                        possiblePlans.Enqueue(
                            node with
                            {
                                SchemaName = schemaName,
                                ResolutionCost = resolutionCost
                            });
                    }
                }

                if (planSteps.IsEmpty)
                {
                    // For plans that cannot be branched we simply enqueue the plan node.
                    // This often happens when we have computed fields like `node` which will be
                    // expanded later.
                    if (possiblePlans.Count < 1)
                    {
                        possiblePlans.Enqueue(node);
                    }

                    // Now that we have seeded the possible plans we can start planning.
                    var plan = Plan(id, possiblePlans, budget, cancellationToken);

                    if (!plan.HasValue)
                    {
                        throw new InvalidOperationException("No possible plan was found.");
                    }

                    internalOperationDefinition = plan.Value.InternalOperationDefinition;
                    planSteps = plan.Value.Steps;
                    searchSpace = plan.Value.SearchSpace;
                    expandedNodes = plan.Value.ExpandedNodes;
                    stepCount = plan.Value.StepCount;
                }

                internalOperationDefinition =
                    AddTypeNameToAbstractSelections(
                        internalOperationDefinition,
                        _schema.GetOperationType(mainOperationDefinition.Operation));
            }

            // Prepare incremental plans before the root operation is compiled
            // so parent-scope requirements are represented in the root plan.
            PlanContextGraph? deferContextGraph = null;
            ImmutableArray<DeferRoutingState> deferRoutingStates = [];

            if (deferSplit.HasValue && partitioning is not null)
            {
                deliveryGroups = partitioning.AllDeliveryGroups;

                deferContextGraph = PlanContextGraph.Create(
                    planSteps,
                    index,
                    internalOperationDefinition);

                deferRoutingStates = RouteIncrementalPlans(
                    id,
                    deferSplit.Value,
                    deferContextGraph,
                    reservedRequirementIds,
                    budget,
                    cancellationToken);

                // Any parent-scope transformations applied while routing
                // defer requirements flow back into the root step list and
                // the root internal operation definition that compile and
                // the execution tree builder consume below.
                planSteps = deferContextGraph.RootSteps;
                internalOperationDefinition = deferContextGraph.RootInternalOperation;

                // A descriptor whose deferred output turned out to be fully redundant with
                // data the enclosing scope already fetches is routed without producing an
                // incremental plan (see TryAbsorbFullyRedundantDefer); its own delivery
                // group(s) must not surface as a pending entry with nothing to complete it.
                if (deferRoutingStates.Length < deferSplit.Value.IncrementalPlanDescriptors.Length)
                {
                    var usedDeliveryGroupIds = new HashSet<int>();
                    foreach (var routingState in deferRoutingStates)
                    {
                        foreach (var group in routingState.Descriptor.DeliveryGroupSet)
                        {
                            usedDeliveryGroupIds.Add(group.Id);
                        }
                    }

                    var filteredDeliveryGroups = ImmutableArray.CreateBuilder<DeliveryGroup>(
                        usedDeliveryGroupIds.Count);
                    foreach (var group in deliveryGroups)
                    {
                        if (usedDeliveryGroupIds.Contains(group.Id))
                        {
                            filteredDeliveryGroups.Add(group);
                        }
                    }

                    deliveryGroups = filteredDeliveryGroups.ToImmutable();
                }
            }

            // Use the latest root operation definition after deferred planning.
            var operation = _operationCompiler.Compile(id, hash, shortHash, internalOperationDefinition);

            if (deferContextGraph is not null)
            {
                incrementalPlans = BuildIncrementalPlans(
                    id,
                    hash,
                    shortHash,
                    deferRoutingStates,
                    deferContextGraph,
                    policyContext,
                    cancellationToken);
            }

            var operationPlan = BuildExecutionPlan(
                operation,
                mainOperationDefinition,
                planSteps,
                deliveryGroups,
                incrementalPlans,
                searchSpace,
                expandedNodes,
                planSteps.NextId(),
                policyContext,
                cancellationToken);

            if (eventSourceEnabled)
            {
                var elapsed = Stopwatch.GetElapsedTime(startedAt);
                eventSource.PlanStop(
                    id,
                    (long)elapsed.TotalMilliseconds,
                    searchSpace,
                    expandedNodes,
                    stepCount);
            }

            return operationPlan;
        }
        catch (Exception ex)
        {
            if (eventSourceEnabled)
            {
                var elapsed = Stopwatch.GetElapsedTime(startedAt);
                eventSource.PlanError(
                    id,
                    operationType,
                    ex.GetType().FullName ?? ex.GetType().Name,
                    (long)elapsed.TotalMilliseconds);
            }

            throw;
        }
    }

    /// <summary>
    /// Determines whether the step-dependency graph of the given plan steps contains a cycle.
    /// The graph is derived by inverting each step's dependents, then traversed depth-first.
    /// </summary>
    private static bool HasCyclicStepDependencies(ImmutableList<PlanStep> steps)
    {
        Dictionary<int, List<int>>? dependencies = null;

        foreach (var step in steps)
        {
            if (step is OperationPlanStep operationStep)
            {
                foreach (var dependentId in operationStep.Dependents)
                {
                    dependencies ??= [];

                    if (!dependencies.TryGetValue(dependentId, out var list))
                    {
                        list = [];
                        dependencies[dependentId] = list;
                    }

                    list.Add(operationStep.Id);
                }
            }
        }

        if (dependencies is null)
        {
            return false;
        }

        var visited = new HashSet<int>();
        var stack = new HashSet<int>();

        foreach (var stepId in dependencies.Keys)
        {
            if (HasCycle(stepId, dependencies, visited, stack))
            {
                return true;
            }
        }

        return false;

        static bool HasCycle(
            int stepId,
            Dictionary<int, List<int>> dependencies,
            HashSet<int> visited,
            HashSet<int> stack)
        {
            if (stack.Contains(stepId))
            {
                return true;
            }

            if (!visited.Add(stepId))
            {
                return false;
            }

            stack.Add(stepId);

            if (dependencies.TryGetValue(stepId, out var deps))
            {
                foreach (var dep in deps)
                {
                    if (HasCycle(dep, dependencies, visited, stack))
                    {
                        return true;
                    }
                }
            }

            stack.Remove(stepId);
            return false;
        }
    }

    private PlanResult? Plan(
        string operationId,
        PlanQueue possiblePlans,
        PlanningBudget budget,
        CancellationToken cancellationToken)
    {
        var eventSource = PlannerEventSource.Log;
        var emitPlannerEvents = budget.EmitPlannerEvents;
        var searchSpace = possiblePlans.Count;
        var expandedNodes = 0;

        // The seeded queue is checked before any plan is expanded.
        budget.EnsureQueueSize(operationId, searchSpace);

        // TryBuildGreedyCompletePlan quickly builds one full plan by always choosing the currently
        // cheapest next option at each step.
        //
        // It gives the planner an initial best known complete cost, so the main search can skip branches
        // that are already worse. If it cannot finish a full plan, it returns null and the planner
        // continues without that early shortcut.
        var bestCompletePlan = TryBuildGreedyCompletePlan(operationId, possiblePlans, budget, cancellationToken);

        // A plan whose step-dependency graph is cyclic cannot be scheduled, so it must never win.
        // We discard a cyclic greedy plan here and reject cyclic candidates during the search below.
        if (bestCompletePlan is not null && HasCyclicStepDependencies(bestCompletePlan.Steps))
        {
            bestCompletePlan = null;
        }

        var bestCompletePlanCost = bestCompletePlan?.PathCost ?? double.PositiveInfinity;
        var bestSurvivingStepCount = -1;

        while (possiblePlans.TryDequeue(out var current, out _))
        {
            // we evaluate the cancellationToken at the beginning of each plan evaluation loop,
            // so that we throw ones a request was canceled so that no unnecessary work is done.
            cancellationToken.ThrowIfCancellationRequested();

            expandedNodes++;
            var possiblePlansCount = possiblePlans.Count;
            searchSpace = Math.Max(possiblePlansCount, searchSpace);

            // before we get into another planning iteration, we check if we have
            // exceeded the planning time or expanded node guardrail and throw if so.
            budget.CountExpansion(operationId);

            var backlog = current.Backlog;

            if (emitPlannerEvents)
            {
                eventSource.PlanDequeue(
                    operationId,
                    expandedNodes,
                    possiblePlansCount,
                    backlog.IsEmpty ? "Complete" : FormatWorkItemName(backlog.Peek()),
                    current.SchemaName);
            }

            // Skip plans whose best-case cost exceeds the best complete plan.
            // Plans of equal cost continue to the tie-break.
            if (current.BestCaseCost > bestCompletePlanCost)
            {
                continue;
            }

            if (backlog.IsEmpty)
            {
                // Reject candidates whose step-dependency graph is cyclic; they cannot be scheduled.
                if (HasCyclicStepDependencies(current.Steps))
                {
                    continue;
                }

                // We found a complete plan. Keep it if it is cheaper than the current best plan.
                // If cost is the same, use a deterministic tie-break so results stay stable.
                var completeCost = current.PathCost;

                if (completeCost < bestCompletePlanCost
                    || (completeCost.Equals(bestCompletePlanCost)
                        && bestCompletePlan is not null
                        && ComparePlansForTieBreak(current, bestCompletePlan, ref bestSurvivingStepCount) < 0))
                {
                    bestCompletePlan = current;
                    bestCompletePlanCost = completeCost;
                    bestSurvivingStepCount = -1;
                }

                continue;
            }

            // The backlog represents the tasks we have to complete to build out
            // the current possible plan. It's not guaranteed that this plan will work
            // out or that it is efficient.
            backlog = current.Backlog.Pop(out var workItem);
            var queueCountBeforeExpansion = possiblePlans.Count;

            switch (workItem)
            {
                case OperationWorkItem { Kind: OperationWorkItemKind.Root } wi:
                    PlanRootSelections(wi, current, backlog, possiblePlans);
                    break;

                case OperationWorkItem { Kind: OperationWorkItemKind.Lookup, Lookup: { } lookup } wi:
                    PlanLookupSelections(wi, lookup, current, backlog, possiblePlans);
                    break;

                case FieldRequirementWorkItem { Lookup: null } wi:
                    PlanInlineFieldWithRequirements(
                        wi,
                        current,
                        possiblePlans,
                        backlog);
                    break;

                case FieldRequirementWorkItem wi:
                    PlanFieldWithRequirement(
                        wi,
                        wi.Lookup,
                        current,
                        possiblePlans,
                        backlog);
                    break;

                case NodeFieldWorkItem wi:
                    PlanNode(wi, current, possiblePlans, backlog);
                    break;

                case NodeLookupWorkItem { Lookup: { } lookup } wi:
                    PlanNodeLookup(wi, lookup, current, possiblePlans, backlog);
                    break;

                default:
                    throw new NotSupportedException(
                        "The work item type is not supported.");
            }

            // after we have expanded the current plan node into possible next steps,
            // we check how many new plans we have created and if we have exceeded
            // the guardrails for generated options per work item and queue size.
            var queueCountAfterExpansion = possiblePlans.Count;
            searchSpace = Math.Max(queueCountAfterExpansion, searchSpace);
            budget.EnsureGeneratedOptions(operationId, queueCountAfterExpansion - queueCountBeforeExpansion);
            budget.EnsureQueueSize(operationId, queueCountAfterExpansion);
        }

        if (bestCompletePlan is null)
        {
            return null;
        }

        return new PlanResult(
            bestCompletePlan.InternalOperationDefinition,
            bestCompletePlan.Steps,
            searchSpace,
            expandedNodes,
            bestCompletePlan.OperationStepCount);

        static string FormatWorkItemName(WorkItem workItem)
            => workItem switch
            {
                OperationWorkItem { Kind: OperationWorkItemKind.Root } => "OperationRoot",
                OperationWorkItem { Kind: OperationWorkItemKind.Lookup } => "OperationLookup",
                FieldRequirementWorkItem { Lookup: null } => "FieldRequirementInline",
                FieldRequirementWorkItem => "FieldRequirementLookup",
                NodeFieldWorkItem => "NodeField",
                NodeLookupWorkItem { Lookup: null } => "NodeLookup",
                NodeLookupWorkItem => "NodeLookupBound",
                _ => "Unknown"
            };
    }

    private PlanNode? TryBuildGreedyCompletePlan(
        string operationId,
        PlanQueue possiblePlans,
        PlanningBudget budget,
        CancellationToken cancellationToken)
    {
        if (!possiblePlans.TryPeek(out var current, out _))
        {
            return null;
        }

        var candidates = new PlanQueue(_schema);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var backlog = current.Backlog;

            if (backlog.IsEmpty)
            {
                return current;
            }

            budget.CountExpansion(operationId);

            backlog = backlog.Pop(out var workItem);

            switch (workItem)
            {
                case OperationWorkItem { Kind: OperationWorkItemKind.Root } wi:
                    PlanRootSelections(wi, current, backlog, candidates);
                    break;

                case OperationWorkItem { Kind: OperationWorkItemKind.Lookup, Lookup: { } lookup } wi:
                    PlanLookupSelections(wi, lookup, current, backlog, candidates);
                    break;

                case FieldRequirementWorkItem { Lookup: null } wi:
                    PlanInlineFieldWithRequirements(
                        wi,
                        current,
                        candidates,
                        backlog);
                    break;

                case FieldRequirementWorkItem wi:
                    PlanFieldWithRequirement(
                        wi,
                        wi.Lookup,
                        current,
                        candidates,
                        backlog);
                    break;

                case NodeFieldWorkItem wi:
                    PlanNode(wi, current, candidates, backlog);
                    break;

                case NodeLookupWorkItem { Lookup: { } lookup } wi:
                    PlanNodeLookup(wi, lookup, current, candidates, backlog);
                    break;

                default:
                    throw new NotSupportedException(
                        "The work item type is not supported.");
            }

            budget.EnsureGeneratedOptions(operationId, candidates.Count);

            if (!candidates.TryDequeue(out current, out _))
            {
                return null;
            }

            candidates.Clear();
        }
    }

    private static OperationStepCostState AddOperationStepCostState(PlanNode current, int stepId, int stepDepth)
    {
        // Planner transitions create many nodes. We keep all path-cost counters updated
        // incrementally here to avoid walking existing steps for depth/fan-out recomputation.
        var previousOpsAtDepth = current.OpsPerLevel.GetValueOrDefault(stepDepth, 0);
        var nextOpsAtDepth = previousOpsAtDepth + 1;
        var opsPerLevel = current.OpsPerLevel.SetItem(stepDepth, nextOpsAtDepth);
        var excessFanout = current.ExcessFanout;

        if (previousOpsAtDepth >= current.Options.FanoutPenaltyThreshold)
        {
            excessFanout++;
        }

        return new OperationStepCostState(
            Math.Max(current.MaxDepth, stepDepth),
            excessFanout,
            opsPerLevel,
            current.OperationStepDepths.SetItem(stepId, stepDepth));
    }

    private static int GetOperationStepDepth(PlanNode current, int stepId)
        => current.OperationStepDepths.TryGetValue(stepId, out var stepDepth)
            ? stepDepth
            : 1;

    /// <summary>
    /// Orders two complete plans of equal cost: fewer operation steps that survive the plan step
    /// transforms first, then fewer operation steps, then step ids and schema names.
    /// </summary>
    internal static int ComparePlansForTieBreak(
        PlanNode left,
        PlanNode right,
        ref int rightSurvivingStepCount)
    {
        if (rightSurvivingStepCount < 0)
        {
            rightSurvivingStepCount = CountSurvivingOperationSteps(right.Steps);
        }

        var survivingStepComparison = CountSurvivingOperationSteps(left.Steps).CompareTo(rightSurvivingStepCount);
        if (survivingStepComparison != 0)
        {
            return survivingStepComparison;
        }

        var stepCountComparison = left.OperationStepCount.CompareTo(right.OperationStepCount);
        if (stepCountComparison != 0)
        {
            return stepCountComparison;
        }

        var stepsComparison = left.Steps.Count.CompareTo(right.Steps.Count);
        if (stepsComparison != 0)
        {
            return stepsComparison;
        }

        for (var i = 0; i < left.Steps.Count; i++)
        {
            var comparison = left.Steps[i].Id.CompareTo(right.Steps[i].Id);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = CompareStepDeterministically(left.Steps[i], right.Steps[i]);
            if (comparison != 0)
            {
                return comparison;
            }
        }

        return string.CompareOrdinal(left.SchemaName, right.SchemaName);

        static int CompareStepDeterministically(PlanStep leftStep, PlanStep rightStep)
        {
            if (leftStep is OperationPlanStep leftOperationStep
                && rightStep is OperationPlanStep rightOperationStep)
            {
                var comparison = string.CompareOrdinal(
                    leftOperationStep.SchemaName,
                    rightOperationStep.SchemaName);
                if (comparison != 0)
                {
                    return comparison;
                }

                comparison = leftOperationStep.RootSelectionSetId.CompareTo(rightOperationStep.RootSelectionSetId);
                if (comparison != 0)
                {
                    return comparison;
                }

                comparison = leftOperationStep.Definition.SelectionSet.Selections.Count.CompareTo(
                    rightOperationStep.Definition.SelectionSet.Selections.Count);
                if (comparison != 0)
                {
                    return comparison;
                }

                return string.CompareOrdinal(
                    leftOperationStep.Definition.Name?.Value,
                    rightOperationStep.Definition.Name?.Value);
            }

            if (leftStep is NodeFieldPlanStep leftNodeStep
                && rightStep is NodeFieldPlanStep rightNodeStep)
            {
                return string.CompareOrdinal(leftNodeStep.ResponseName, rightNodeStep.ResponseName);
            }

            // Prefer operation steps over node fallback steps when everything else is equal.
            return leftStep switch
            {
                OperationPlanStep when rightStep is NodeFieldPlanStep => -1,
                NodeFieldPlanStep when rightStep is OperationPlanStep => 1,
                _ => string.CompareOrdinal(leftStep.GetType().Name, rightStep.GetType().Name)
            };
        }
    }

    private static bool TryResolveEventStream(
        SelectionSet selectionSet,
        out SubscriptionField subscriptionField)
    {
        subscriptionField = default;

        if (selectionSet.Type is not FusionComplexTypeDefinition complexType)
        {
            return false;
        }

        FieldNode? rootFieldNode = null;

        foreach (var selection in selectionSet.Selections)
        {
            if (selection is FieldNode fieldNode
                && !fieldNode.Name.Value.Equals(IntrospectionFieldNames.TypeName, StringComparison.Ordinal))
            {
                rootFieldNode = fieldNode;
                break;
            }
        }

        if (rootFieldNode is null)
        {
            return false;
        }

        var field = complexType.Fields.GetField(rootFieldNode.Name.Value, allowInaccessibleFields: true);
        var responseName = rootFieldNode.Alias?.Value ?? rootFieldNode.Name.Value;

        foreach (var source in field.Sources.Members)
        {
            if (source.EventStreamDirective is { } directive)
            {
                subscriptionField = new SubscriptionField(responseName, source.SchemaName, directive);
                return true;
            }
        }

        return false;
    }

    private EventStreamPlanningResult PlanEventStreamSubscription(
        string operationId,
        PlanNode seed,
        SubscriptionField subscriptionField,
        PlanningBudget budget,
        CancellationToken cancellationToken)
    {
        var possiblePlans = new PlanQueue(_schema);
        possiblePlans.Enqueue(
            seed with
            {
                SchemaName = subscriptionField.SchemaName,
                EventStreamDirective = subscriptionField.Directive,
                ResolutionCost = 0
            });

        var plan = Plan(operationId, possiblePlans, budget, cancellationToken);

        if (!plan.HasValue)
        {
            throw new InvalidOperationException("No possible event stream plan was found.");
        }

        var rootStep = GetEventStreamRootStep(plan.Value.Steps);
        var eventStreamPlan = new EventStreamPlan
        {
            FieldName = subscriptionField.Name,
            Source = CreateEventStreamSource(subscriptionField),
            Message = subscriptionField.Directive.Message.ToString(indented: false)
        };

        var rootStepIndex = plan.Value.Steps.IndexOf(rootStep);
        var eventStreamMessage = CreateEventStreamMessageSelectionSet(subscriptionField.Directive);
        var updatedRootStep = rootStep with
        {
            Definition = CreateEventStreamMessageOperationDefinition(
                rootStep.Definition,
                [eventStreamMessage]),
            EventStreamPlan = eventStreamPlan
        };
        var steps = plan.Value.Steps.SetItem(rootStepIndex, updatedRootStep);

        return new EventStreamPlanningResult(
            plan.Value.InternalOperationDefinition,
            steps,
            plan.Value.SearchSpace,
            plan.Value.ExpandedNodes,
            plan.Value.StepCount);
    }

    private OperationDefinitionNode CreateEventStreamMessageOperationDefinition(
        OperationDefinitionNode definition,
        IReadOnlyList<SelectionSetNode> messageSelectionSets)
    {
        if (messageSelectionSets.Count == 0)
        {
            return definition;
        }

        var rootField = GetSingleRootField(definition);
        var fieldType = GetSubscriptionFieldType(rootField);
        var mergedMessageSelectionSet = messageSelectionSets.Count == 1
            ? messageSelectionSets[0]
            : _mergeRewriter.Merge(messageSelectionSets, fieldType);

        return definition.WithSelectionSet(
            new SelectionSetNode([rootField.WithSelectionSet(mergedMessageSelectionSet)]));
    }

    private FieldNode GetSingleRootField(OperationDefinitionNode definition)
    {
        foreach (var selection in definition.SelectionSet.Selections)
        {
            if (selection is FieldNode field
                && !field.Name.Value.Equals(IntrospectionFieldNames.TypeName, StringComparison.Ordinal))
            {
                return field;
            }
        }

        throw new InvalidOperationException("The event stream operation must contain a root field.");
    }

    private ITypeDefinition GetSubscriptionFieldType(FieldNode rootField)
    {
        if (_schema.GetOperationType(OperationType.Subscription) is not FusionComplexTypeDefinition subscriptionType)
        {
            throw new InvalidOperationException("The subscription operation type must be a complex type.");
        }

        var field = subscriptionType.Fields.GetField(rootField.Name.Value, allowInaccessibleFields: true);
        return field.Type.AsTypeDefinition();
    }

    private static EventStreamSource CreateEventStreamSource(SubscriptionField subscriptionField)
        => new()
        {
            SchemaName = subscriptionField.SchemaName,
            FieldName = subscriptionField.Name,
            Topics = subscriptionField.Directive.Topics,
            Broker = subscriptionField.Directive.Broker,
            Message = subscriptionField.Directive.Message,
            CursorField = subscriptionField.Directive.CursorField,
            CursorArgument = subscriptionField.Directive.CursorArgument
        };

    private static SelectionSetNode CreateEventStreamMessageSelectionSet(
        EventStreamDirective directive)
    {
        if (string.IsNullOrEmpty(directive.CursorField))
        {
            return directive.Message;
        }

        return directive.Message.WithSelections(
            [
                .. directive.Message.Selections,
                new FieldNode(directive.CursorField)
            ]);
    }

    private static OperationPlanStep GetEventStreamRootStep(ImmutableList<PlanStep> steps)
        => steps
            .OfType<OperationPlanStep>()
            .Single(t => t.Target.IsRoot && t.Definition.Operation == OperationType.Subscription);

    private static SelectionSetNode? CreateEventStreamProvidedSelectionSet(
        SelectionSetNode rootSelectionSet,
        EventStreamDirective directive)
    {
        foreach (var selection in rootSelectionSet.Selections)
        {
            if (selection is FieldNode fieldNode
                && !fieldNode.Name.Value.Equals(IntrospectionFieldNames.TypeName, StringComparison.Ordinal))
            {
                return new SelectionSetNode([
                    fieldNode.WithSelectionSet(CreateEventStreamMessageSelectionSet(directive))
                ]);
            }
        }

        return null;
    }

    private readonly record struct SubscriptionField(
        string Name,
        string SchemaName,
        EventStreamDirective Directive);

    private readonly record struct EventStreamPlanningResult(
        OperationDefinitionNode InternalOperationDefinition,
        ImmutableList<PlanStep> Steps,
        int SearchSpace,
        int ExpandedNodes,
        int StepCount);

    private void PlanRootSelections(
        OperationWorkItem workItem,
        PlanNode current,
        Backlog backlog,
        PlanQueue possiblePlans)
        => PlanSelections(workItem, current, null, backlog, possiblePlans, depthUpdates: null);

    private void PlanLookupSelections(
        OperationWorkItem workItem,
        Lookup lookup,
        PlanNode current,
        Backlog backlog,
        PlanQueue possiblePlans)
    {
        var depthUpdates = CreateDependencyDepthUpdates(current);
        current = InlineLookupRequirements(
            workItem.SelectionSet,
            current,
            lookup,
            workItem.EstimatedDepth,
            backlog,
            workItem.Conditions,
            workItem.AllowSourceSchemaReentry,
            workItem.SourceSchemaNodePolicy,
            consumerStep: null,
            depthUpdates,
            out var unresolvedRequirements);

        if (workItem.LookupOrderSplit is { } split)
        {
            var firstLaterStepId = split.Steps.NextId();
            if (unresolvedRequirements is not null
                || !current.Backlog.HasSameItems(backlog)
                || depthUpdates!.Count == 0
                || depthUpdates.Exists(edge => edge.Provider >= firstLaterStepId))
            {
                possiblePlans.EnqueueOmittedLookupBranches(split, lookup.SchemaName);
            }
        }

        // A self-cyclic lookup can proceed only when an existing step supplies its key.
        // If requirement inlining leaves the identical selection unresolved, this direct
        // branch made no progress. The parent-path alternatives were enqueued separately.
        if (unresolvedRequirements is not null
            && PlanQueue.IsSelfCyclicLookup(workItem, lookup)
            && SyntaxComparer.BySyntax.Equals(
                unresolvedRequirements,
                workItem.SelectionSet.Node))
        {
            return;
        }

        PlanSelections(
            workItem,
            current,
            lookup,
            current.Backlog,
            possiblePlans,
            depthUpdates);
    }

    private void PlanSelections(
        OperationWorkItem workItem,
        PlanNode current,
        Lookup? lookup,
        Backlog backlog,
        PlanQueue possiblePlans,
        List<(int Provider, int Dependent)>? depthUpdates)
    {
        var stepId = current.Steps.NextId();
        var stepDepth = current.Options.UseDependencyDepth
            ? GetNewStepDepth(current, stepId, depthUpdates)
            : workItem.EstimatedDepth;
        var index = current.SelectionSetIndex;

        // The event stream message describes the shape the broker delivers. Fields the client
        // selected beyond that shape are spilled even though the source schema owns them, so the
        // lookups that resolve them are allowed to re-enter the source schema itself.
        var isEventStreamRoot = workItem.Kind is OperationWorkItemKind.Root
            && current.EventStreamDirective is not null;

        var input = new SelectionSetPartitionerInput
        {
            SchemaName = current.SchemaName,
            SelectionSet = workItem.SelectionSet,
            SelectionSetIndex = index,
            PruneUnprovidedAbstractBranches = isEventStreamRoot,
            ProvidedSelectionSet = isEventStreamRoot
                ? CreateEventStreamProvidedSelectionSet(
                    workItem.SelectionSet.Node,
                    current.EventStreamDirective!)
                : null,
            TreatSourceExternalAsUnresolvable = workItem.SourceSchemaNodePolicy is not null,
            // At a lookup entry root a sourceExternal field can only echo the key the lookup
            // was entered with; root work items keep today's permissive behavior.
            EntryKeyCoverage = lookup?.Requirements
        };

        (var resolvable, var unresolvable, var fieldsWithRequirements, index) = _partitioner.Partition(input);

        if (resolvable is not { Selections.Count: > 0 }
            && workItem.SourceSchemaNodePolicy is not null
            && !fieldsWithRequirements.IsEmpty)
        {
            resolvable = new SelectionSetNode([new FieldNode(IntrospectionFieldNames.TypeName)]);
            var strictIndexBuilder = index.ToBuilder();
            strictIndexBuilder.Register(workItem.SelectionSet.Id, resolvable);
            index = strictIndexBuilder;
        }

        // if we cannot resolve any selection with the current source schema then this path
        // cannot be used to resolve the data for the current operation, and we need to skip it.
        if (resolvable is null
            || (workItem.SourceSchemaNodePolicy is not null
                && resolvable.Selections.Count == 0))
        {
            return;
        }

        // Steps that depend on this work item's data also depend on the parts that
        // this step could not resolve, so the child lookups inherit its dependents.
        backlog = backlog.PushUnresolvable(
            unresolvable,
            current.SchemaName,
            stepDepth,
            dependents: workItem.Dependents,
            allowSourceSchemaReentry: isEventStreamRoot,
            sourceSchemaNodePolicy: workItem.SourceSchemaNodePolicy is null
                ? null
                : SourceSchemaNodePlanningPolicy.Descendant,
            sibling: current.Options.UseDependencyDepth && lookup is not null
                ? workItem
                : null,
            keyProviderStepId: current.Options.UseDependencyDepth ? stepId : null);
        backlog = backlog.PushRequirements(
            fieldsWithRequirements,
            new StepConsumer(stepId),
            workItem.Dependents,
            stepDepth,
            workItem.SourceSchemaNodePolicy is null
                ? null
                : SourceSchemaNodePlanningPolicy.Descendant,
            keyProviderStepId: current.Options.UseDependencyDepth ? stepId : null);

        // Lookups are always queries. Root work items can also be rewritten to the query root
        // when walking shared paths (for example the viewer convention in mutations).
        var operationType =
            lookup is not null || IsQueryRootSelection(workItem.SelectionSet)
                ? OperationType.Query
                : current.OperationDefinition.Operation;

        var operationBuilder =
            OperationDefinitionBuilder
                .New()
                .SetType(operationType)
                .SetName(current.CreateOperationName(stepId))
                .SetSelectionSet(resolvable);

        var lastRequirementId = current.LastRequirementId;
        var requirements = ImmutableDictionary<string, OperationRequirement>.Empty;

        if (lookup is not null)
        {
            lastRequirementId = current.GetNextRequirementId(lastRequirementId);
            var requirementKey = $"__fusion_{lastRequirementId}";

            for (var i = 0; i < lookup.Arguments.Length; i++)
            {
                var argument = lookup.Arguments[i];
                var fieldSelectionMap = lookup.Fields[i];

                var argumentRequirementKey = $"{requirementKey}_{argument.Name}";
                var operationRequirement = new OperationRequirement(
                    argumentRequirementKey,
                    argument.Type,
                    workItem.SelectionSet.Path,
                    fieldSelectionMap,
                    [],
                    null);

                requirements = requirements.Add(argumentRequirementKey, operationRequirement);
            }

            operationBuilder.SetLookup(lookup, GetLookupArguments(lookup, requirementKey), workItem.SelectionSet.Type);
        }

        (var definition, index, var source) = operationBuilder.Build(index);

        if (lookup is null
            && operationType == OperationType.Query
            && !workItem.SelectionSet.Path.IsRoot
            && resolvable.Selections is [FieldNode field]
            && ViewerConvention.IsViewerFieldSelection(field))
        {
            source = SelectionPath.Root.AppendField(field.Name.Value);
        }

        var step = new OperationPlanStep
        {
            Id = stepId,
            Definition = definition,
            Type = workItem.SelectionSet.Type,
            SchemaName = current.SchemaName,
            RootSelectionSetId = index.GetId(resolvable),
            SelectionSets = SelectionSetIndexer.CreateIdSet(definition.SelectionSet, index),
            Dependents = workItem.Dependents,
            Requirements = requirements,
            Conditions = workItem.Conditions,
            Target = workItem.SelectionSet.Path,
            Source = source,
            Lookup = lookup
        };

        var costState = AddOperationStepCostState(current, stepId, stepDepth);
        var remainingCost = PlannerCostEstimator.EstimateRemainingCost(
            current.Options,
            costState.MaxDepth,
            costState.OpsPerLevel,
            backlog.Cost);

        var next = new PlanNode
        {
            OperationDefinition = current.OperationDefinition,
            InternalOperationDefinition = current.InternalOperationDefinition,
            ShortHash = current.ShortHash,
            SchemaName = current.SchemaName,
            Options = current.Options,
            SelectionSetIndex = index,
            Backlog = backlog,
            RemainingCost = remainingCost,
            Steps = current.Steps.Add(step),
            LastRequirementId = lastRequirementId,
            ReservedRequirementIds = current.ReservedRequirementIds,
            RequirementAliases = current.RequirementAliases,
            OperationStepCount = current.OperationStepCount + 1,
            MaxDepth = costState.MaxDepth,
            ExcessFanout = costState.ExcessFanout,
            OpsPerLevel = costState.OpsPerLevel,
            OperationStepDepths = costState.StepDepths,
            EventStreamDirective = current.EventStreamDirective,
            DeferAnchorPath = current.DeferAnchorPath
        };

        EnqueueWithDependencyDepths(possiblePlans, next, depthUpdates, step);
    }

    private bool IsQueryRootSelection(SelectionSet selectionSet)
        => selectionSet.Type.Name.Equals(_schema.QueryType.Name, StringComparison.Ordinal);

    private PlanNode InlineLookupRequirements(
        SelectionSet workItemSelectionSet,
        PlanNode current,
        Lookup lookup,
        int lookupStepDepth,
        Backlog backlog,
        ExecutionNodeCondition[]? conditions,
        bool allowSourceSchemaReentry,
        SourceSchemaNodePlanningPolicy? sourceSchemaNodePolicy,
        OperationPlanStep? consumerStep,
        List<(int Provider, int Dependent)>? depthUpdates,
        out SelectionSetNode? unresolvedRequirements)
    {
        var processed = new HashSet<string>();
        var lookupStepId = current.Steps.NextId();
        var steps = current.Steps;
        var index = current.SelectionSetIndex.ToBuilder();
        var selectionSet = lookup.Requirements;
        var descendantPolicy = sourceSchemaNodePolicy is null
            ? null
            : SourceSchemaNodePlanningPolicy.Descendant;

        if (index.IsRegistered(selectionSet))
        {
            // if we already used the same requirements object and have indexed it
            // we will do a deep clone of the syntax tree so that the planner does
            // not get confused and sees them as different requirements.
            selectionSet = SyntaxRewriter.Create(
                node =>
                {
                    if (node is FieldNode { SelectionSet: null } leafField)
                    {
                        return new FieldNode(
                            leafField.Name,
                            leafField.Alias,
                            leafField.Directives,
                            leafField.Arguments,
                            leafField.SelectionSet);
                    }

                    return node;
                }).Rewrite(selectionSet)!;
        }

        index.Register(workItemSelectionSet.Id, selectionSet);

        var internalOperation = InlineSelectionsIntoOverallOperation(
            current.InternalOperationDefinition,
            index,
            workItemSelectionSet.Type,
            workItemSelectionSet.Id,
            selectionSet);

        foreach (var (step, stepIndex, _) in current.GetCandidateSteps(workItemSelectionSet.Id))
        {
            if (!IsEligibleLookupKeyProvider(
                    step, workItemSelectionSet.Path, lookup, allowSourceSchemaReentry, consumerStep, steps, processed))
            {
                continue;
            }

            var relativePath = workItemSelectionSet.Path.RelativeTo(step.Target);

            // A lookup key can already be present in this step because an ancestor @provides
            // scope selected the concrete runtime field. Match the actual operation path to
            // verify that this response scope already contains the requirement.
            if (ContainsSelectionsAtPath(
                step.Definition.SelectionSet,
                relativePath,
                selectionSet))
            {
                steps = steps.SetItem(
                    stepIndex,
                    step with { Dependents = step.Dependents.Add(lookupStepId) });
                depthUpdates?.Add((step.Id, lookupStepId));
                selectionSet = null;
                break;
            }

            var input = CreateLookupKeyPartitionerInput(
                step, workItemSelectionSet with { Node = selectionSet }, index, sourceSchemaNodePolicy);

            var (resolvable, unresolvable, fieldsWithRequirements, _) = _partitioner.Partition(input);

            if (resolvable is { Selections.Count: > 0 })
            {
                var operation =
                    InlineSelections(
                        step.Definition,
                        index,
                        workItemSelectionSet.Type,
                        index.GetId(resolvable),
                        resolvable);

                var updatedStep = step with
                {
                    Definition = operation,

                    // we need to update the selection sets that this plan step
                    // has as the requirement could have introduced new ones.
                    SelectionSets = SelectionSetIndexer.CreateIdSet(operation.SelectionSet, index),

                    // we add the new lookup node to the dependents of the current step.
                    // the new lookup node will be the next index added which is the last index aka Count.
                    Dependents = step.Dependents.Add(lookupStepId)
                };

                steps = steps.SetItem(stepIndex, updatedStep);
                depthUpdates?.Add((step.Id, lookupStepId));

                selectionSet = null;

                // fields of the inlined requirement that carry their own requirements are not
                // resolvable in the step yet, so they are planned on behalf of the step.
                backlog = backlog.PushRequirements(
                    fieldsWithRequirements,
                    new StepConsumer(step.Id),
                    [lookupStepId],
                    GetOperationStepDepth(current, step.Id),
                    descendantPolicy,
                    keyProviderStepId: current.Options.UseDependencyDepth ? step.Id : null);

                if (!unresolvable.IsEmpty)
                {
                    var top = unresolvable.Peek();
                    if (top.SelectionSet.Id == workItemSelectionSet.Id)
                    {
                        unresolvable = unresolvable.Pop(out top);
                        selectionSet = top.SelectionSet.Node;
                    }

                    backlog = backlog.PushUnresolvable(
                        unresolvable,
                        current.SchemaName,
                        GetOperationStepDepth(current, step.Id),
                        dependents: ImmutableHashSet<int>.Empty.Add(lookupStepId),
                        sourceSchemaNodePolicy: descendantPolicy,
                        keyProviderStepId: current.Options.UseDependencyDepth ? step.Id : null);
                }
            }

            if (selectionSet is null)
            {
                break;
            }
        }

        // Fallback: if no candidate step was found via exact selection set ID match,
        // walk the internal operation AST to find the nearest ancestor step and the
        // complete connector chain to the target selection set.
        if (selectionSet is not null
            && TryFindAncestorStepForRequirement(
                internalOperation,
                steps,
                index,
                workItemSelectionSet.Id,
                workItemSelectionSet.Path) is { } ancestorMatch
            && (consumerStep is null || !ancestorMatch.Step.DependsOn(consumerStep, steps))
            && processed.Add(ancestorMatch.Step.SchemaName!)
            && (allowSourceSchemaReentry
                || !lookup.SchemaName.Equals(ancestorMatch.Step.SchemaName)
                || CanProvideRequirementLookupKey(ancestorMatch.Step, consumerStep, steps)))
        {
            if (TryInlineIntoAncestorStep(
                ancestorMatch,
                selectionSet,
                workItemSelectionSet.Path,
                lookupStepId,
                index,
                ref steps,
                out var unresolvable,
                out var ancestorFieldsWithRequirements,
                treatSourceExternalAsUnresolvable: sourceSchemaNodePolicy is not null))
            {
                selectionSet = null;
                depthUpdates?.Add((ancestorMatch.Step.Id, lookupStepId));

                backlog = backlog.PushRequirements(
                    ancestorFieldsWithRequirements,
                    new StepConsumer(ancestorMatch.Step.Id),
                    [lookupStepId],
                    GetOperationStepDepth(current, ancestorMatch.Step.Id),
                    descendantPolicy,
                    keyProviderStepId: current.Options.UseDependencyDepth ? ancestorMatch.Step.Id : null);

                if (!unresolvable.IsEmpty)
                {
                    var top = unresolvable.Peek();
                    if (top.SelectionSet.Id == workItemSelectionSet.Id)
                    {
                        unresolvable = unresolvable.Pop(out top);
                        selectionSet = top.SelectionSet.Node;
                    }

                    backlog = backlog.PushUnresolvable(
                        unresolvable,
                        current.SchemaName,
                        GetOperationStepDepth(current, ancestorMatch.Step.Id),
                        dependents: ImmutableHashSet<int>.Empty.Add(lookupStepId),
                        sourceSchemaNodePolicy: descendantPolicy,
                        keyProviderStepId: current.Options.UseDependencyDepth ? ancestorMatch.Step.Id : null);
                }
            }
        }

        unresolvedRequirements = selectionSet;

        // if we have still selections left we need to add them to the backlog. A nested
        // object/list leftover is re-rooted at its own entity type so a requirement that
        // crosses an entity boundary resolves via that entity's key lookup.
        if (selectionSet is not null)
        {
            backlog = PushRequirementLeftover(
                backlog,
                index,
                selectionSet,
                workItemSelectionSet.Id,
                workItemSelectionSet.Type,
                workItemSelectionSet.Path,
                lookup.SchemaName,
                ImmutableHashSet<int>.Empty.Add(lookupStepId),
                depthUpdates is null
                    ? lookupStepDepth
                    : GetNewStepDepth(current, lookupStepId, depthUpdates) - 1,
                conditions ?? [],
                sourceSchemaNodePolicy);
        }

        var remainingCost =
            PlannerCostEstimator.EstimateRemainingCost(
                current.Options,
                current.MaxDepth,
                current.OpsPerLevel,
                backlog.Cost);

        return current with
        {
            Steps = steps,
            Backlog = backlog,
            RemainingCost = remainingCost,
            SelectionSetIndex = index,
            InternalOperationDefinition = internalOperation
        };
    }

    internal static bool IsEligibleLookupKeyProvider(
        OperationPlanStep step,
        SelectionPath path,
        Lookup lookup,
        bool allowSourceSchemaReentry,
        OperationPlanStep? consumerStep,
        ImmutableList<PlanStep> steps,
        HashSet<string> processedSchemas)
        => step.Target.IsParentOfOrSame(path)
            && (consumerStep is null || !step.DependsOn(consumerStep, steps))
            && processedSchemas.Add(step.SchemaName!)
            && (allowSourceSchemaReentry
                || !lookup.SchemaName.Equals(step.SchemaName)
                || CanProvideRequirementLookupKey(step, consumerStep, steps));

    internal static SelectionSetPartitionerInput CreateLookupKeyPartitionerInput(
        OperationPlanStep step,
        SelectionSet selectionSet,
        ISelectionSetIndex index,
        SourceSchemaNodePlanningPolicy? sourceSchemaNodePolicy)
        => new()
        {
            SchemaName = step.SchemaName!,
            SelectionSet = selectionSet,
            SelectionSetIndex = index,
            TreatSourceExternalAsUnresolvable = sourceSchemaNodePolicy is not null,
            EntryKeyCoverage = selectionSet.Id == step.RootSelectionSetId ? step.Lookup?.Requirements : null
        };

    /// <summary>
    /// Determines whether <paramref name="step"/> can provide the key of a lookup into its own
    /// source schema that resolves a field with requirements of <paramref name="consumerStep"/>,
    /// which holds when <paramref name="step"/> is a node field branch.
    /// </summary>
    private static bool CanProvideRequirementLookupKey(
        OperationPlanStep step,
        OperationPlanStep? consumerStep,
        ImmutableList<PlanStep> steps)
    {
        if (consumerStep is null)
        {
            return false;
        }

        // A node field branch is entered with the client's id argument, so no parent selection
        // can be fetched again to provide the key.
        foreach (var planStep in steps)
        {
            if (planStep is NodeFieldPlanStep nodeStep)
            {
                foreach (var branch in nodeStep.Branches.Values)
                {
                    if (branch.Id == step.Id)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    internal static bool ContainsSelectionsAtPath(
        SelectionSetNode current,
        SelectionPath path,
        SelectionSetNode required)
        => ContainsSelectionsAtPath(current, path, pathIndex: 0, required);

    private static bool ContainsSelectionsAtPath(
        SelectionSetNode current,
        SelectionPath path,
        int pathIndex,
        SelectionSetNode required)
    {
        if (pathIndex == path.Length)
        {
            return ContainsAllSelections(required, current);
        }

        var segment = path[pathIndex];

        foreach (var selection in current.Selections)
        {
            if (selection is InlineFragmentNode
                {
                    TypeCondition: null,
                    Directives.Count: 0
                } wrapper
                && ContainsSelectionsAtPath(wrapper.SelectionSet, path, pathIndex, required))
            {
                return true;
            }

            switch (segment.Kind)
            {
                case SelectionPathSegmentKind.Field
                    when selection is FieldNode
                    {
                        SelectionSet: { } child,
                        Directives.Count: 0
                    } field && (field.Alias?.Value ?? field.Name.Value).Equals(segment.Name, StringComparison.Ordinal):
                    if (ContainsSelectionsAtPath(child, path, pathIndex + 1, required))
                    {
                        return true;
                    }
                    break;

                case SelectionPathSegmentKind.InlineFragment
                    when selection is InlineFragmentNode
                    {
                        TypeCondition.Name.Value: var typeName,
                        Directives.Count: 0
                    } fragment && typeName.Equals(segment.Name, StringComparison.Ordinal):
                    if (ContainsSelectionsAtPath(
                        fragment.SelectionSet,
                        path,
                        pathIndex + 1,
                        required))
                    {
                        return true;
                    }
                    break;
            }
        }

        return false;
    }

    private static bool ContainsAllSelections(
        SelectionSetNode required,
        SelectionSetNode existing)
    {
        foreach (var requiredSelection in required.Selections)
        {
            var isCovered = requiredSelection switch
            {
                FieldNode requiredField => existing.Selections
                    .OfType<FieldNode>()
                    .Any(existingField => FieldContains(requiredField, existingField)),
                InlineFragmentNode requiredFragment => existing.Selections
                    .OfType<InlineFragmentNode>()
                    .Any(existingFragment => FragmentContains(requiredFragment, existingFragment)),
                _ => false
            };

            if (!isCovered)
            {
                return false;
            }
        }

        return true;
    }

    private static bool FieldContains(FieldNode required, FieldNode existing)
    {
        if (!SyntaxComparer.BySyntax.Equals(required.Name, existing.Name)
            || !SyntaxComparer.BySyntax.Equals(required.Alias, existing.Alias)
            || !required.Arguments.SequenceEqual(existing.Arguments, SyntaxComparer.BySyntax)
            || !required.Directives.SequenceEqual(existing.Directives, SyntaxComparer.BySyntax))
        {
            return false;
        }

        return required.SelectionSet is null
            || (existing.SelectionSet is not null
                && ContainsAllSelections(required.SelectionSet, existing.SelectionSet));
    }

    private static bool FragmentContains(InlineFragmentNode required, InlineFragmentNode existing)
        => SyntaxComparer.BySyntax.Equals(required.TypeCondition, existing.TypeCondition)
            && required.Directives.SequenceEqual(existing.Directives, SyntaxComparer.BySyntax)
            && ContainsAllSelections(required.SelectionSet, existing.SelectionSet);

    /// <summary>
    /// Tries to inline the field that has a requirement into its original intended plan step
    /// by resolving the requirements from non-dependant siblings or from parents.
    /// </summary>
    private void PlanInlineFieldWithRequirements(
        FieldRequirementWorkItem workItem,
        PlanNode current,
        PlanQueue possiblePlans,
        Backlog backlog)
    {
        // The main planning backlog handles step-owned requirements. Incremental
        // plan requirements are handled by defer planning.
        if (workItem.Consumer is not StepConsumer stepConsumer)
        {
            return;
        }

        // we first resolve the original intended plan step, so we can inline the field
        // into it.
        if (current.Steps.ById(stepConsumer.StepId) is not OperationPlanStep currentStep)
        {
            return;
        }

        // The field can only be inlined into the step that holds it while planning in that
        // step's schema.
        if (!string.Equals(currentStep.SchemaName, current.SchemaName, StringComparison.Ordinal))
        {
            return;
        }

        if (!CanGroupApolloRequirements(currentStep, workItem))
        {
            return;
        }

        // next we try to inline the requirements into non-dependant siblings or parents.
        var steps = current.Steps;
        var index = current.SelectionSetIndex.ToBuilder();
        var requirementId = current.GetNextRequirementId(current.LastRequirementId);
        var requirementKey = $"__fusion_{requirementId}";
        var depthUpdates = CreateDependencyDepthUpdates(current);

        var success =
            TryInlineFieldRequirements(
                    workItem,
                    stepConsumer.StepId,
                    ref current,
                    currentStep,
                    index,
                    ref backlog,
                    ref steps,
                    depthUpdates,
                    out var requirementAliases)
                is null;

        if (!success)
        {
            return;
        }

        var compositeField = workItem.Selection.Field;
        var sourceField = compositeField.Sources[current.SchemaName];
        var arguments = new List<ArgumentNode>(workItem.Selection.Node.Arguments);

        foreach (var argument in sourceField.Requirements!.Arguments)
        {
            // arguments that are exposed on the composite schema
            // are not requirements, and we can skip them.
            if (compositeField.Arguments.ContainsName(argument.Name, allowInaccessibleFields: true))
            {
                continue;
            }

            arguments.Add(
                new ArgumentNode(
                    new NameNode(argument.Name),
                    new VariableNode(new NameNode($"{requirementKey}_{argument.Name}"))));
        }

        // we partition the requiring field's children against the consumer schema and
        // only inline the resolvable subset. Unresolvable descendants and nested
        // fields-with-requirements are pushed onto the backlog so that they are planned
        // as re-entrant lookups instead of being inlined into a step that cannot resolve
        // them.
        var childSelections =
            ExtractResolvableChildSelections(
                stepConsumer.StepId,
                current.Options.UseDependencyDepth
                    ? GetOperationStepDepth(current, stepConsumer.StepId)
                    : workItem.EstimatedDepth,
                workItem.Selection,
                workItem.Dependents,
                current,
                index,
                ref backlog,
                workItem.SourceSchemaNodePolicy);

        // The operation builder assigns a new ID to the root selection set of a step
        // without a lookup. Root fields without parent requirements can inline there directly.
        var targetSelectionSetId = sourceField.Requirements.Requirements is null
            && currentStep.Lookup is null
            && workItem.Selection.Path.Equals(currentStep.Target)
                ? currentStep.RootSelectionSetId
                : workItem.Selection.SelectionSetId;
        var operation =
            InlineSelections(
                currentStep.Definition,
                index,
                workItem.Selection.Field.DeclaringType,
                targetSelectionSetId,
                new SelectionSetNode(
                    [workItem.Selection.Node.WithArguments(arguments).WithSelectionSet(childSelections)]));

        var requirements = currentStep.Requirements;

        for (var i = 0; i < sourceField.Requirements.Arguments.Length; i++)
        {
            var argument = sourceField.Requirements.Arguments[i];
            var fieldSelectionMap = sourceField.Requirements.Fields[i];

            if (fieldSelectionMap is null)
            {
                continue;
            }

            var argumentRequirementKey = $"{requirementKey}_{argument.Name}";
            var operationRequirement = new OperationRequirement(
                argumentRequirementKey,
                argument.Type,
                workItem.Selection.Path,
                fieldSelectionMap,
                [],
                requirementAliases.GetInternalAlias(fieldSelectionMap))
            {
                DefaultValue = GetRequirementDefault(argument, fieldSelectionMap)
            };

            requirements = requirements.Add(argumentRequirementKey, operationRequirement);
        }

        var updatedStep = currentStep with { Definition = operation, Requirements = requirements };

        steps = steps.SetItem(stepConsumer.StepId - 1, updatedStep);
        var remainingCost =
            PlannerCostEstimator.EstimateRemainingCost(
                current.Options,
                current.MaxDepth,
                current.OpsPerLevel,
                backlog.Cost);

        var next = new PlanNode
        {
            OperationDefinition = current.OperationDefinition,
            InternalOperationDefinition = current.InternalOperationDefinition,
            ShortHash = current.ShortHash,
            SchemaName = current.SchemaName,
            Options = current.Options,
            SelectionSetIndex = index,
            Backlog = backlog,
            RemainingCost = remainingCost,
            Steps = steps,
            LastRequirementId = requirementId,
            ReservedRequirementIds = current.ReservedRequirementIds,
            RequirementAliases = requirementAliases.Registry,
            OperationStepCount = current.OperationStepCount,
            MaxDepth = current.MaxDepth,
            ExcessFanout = current.ExcessFanout,
            OpsPerLevel = current.OpsPerLevel,
            OperationStepDepths = current.OperationStepDepths,
            EventStreamDirective = current.EventStreamDirective,
            DeferAnchorPath = current.DeferAnchorPath
        };

        EnqueueWithDependencyDepths(possiblePlans, next, depthUpdates, provider: null);
    }

    private static IValueNode? GetRequirementDefault(RequiredArgument argument, IValueSelectionNode map)
        => argument.DefaultValue is { } value && UsesExtendedRequirementSyntax(map) ? value : null;

    private static bool UsesExtendedRequirementSyntax(IFieldSelectionMapSyntaxNode node)
        => node.Kind is FieldSelectionMapSyntaxKind.FunctionCall
                or FieldSelectionMapSyntaxKind.Lambda
                or FieldSelectionMapSyntaxKind.CoalesceValueSelection
                or FieldSelectionMapSyntaxKind.LiteralValueSelection
            || node is PathNode { ContextName.Value: "context" }
            || node.GetNodes().Any(UsesExtendedRequirementSyntax);

    private void PlanFieldWithRequirement(
        FieldRequirementWorkItem workItem,
        Lookup lookup,
        PlanNode current,
        PlanQueue possiblePlans,
        Backlog backlog)
    {
        // The main planning backlog handles step-owned requirements. Incremental
        // plan requirements are handled by defer planning.
        if (workItem.Consumer is not StepConsumer stepConsumer)
        {
            return;
        }

        if (current.Steps.ById(stepConsumer.StepId) is not OperationPlanStep currentStep)
        {
            return;
        }

        var mergeWithExistingStep =
            TryFindMergeableRequirementLookupStep(
                current,
                workItem,
                lookup,
                stepConsumer.StepId,
                out var existingStep,
                out var existingStepIndex);

        var depthUpdates = CreateDependencyDepthUpdates(current);
        if (!mergeWithExistingStep)
        {
            var selectionSetStub = new SelectionSet(
                workItem.Selection.SelectionSetId,
                new SelectionSetNode([workItem.Selection.Node]),
                workItem.Selection.Field.DeclaringType,
                workItem.Selection.Path);
            current = InlineLookupRequirements(
                selectionSetStub,
                current,
                lookup,
                workItem.EstimatedDepth,
                backlog,
                workItem.Conditions,
                // A field that reads from a context is resolved through a lookup of the schema
                // that serves the step of its parent, so that step provides the lookup key.
                allowSourceSchemaReentry: workItem.Selection.Field.Sources[current.SchemaName]
                    .Requirements is { ContextRequirements.Count: > 0 },
                workItem.SourceSchemaNodePolicy,
                currentStep,
                depthUpdates,
                out _);
            backlog = current.Backlog;

            if (current.Steps.ById(stepConsumer.StepId) is not OperationPlanStep updatedCurrentStep)
            {
                return;
            }

            currentStep = updatedCurrentStep;
        }

        var steps = current.Steps;
        var stepId = mergeWithExistingStep ? existingStep.Id : current.Steps.NextId();
        var stepDepth = mergeWithExistingStep
            ? GetOperationStepDepth(current, existingStep.Id)
            : workItem.EstimatedDepth;
        var indexBuilder = current.SelectionSetIndex.ToBuilder();
        var lastRequirementId = current.GetNextRequirementId(current.LastRequirementId);
        var requirementKey = $"__fusion_{lastRequirementId}";
        var compositeField = workItem.Selection.Field;

        // The work item can branch into a schema that serves the field without requirements,
        // in which case only the lookup key has to be resolved.
        var fieldRequirements = compositeField.Sources[current.SchemaName].Requirements;
        SelectionSetNode? leftoverRequirements = null;
        RequirementAliasContext requirementAliases;

        if (fieldRequirements is null)
        {
            requirementAliases = new RequirementAliasContext(
                [],
                current.RequirementAliases,
                aliasTypeConditions: false);
        }
        else if (fieldRequirements.Requirements is null)
        {
            // The requirements only read from contexts.
            requirementAliases = new RequirementAliasContext(
                fieldRequirements.Fields,
                current.RequirementAliases,
                aliasTypeConditions: false);
        }
        else
        {
            leftoverRequirements =
                TryInlineFieldRequirements(
                    workItem,
                    stepId,
                    ref current,
                    mergeWithExistingStep ? existingStep : currentStep,
                    indexBuilder,
                    ref backlog,
                    ref steps,
                    depthUpdates,
                    out requirementAliases);
        }

        Dictionary<string, List<RequirementContextRoot>>? contextRoots = null;
        Dictionary<string, ImmutableArray<RequirementFieldAlias>>? contextAliases = null;

        if (fieldRequirements is { ContextRequirements.Count: > 0 })
        {
            contextAliases = [with(StringComparer.Ordinal)];
            contextRoots = InlineContextRequirements(
                workItem,
                lookup,
                stepId,
                stepDepth,
                mergeWithExistingStep ? existingStep : null,
                ref current,
                indexBuilder,
                ref backlog,
                ref steps,
                depthUpdates,
                requirementAliases,
                contextAliases);

            // No ancestor sets a context in this schema, so another branch has to serve the field.
            if (contextRoots is null)
            {
                return;
            }
        }

        if (depthUpdates is not null && !mergeWithExistingStep)
        {
            stepDepth = GetNewStepDepth(current, stepId, depthUpdates);
        }

        // if we have requirements that we could not inline into existing nodes of the
        // operation plan we will put them on the backlog to be planned as another lookup.
        // A nested object/list leftover is re-rooted at its own entity type so a requirement
        // that crosses an entity boundary resolves via that entity's key lookup.
        if (leftoverRequirements is not null)
        {
            backlog = PushRequirementLeftover(
                backlog,
                indexBuilder,
                leftoverRequirements,
                workItem.Selection.SelectionSetId,
                workItem.Selection.Field.DeclaringType,
                workItem.Selection.Path,
                lookup.SchemaName,
                ImmutableHashSet<int>.Empty.Add(stepId),
                depthUpdates is null ? stepDepth : workItem.ParentDepth,
                workItem.Conditions,
                workItem.SourceSchemaNodePolicy);
        }

        var requirements = mergeWithExistingStep
            ? existingStep.Requirements
#if NET10_0_OR_GREATER
            : [];
#else
            : ImmutableDictionary<string, OperationRequirement>.Empty;
#endif
        var arguments = new List<ArgumentNode>(workItem.Selection.Node.Arguments);
        var requirementArguments = fieldRequirements?.Arguments ?? [];

        for (var i = 0; i < requirementArguments.Length; i++)
        {
            var argument = requirementArguments[i];
            var fieldSelectionMap = fieldRequirements!.Fields[i];

            if (fieldSelectionMap is null)
            {
                continue;
            }

            var argumentRequirementKey = $"{requirementKey}_{argument.Name}";
            var operationRequirement = new OperationRequirement(
                argumentRequirementKey,
                argument.Type,
                workItem.Selection.Path,
                contextAliases is not { Count: > 0 }
                    ? fieldSelectionMap
                    : RewriteContextAliases(fieldSelectionMap, contextAliases),
                GetRequirementContextRoots(fieldSelectionMap, contextRoots),
                requirementAliases.GetInternalAlias(fieldSelectionMap))
            {
                DefaultValue = GetRequirementDefault(argument, fieldSelectionMap)
            };

            requirements = requirements.Add(argumentRequirementKey, operationRequirement);
        }

        foreach (var argument in requirementArguments)
        {
            // arguments that are exposed on the composite schema
            // are not requirements, and we can skip them.
            if (compositeField.Arguments.ContainsName(argument.Name, allowInaccessibleFields: true))
            {
                continue;
            }

            arguments.Add(
                new ArgumentNode(
                    new NameNode(argument.Name),
                    new VariableNode(new NameNode($"{requirementKey}_{argument.Name}"))));
        }

        var childSelections =
            ExtractResolvableChildSelections(
                stepId,
                stepDepth,
                workItem.Selection,
                workItem.Dependents,
                current,
                indexBuilder,
                ref backlog,
                workItem.SourceSchemaNodePolicy);

        var selectionNode =
            workItem.Selection.Node.WithArguments(arguments).WithSelectionSet(childSelections);
        OperationPlanStep? refreshedExistingStep = null;

        if (mergeWithExistingStep)
        {
            if (steps[existingStepIndex] is not OperationPlanStep refreshedStep)
            {
                return;
            }

            refreshedExistingStep = refreshedStep;

            // Two merged lookups that select the same response name with different
            // argument variables must not share a response key in the merged document.
            var existingSelectionSet = FindSelectionSet(
                refreshedExistingStep.Definition.SelectionSet,
                indexBuilder,
                refreshedExistingStep.RootSelectionSetId);

            if (existingSelectionSet is not null)
            {
                var siblings = new List<ScopedRequirementField>();
                CollectRequirementFields(existingSelectionSet, siblings, compositeField.DeclaringType, default);
                var scoped = CreateScopedRequirementField(selectionNode, compositeField.DeclaringType, default);
                if (!IsResponseKeyAvailable(siblings, scoped, scoped.ResponseName))
                {
                    if (indexBuilder.TryGetSelectionSet(workItem.Selection.SelectionSetId, out var originalSelections))
                    {
                        CollectRequirementFields(originalSelections, siblings, compositeField.DeclaringType, default);
                    }

                    selectionNode = CreateFieldWithAlias(
                        selectionNode,
                        requirementAliases.MintAlias(selectionNode,
                            alias => IsResponseKeyAvailable(siblings, scoped, alias)));
                }
            }
        }

        var selectionSetNode = new SelectionSetNode([selectionNode]);
        indexBuilder.Register(workItem.Selection.SelectionSetId, selectionSetNode);

        if (refreshedExistingStep is not null)
        {
            var operation = InlineSelections(
                refreshedExistingStep.Definition,
                indexBuilder,
                compositeField.DeclaringType,
                refreshedExistingStep.RootSelectionSetId,
                selectionSetNode);
            EnsureAllSelectionSetsRegistered(operation.SelectionSet, indexBuilder);

            // The steps that need the field now depend on the step it is merged into.
            var updatedStep = refreshedExistingStep with
            {
                Definition = operation,
                SelectionSets = SelectionSetIndexer.CreateIdSet(operation.SelectionSet, indexBuilder),
                Requirements = requirements,
                Dependents = refreshedExistingStep.Dependents.Union(workItem.Dependents)
            };

            steps = steps.SetItem(existingStepIndex, updatedStep);

            var mergeRemainingCost =
                PlannerCostEstimator.EstimateRemainingCost(
                    current.Options,
                    current.MaxDepth,
                    current.OpsPerLevel,
                    backlog.Cost);

            var mergeNext = new PlanNode
            {
                OperationDefinition = current.OperationDefinition,
                InternalOperationDefinition = current.InternalOperationDefinition,
                ShortHash = current.ShortHash,
                SchemaName = current.SchemaName,
                Options = current.Options,
                SelectionSetIndex = indexBuilder,
                Backlog = backlog,
                RemainingCost = mergeRemainingCost,
                Steps = steps,
                LastRequirementId = lastRequirementId,
                ReservedRequirementIds = current.ReservedRequirementIds,
                RequirementAliases = requirementAliases.Registry,
                OperationStepCount = current.OperationStepCount,
                MaxDepth = current.MaxDepth,
                ExcessFanout = current.ExcessFanout,
                OpsPerLevel = current.OpsPerLevel,
                OperationStepDepths = current.OperationStepDepths,
                EventStreamDirective = current.EventStreamDirective,
                DeferAnchorPath = current.DeferAnchorPath
            };

            if (depthUpdates is not null)
            {
                foreach (var dependent in workItem.Dependents)
                {
                    if (!refreshedExistingStep.Dependents.Contains(dependent))
                    {
                        depthUpdates.Add((updatedStep.Id, dependent));
                    }
                }
            }

            EnqueueWithDependencyDepths(possiblePlans, mergeNext, depthUpdates, provider: null);
            return;
        }

        var operationBuilder =
            OperationDefinitionBuilder
                .New()
                .SetType(OperationType.Query)
                .SetName(current.CreateOperationName(stepId))
                .SetSelectionSet(selectionSetNode);

        lastRequirementId = current.GetNextRequirementId(lastRequirementId);
        requirementKey = $"__fusion_{lastRequirementId}";

        for (var i = 0; i < workItem.Lookup!.Arguments.Length; i++)
        {
            var argument = workItem.Lookup.Arguments[i];
            var fieldSelectionMap = workItem.Lookup.Fields[i];

            var argumentRequirementKey = $"{requirementKey}_{argument.Name}";
            var operationRequirement = new OperationRequirement(
                argumentRequirementKey,
                argument.Type,
                workItem.Selection.Path,
                fieldSelectionMap,
                [],
                null);

            requirements = requirements.Add(argumentRequirementKey, operationRequirement);
        }

        operationBuilder.SetLookup(
            lookup,
            GetLookupArguments(lookup, requirementKey),
            workItem.Selection.Field.DeclaringType);

        var (definition, index, source) = operationBuilder.Build(indexBuilder);

        var step = new OperationPlanStep
        {
            Id = stepId,
            Definition = definition,
            Type = compositeField.DeclaringType,
            SchemaName = current.SchemaName,
            RootSelectionSetId = index.GetId(selectionSetNode),
            SelectionSets = SelectionSetIndexer.CreateIdSet(definition.SelectionSet, indexBuilder),
            Requirements = requirements,
            // The consumer step lists this lookup as a dependent when it provides the lookup key.
            Dependents = currentStep.Dependents.Remove(stepId),
            Conditions = workItem.Conditions,
            Target = workItem.Selection.Path,
            Source = source,
            Lookup = lookup
        };

        var costState = AddOperationStepCostState(current, stepId, stepDepth);
        var remainingCost =
            PlannerCostEstimator.EstimateRemainingCost(
                current.Options,
                costState.MaxDepth,
                costState.OpsPerLevel,
                backlog.Cost);

        var next = new PlanNode
        {
            OperationDefinition = current.OperationDefinition,
            InternalOperationDefinition = current.InternalOperationDefinition,
            ShortHash = current.ShortHash,
            SchemaName = current.SchemaName,
            Options = current.Options,
            SelectionSetIndex = indexBuilder,
            Backlog = backlog,
            RemainingCost = remainingCost,
            Steps = steps.Add(step),
            LastRequirementId = lastRequirementId,
            ReservedRequirementIds = current.ReservedRequirementIds,
            RequirementAliases = requirementAliases.Registry,
            OperationStepCount = current.OperationStepCount + 1,
            MaxDepth = costState.MaxDepth,
            ExcessFanout = costState.ExcessFanout,
            OpsPerLevel = costState.OpsPerLevel,
            OperationStepDepths = costState.StepDepths,
            EventStreamDirective = current.EventStreamDirective,
            DeferAnchorPath = current.DeferAnchorPath
        };

        EnqueueWithDependencyDepths(possiblePlans, next, depthUpdates, step);
    }

    private bool TryFindMergeableRequirementLookupStep(
        PlanNode current,
        FieldRequirementWorkItem workItem,
        Lookup lookup,
        int consumerStepId,
        out OperationPlanStep step,
        out int stepIndex)
    {
        for (var i = 0; i < current.Steps.Count; i++)
        {
            if (current.Steps[i] is OperationPlanStep candidate
                && candidate.Id != consumerStepId
                && candidate.RootSelectionSetId == workItem.Selection.SelectionSetId
                && candidate.Target == workItem.Selection.Path
                && candidate.SchemaName?.Equals(current.SchemaName, StringComparison.Ordinal) == true
                && ReferenceEquals(candidate.Lookup, lookup)
                && candidate.Type.Name.Equals(
                    workItem.Selection.Field.DeclaringType.Name,
                    StringComparison.Ordinal)
                && ConditionsEqual(candidate.Conditions, workItem.Conditions)
                && !IsOrDependsOnAny(candidate, workItem.Dependents, current.Steps)
                && CanGroupApolloRequirements(candidate, workItem))
            {
                step = candidate;
                stepIndex = i;
                return true;
            }
        }

        step = null!;
        stepIndex = -1;
        return false;
    }

    private bool CanGroupApolloRequirements(OperationPlanStep step, FieldRequirementWorkItem workItem)
    {
        if (step.Lookup is not { IsInternal: true } lookup
            || _schema.GetSourceSchemaConnectorKind(step.SchemaName ?? lookup.SchemaName)
                != ConnectorKindNames.ApolloFederation
            || step.Requirements.Count == 0
            || workItem.Selection.Field.Sources[step.SchemaName ?? lookup.SchemaName].Requirements is not { } required)
        {
            return true;
        }

        // Use schema field names from the map's reads and from the consumer's structural path.
        // Neither map output labels nor response keys name representation properties.
        var entitySelections = GetSelectionSetNodeFromPath(step.Definition, step.Source);
        var incoming = new List<ISelectionNode>();
        foreach (var map in required.Fields)
        {
            if (map is null)
            {
                continue;
            }

            if (required.ContextRequirements.Count > 0)
            {
                var names = new List<string>();
                CollectContextNames(map, names);
                if (names.Count > 0)
                {
                    continue;
                }
            }

            if (ProjectApolloRequirement(step, entitySelections, workItem.Selection.Path, map) is { } projected)
            {
                incoming.AddRange(projected.Selections);
            }
        }

        if (incoming.Count == 0)
        {
            return true;
        }

        var incomingSelections = new SelectionSetNode(incoming);
        var entityTypes = _schema.GetPossibleTypes(step.Type, includeInaccessible: true);
        var compareDeclaredInterface =
            entityTypes.IsEmpty && step.Type is FusionInterfaceTypeDefinition;
        if (compareDeclaredInterface)
        {
            entityTypes = default;
        }

        foreach (var requirement in step.Requirements.Values)
        {
            if (requirement.ContextRoots.IsDefaultOrEmpty
                && ProjectApolloRequirement(step, entitySelections, requirement.Path, requirement.Map) is { } existing
                && HasApolloRequirementConflict(
                    incomingSelections,
                    existing,
                    step.Type,
                    step.Type,
                    entityTypes,
                    compareDeclaredInterface))
            {
                return false;
            }
        }

        return true;
    }

    private static SelectionSetNode? ProjectApolloRequirement(
        OperationPlanStep step,
        SelectionSetNode entitySelections,
        SelectionPath path,
        IValueSelectionNode map)
    {
        if (path.Length < step.Target.Length || !path.Slice(step.Target.Length).Equals(step.Target))
        {
            return null;
        }

        return Project(entitySelections, step.Target.Length);

        SelectionSetNode? Project(SelectionSetNode selections, int index)
        {
            if (index == path.Length)
            {
                return ValueSelectionToSelectionSetRewriter.Rewrite([map]);
            }

            var segment = path[index];
            foreach (var selection in selections.Selections)
            {
                if (selection is InlineFragmentNode { TypeCondition: null } wrapper
                    && Project(wrapper.SelectionSet, index) is { } wrapped)
                {
                    return wrapped;
                }

                if (segment.Kind is SelectionPathSegmentKind.InlineFragment
                    && selection is InlineFragmentNode fragment
                    && fragment.TypeCondition?.Name.Value == segment.Name
                    && Project(fragment.SelectionSet, index + 1) is { } fragmentChildren)
                {
                    return new SelectionSetNode([fragment.WithSelectionSet(fragmentChildren)]);
                }

                if (segment.Kind is SelectionPathSegmentKind.Field
                    && selection is FieldNode { SelectionSet: { } children } field
                    && (field.Alias?.Value ?? field.Name.Value) == segment.Name
                    && Project(children, index + 1) is { } fieldChildren)
                {
                    return new SelectionSetNode([field.WithAlias(null).WithSelectionSet(fieldChildren)]);
                }
            }

            // A concrete type segment can narrow an abstract selection set without a separate fragment.
            return segment.Kind is SelectionPathSegmentKind.InlineFragment
                && Project(selections, index + 1) is { } narrowed
                    ? new SelectionSetNode(
                        [new InlineFragmentNode(null, new NamedTypeNode(segment.Name), [], narrowed)])
                    : null;
        }
    }

    private bool HasApolloRequirementConflict(
        SelectionSetNode left,
        SelectionSetNode right,
        ITypeDefinition? leftType,
        ITypeDefinition? rightType,
        ImmutableArray<FusionObjectTypeDefinition> types,
        bool compareDeclaredInterface)
    {
        var leftFields = new List<ScopedRequirementField>();
        var rightFields = new List<ScopedRequirementField>();
        CollectRequirementFields(left, leftFields, leftType, types, compareDeclaredInterface);
        CollectRequirementFields(right, rightFields, rightType, types, compareDeclaredInterface);

        foreach (var leftField in leftFields)
        {
            var key = new RequirementFieldSelectionKey(leftField.Field);
            foreach (var rightField in rightFields)
            {
                if (key.Name != rightField.Field.Name.Value || !TypesOverlap(leftField.Types, rightField.Types))
                {
                    continue;
                }

                if (!key.Matches(rightField.Field)
                    || (leftField.Field.SelectionSet is null) != (rightField.Field.SelectionSet is null))
                {
                    return true;
                }

                if (leftField.Field.SelectionSet is { } leftChildren
                    && rightField.Field.SelectionSet is { } rightChildren
                    && HasApolloRequirementConflict(
                        leftChildren,
                        rightChildren,
                        leftField.OutputType?.NamedType(),
                        rightField.OutputType?.NamedType(),
                        default,
                        compareDeclaredInterface: false))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Determines whether <paramref name="step"/> is one of <paramref name="stepIds"/> or
    /// depends on one of them.
    /// </summary>
    private static bool IsOrDependsOnAny(
        OperationPlanStep step,
        ImmutableHashSet<int> stepIds,
        ImmutableList<PlanStep> steps)
    {
        foreach (var stepId in stepIds)
        {
            if (stepId == step.Id
                || (steps.ById(stepId) is OperationPlanStep other
                    && step.DependsOn(other, steps)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ConditionsEqual(
        ExecutionNodeCondition[] left,
        ExecutionNodeCondition[] right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (var i = 0; i < left.Length; i++)
        {
            if (!left[i].Equals(right[i]))
            {
                return false;
            }
        }

        return true;
    }

    private void PlanNodeLookup(
        NodeLookupWorkItem workItem,
        Lookup lookup,
        PlanNode current,
        PlanQueue possiblePlans,
        Backlog backlog)
    {
        var stepId = current.Steps.NextId();
        var nodePlanStep = current.Steps.OfType<NodeFieldPlanStep>().LastOrDefault() ??
            throw new InvalidOperationException($"Expected to find a {nameof(NodeFieldPlanStep)} in the existing steps.");
        var stepDepth = workItem.EstimatedDepth;
        var index = current.SelectionSetIndex;

        var input = new SelectionSetPartitionerInput
        {
            SchemaName = current.SchemaName,
            SelectionSet = workItem.SelectionSet,
            SelectionSetIndex = index,
            TreatSourceExternalAsUnresolvable = workItem.SourceSchemaNodePolicy is not null,
            EntryKeyCoverage = lookup.Requirements
        };

        (var resolvable, var unresolvable, var fieldsWithRequirements, index) = _partitioner.Partition(input);

        if (resolvable is not { Selections.Count: > 0 }
            && workItem.SourceSchemaNodePolicy is { } sourceSchemaNodePolicy)
        {
            if (!CanSeedSourceSchemaNodeBranch(
                fieldsWithRequirements,
                unresolvable,
                sourceSchemaNodePolicy))
            {
                return;
            }

            resolvable = new SelectionSetNode([new FieldNode(IntrospectionFieldNames.TypeName)]);
            var strictIndexBuilder = index.ToBuilder();
            strictIndexBuilder.Register(workItem.SelectionSet.Id, resolvable);
            index = strictIndexBuilder;
        }

        // if we cannot resolve any selection with the current source schema then this path
        // cannot be used to resolve the data for the current operation, and we need to skip it.
        if (resolvable is null
            || (workItem.SourceSchemaNodePolicy is not null
                && resolvable.Selections.Count == 0))
        {
            return;
        }

        var descendantPolicy = workItem.SourceSchemaNodePolicy is null
            ? null
            : SourceSchemaNodePlanningPolicy.Descendant;
        backlog = backlog.PushUnresolvable(
            unresolvable,
            current.SchemaName,
            stepDepth,
            sourceSchemaNodePolicy: descendantPolicy,
            keyProviderStepId: current.Options.UseDependencyDepth ? stepId : null);
        backlog = backlog.PushRequirements(
            fieldsWithRequirements,
            new StepConsumer(stepId),
            workItem.Dependents,
            stepDepth,
            descendantPolicy,
            keyProviderStepId: current.Options.UseDependencyDepth ? stepId : null);

        var resolvableSelections = resolvable.Selections;
        if (!resolvableSelections.Any(IsTypeNameSelection))
        {
            resolvableSelections = [new FieldNode(IntrospectionFieldNames.TypeName), .. resolvableSelections];
        }

        var selectionSetNode = resolvable.WithSelections(resolvableSelections);

        var indexBuilder = index.ToBuilder();
        indexBuilder.Register(workItem.SelectionSet.Id, selectionSetNode);

        if (lookup.Arguments.Length != 1)
        {
            throw new InvalidOperationException("Expected exactly one argument on node lookup");
        }

        var argument = new ArgumentNode(
            new NameNode(lookup.Arguments[0].Name),
            workItem.IdArgumentValue);

        var operationBuilder =
            OperationDefinitionBuilder
                .New()
                .SetType(OperationType.Query)
                .SetName(current.CreateOperationName(stepId))
                .SetSelectionSet(selectionSetNode);

        operationBuilder.SetLookup(lookup, [argument], workItem.SelectionSet.Type, workItem.ResponseName);

        (var definition, index, _) = operationBuilder.Build(indexBuilder);

        var operationPlanStep = new OperationPlanStep
        {
            Id = stepId,
            Definition = definition,
            Type = workItem.SelectionSet.Type,
            SchemaName = current.SchemaName,
            RootSelectionSetId = index.GetId(resolvable),
            SelectionSets = SelectionSetIndexer.CreateIdSet(definition.SelectionSet, index),
            Dependents = workItem.Dependents,
#if NET10_0_OR_GREATER
            Requirements = [],
#else
            Requirements = ImmutableDictionary<string, OperationRequirement>.Empty,
#endif
            Target = SelectionPath.Root,
            Source = SelectionPath.Root,
            Lookup = lookup
        };

        var steps = current.Steps;

        // Add a new branch to the existing node plan step
        steps = steps.Replace(nodePlanStep,
            nodePlanStep with
            {
                Branches = nodePlanStep.Branches.SetItem(workItem.SelectionSet.Type.Name, operationPlanStep)
            });

        // Add the lookup operation to the steps
        steps = steps.Add(operationPlanStep);

        var costState = AddOperationStepCostState(current, stepId, stepDepth);
        var remainingCost =
            PlannerCostEstimator.EstimateRemainingCost(
                current.Options,
                costState.MaxDepth,
                costState.OpsPerLevel,
                backlog.Cost);

        var next = new PlanNode
        {
            OperationDefinition = current.OperationDefinition,
            InternalOperationDefinition = current.InternalOperationDefinition,
            ShortHash = current.ShortHash,
            SchemaName = current.SchemaName,
            Options = current.Options,
            SelectionSetIndex = index,
            Backlog = backlog,
            RemainingCost = remainingCost,
            Steps = steps,
            LastRequirementId = current.LastRequirementId,
            ReservedRequirementIds = current.ReservedRequirementIds,
            RequirementAliases = current.RequirementAliases,
            OperationStepCount = current.OperationStepCount + 1,
            MaxDepth = costState.MaxDepth,
            ExcessFanout = costState.ExcessFanout,
            OpsPerLevel = costState.OpsPerLevel,
            OperationStepDepths = costState.StepDepths,
            EventStreamDirective = current.EventStreamDirective,
            DeferAnchorPath = current.DeferAnchorPath
        };

        EnqueueWithDependencyDepths(possiblePlans, next, depthUpdates: null, operationPlanStep);
    }

    /// <summary>
    /// Determines whether a source schema node branch issues its node lookup although its schema
    /// resolves no selection directly, so that the branch step provides the entity for the fields
    /// with requirements or for the unresolvable selections.
    /// </summary>
    private static bool CanSeedSourceSchemaNodeBranch(
        ImmutableStack<ConditionedFieldSelection> fieldsWithRequirements,
        ImmutableStack<ConditionedSelectionSet> unresolvable,
        SourceSchemaNodePlanningPolicy policy)
        => !fieldsWithRequirements.IsEmpty
            || (policy.CandidateGroupId is null && !unresolvable.IsEmpty);

    private void PlanNode(
        NodeFieldWorkItem workItem,
        PlanNode current,
        PlanQueue possiblePlans,
        Backlog backlog)
    {
        var stepId = current.Steps.NextId();
        var fallbackQueryStepId = stepId + 1;
        var stepDepth = current.Options.UseDependencyDepth ? 1 : workItem.EstimatedDepth;
        var index = current.SelectionSetIndex;
        var nodeField = workItem.NodeField.Field;
        var responseName = nodeField.Alias?.Value ?? nodeField.Name.Value;
        var selectionPath = SelectionPath.Root.AppendField(responseName);
        var sourceSchemaResolution = _schema.NodeResolution == NodeResolution.SourceSchema;

        var idArgumentValue = nodeField.Arguments.First(a => a.Name.Value == "id").Value;

        var selectionSet = new SelectionSet(
            index.GetId(nodeField.SelectionSet!),
            nodeField.SelectionSet!,
            _schema.Types["Node"],
            selectionPath);

        var input = new SelectionSetByTypePartitionerInput { SelectionSet = selectionSet, SelectionSetIndex = index };

        (var sharedSelectionSet, var selectionSetsByType, index) = _selectionSetByTypePartitioner.Partition(input);

        var hasSharedClientSelections = sharedSelectionSet?.Selections.Any(
            selection => !IsTypeNameSelection(selection)) == true;
        ImmutableDictionary<string, ImmutableHashSet<string>>? candidateSchemasByType = null;
        var branches = selectionSetsByType;

        if (sourceSchemaResolution)
        {
            var abstractType = (FusionComplexTypeDefinition)selectionSet.Type;
            candidateSchemasByType = _sourceSchemaNodeCandidateResolver.Resolve(
                nodeField,
                abstractType);

            if (hasSharedClientSelections)
            {
                var branchesByType = selectionSetsByType.ToDictionary(
                    branch => branch.Type.Name,
                    StringComparer.Ordinal);
                var branchBuilder = ImmutableArray.CreateBuilder<SelectionSetByType>();
                var branchIndexBuilder = index.ToBuilder();

                foreach (var possibleType in _schema.GetPossibleTypes(
                    abstractType,
                    includeInaccessible: true).OrderBy(type => type.Name, StringComparer.Ordinal))
                {
                    if (branchesByType.TryGetValue(possibleType.Name, out var branch))
                    {
                        branchBuilder.Add(branch);
                    }
                    else
                    {
                        var sharedOnlyBranch = new SelectionSetNode(
                            sharedSelectionSet!.Selections);
                        branchIndexBuilder.RegisterConcreteBranch(
                            selectionSet.Id,
                            possibleType.Name,
                            sharedOnlyBranch);

                        branchBuilder.Add(
                            new SelectionSetByType(
                                possibleType,
                                sharedOnlyBranch));
                    }
                }

                branches = branchBuilder.ToImmutable();
                index = branchIndexBuilder;
            }
        }

        var sharedSelections = sharedSelectionSet?.Selections ?? [];
        if (sourceSchemaResolution)
        {
            sharedSelections = [new FieldNode(IntrospectionFieldNames.TypeName)];
        }
        else
        {
            if (sharedSelections.Count < 1 || !sharedSelections.Any(IsTypeNameSelection))
            {
                sharedSelections = [new FieldNode(IntrospectionFieldNames.TypeName), .. sharedSelections];
            }
        }

        var nodeFieldSelectionSet = new SelectionSetNode(sharedSelections);
        var nodeFieldWithSelectionSet = nodeField.WithSelectionSet(nodeFieldSelectionSet);
        var fallbackQuerySelectionSet = new SelectionSetNode([nodeFieldWithSelectionSet]);

        var fallbackQueryBuilder =
            OperationDefinitionBuilder
                .New()
                .SetType(OperationType.Query)
                .SetName(current.CreateOperationName(fallbackQueryStepId))
                .SetSelectionSet(fallbackQuerySelectionSet);

        (var fallbackQuery, index, _) = fallbackQueryBuilder.Build(index);

        var indexBuilder = index.ToBuilder();
        indexBuilder.Register(nodeFieldSelectionSet);
        indexBuilder.Register(fallbackQuerySelectionSet);
        index = indexBuilder;

        var fallbackQueryStep = new OperationPlanStep
        {
            Id = fallbackQueryStepId,
            Definition = fallbackQuery,
            Type = _schema.QueryType,
            SchemaName = null,
            RootSelectionSetId = index.GetId(fallbackQuery.SelectionSet),
            SelectionSets = SelectionSetIndexer.CreateIdSet(fallbackQuery.SelectionSet, index),
            Dependents = [],
#if NET10_0_OR_GREATER
            Requirements = [],
#else
            Requirements = ImmutableDictionary<string, OperationRequirement>.Empty,
#endif
            Target = SelectionPath.Root,
            Source = SelectionPath.Root
        };

        var nodeStep = new NodeFieldPlanStep
        {
            Id = stepId,
            ResponseName = responseName,
            IdValue = idArgumentValue,
            Conditions = ExtractConditions(workItem.NodeField),
            FallbackQuery = fallbackQueryStep,
            SourceSchemaResolution = sourceSchemaResolution
        };

        foreach (var (type, selectionSetNode) in branches)
        {
            SourceSchemaNodePlanningPolicy? sourceSchemaNodePolicy = null;
            if (candidateSchemasByType is not null)
            {
                if (!candidateSchemasByType.TryGetValue(type.Name, out var candidateSchemas))
                {
                    continue;
                }

                sourceSchemaNodePolicy = new SourceSchemaNodePlanningPolicy(
                    candidateSchemas,
                    hasSharedClientSelections ? stepId : null);
            }

            var nodeSelectionSet = new SelectionSet(
                index.GetId(selectionSetNode),
                selectionSetNode,
                type,
                selectionPath.AppendFragment(type.Name));

            var newWorkItem = new NodeLookupWorkItem(
                Lookup: null,
                responseName,
                idArgumentValue,
                nodeSelectionSet)
            {
                ParentDepth = current.Options.UseDependencyDepth && !sourceSchemaResolution ? 0 : stepDepth,
                SourceSchemaNodePolicy = sourceSchemaNodePolicy
            };

            backlog = backlog.Push(newWorkItem);
        }

        var costState = AddOperationStepCostState(current, fallbackQueryStepId, stepDepth);
        var remainingCost =
            PlannerCostEstimator.EstimateRemainingCost(
                current.Options,
                costState.MaxDepth,
                costState.OpsPerLevel,
                backlog.Cost);

        var next = new PlanNode
        {
            OperationDefinition = current.OperationDefinition,
            InternalOperationDefinition = current.InternalOperationDefinition,
            ShortHash = current.ShortHash,
            SchemaName = current.SchemaName,
            Options = current.Options,
            SelectionSetIndex = index,
            Backlog = backlog,
            RemainingCost = remainingCost,
            Steps = current.Steps
                .Add(nodeStep)
                .Add(fallbackQueryStep),
            LastRequirementId = current.LastRequirementId,
            ReservedRequirementIds = current.ReservedRequirementIds,
            RequirementAliases = current.RequirementAliases,
            OperationStepCount = current.OperationStepCount + 1,
            MaxDepth = costState.MaxDepth,
            ExcessFanout = costState.ExcessFanout,
            OpsPerLevel = costState.OpsPerLevel,
            OperationStepDepths = costState.StepDepths,
            EventStreamDirective = current.EventStreamDirective,
            DeferAnchorPath = current.DeferAnchorPath
        };

        possiblePlans.EnqueueBranches(next);
    }

    private static ExecutionNodeCondition[] ExtractConditions(NodeField nodeField)
    {
        var conditions = new List<ExecutionNodeCondition>();

        if (nodeField.ParentFragments is not null)
        {
            foreach (var fragment in nodeField.ParentFragments)
            {
                var fragmentConditions = ExtractConditions(fragment.Directives);

                if (fragmentConditions is not null)
                {
                    conditions.AddRange(fragmentConditions);
                }
            }
        }

        var nodeFieldConditions = ExtractConditions(nodeField.Field.Directives);

        if (nodeFieldConditions is not null)
        {
            conditions.AddRange(nodeFieldConditions);
        }

        return conditions.ToArray();
    }

    private static List<ExecutionNodeCondition>? ExtractConditions(IReadOnlyList<DirectiveNode> directives)
    {
        List<ExecutionNodeCondition>? conditions = null;

        foreach (var directive in directives)
        {
            var passingValue = directive.Name.Value switch
            {
                "skip" => false,
                "include" => true,
                _ => (bool?)null
            };

            if (passingValue.HasValue)
            {
                var ifArgument = directive.Arguments[0];
                var condition = new ExecutionNodeCondition
                {
                    VariableName = ((VariableNode)ifArgument.Value).Name.Value,
                    PassingValue = passingValue.Value,
                    Directive = directive
                };

                conditions ??= [];
                conditions.Add(condition);
            }
        }

        return conditions;
    }

    private static List<ArgumentNode> GetLookupArguments(Lookup lookup, string requirementKey)
    {
        var arguments = new List<ArgumentNode>();

        foreach (var argument in lookup.Arguments)
        {
            arguments.Add(
                new ArgumentNode(
                    new NameNode(argument.Name),
                    new VariableNode(new NameNode($"{requirementKey}_{argument.Name}"))));
        }

        return arguments;
    }

    private SelectionSetNode? ExtractResolvableChildSelections(
        int stepId,
        int stepDepth,
        FieldSelection selection,
        ImmutableHashSet<int> dependents,
        PlanNode current,
        SelectionSetIndexBuilder index,
        ref Backlog backlog,
        SourceSchemaNodePlanningPolicy? sourceSchemaNodePolicy)
    {
        if (selection.Node.SelectionSet is null)
        {
            return null;
        }

        var selectionSetId = index.GetId(selection.Node.SelectionSet);
        var selectionSetType = selection.Field.Type.AsTypeDefinition();

        // the field's path points at the selection set the field lives in. Its child
        // selections live one level deeper, so we append the field's response name to
        // root the partitioned children (and any re-entrant lookups derived from them)
        // at the correct path.
        var childPath = selection.Path.AppendField(
            selection.Node.Alias?.Value ?? selection.Node.Name.Value);
        var selectionSet = new SelectionSet(
            selectionSetId,
            selection.Node.SelectionSet,
            selectionSetType,
            childPath);

        var input = new SelectionSetPartitionerInput
        {
            SchemaName = current.SchemaName,
            SelectionSet = selectionSet,
            SelectionSetIndex = index,
            TreatSourceExternalAsUnresolvable = sourceSchemaNodePolicy is not null
        };

        var (resolvable, unresolvable, fieldsWithRequirements, _) = _partitioner.Partition(input);
        var descendantPolicy = sourceSchemaNodePolicy is null
            ? null
            : SourceSchemaNodePlanningPolicy.Descendant;
        backlog = backlog.PushUnresolvable(
            unresolvable,
            current.SchemaName,
            stepDepth,
            sourceSchemaNodePolicy: descendantPolicy,
            keyProviderStepId: current.Options.UseDependencyDepth ? stepId : null);
        backlog = backlog.PushRequirements(
            fieldsWithRequirements,
            new StepConsumer(stepId),
            dependents,
            stepDepth,
            descendantPolicy,
            keyProviderStepId: current.Options.UseDependencyDepth ? stepId : null);
        return resolvable;
    }

    // A leftover requirement selection set could not be inlined into any existing plan step.
    // Direct fields of the requiring entity are pushed as a lookup rooted at the entity itself.
    // A nested object or list field is instead re-rooted at the nested entity type (its own path
    // and key), so a requirement whose selection map descends through an intermediate entity owned
    // by one source schema into a leaf owned by another can be resolved by the nested entity's key
    // lookup, mirroring how a requiring field's own child selections are re-planned as re-entrant
    // lookups.
    private Backlog PushRequirementLeftover(
        Backlog backlog,
        SelectionSetIndexBuilder index,
        SelectionSetNode leftover,
        uint selectionSetId,
        ITypeDefinition entityType,
        SelectionPath path,
        string fromSchema,
        ImmutableHashSet<int> dependents,
        int parentDepth,
        ExecutionNodeCondition[] conditions,
        SourceSchemaNodePlanningPolicy? sourceSchemaNodePolicy)
    {
        var complexType = entityType as FusionComplexTypeDefinition;
        List<ISelectionNode>? directSelections = null;
        var descendantPolicy = sourceSchemaNodePolicy is null
            ? null
            : SourceSchemaNodePlanningPolicy.Descendant;

        foreach (var selection in leftover.Selections)
        {
            if (complexType is not null
                && selection is FieldNode { SelectionSet: { } childSelectionSet } fieldNode
                && complexType.Fields.TryGetField(
                    fieldNode.Name.Value,
                    allowInaccessibleFields: true,
                    out var field)
                && field.Type.AsTypeDefinition() is FusionComplexTypeDefinition childType
                && !_schema.GetPossibleLookups(childType).IsDefaultOrEmpty
                // only re-root when the intermediate field itself cannot be resolved by
                // re-entering a schema other than the one we came from. If another schema
                // owns it, the parent-rooted lookup already resolves it without crossing
                // an entity boundary.
                && field.Sources.Schemas.All(
                    schemaName => schemaName.Equals(fromSchema, StringComparison.Ordinal)))
            {
                var responseName = fieldNode.Alias?.Value ?? fieldNode.Name.Value;

                if (!index.IsRegistered(childSelectionSet))
                {
                    index.Register(childSelectionSet);
                }

                backlog = backlog.Push(
                    new OperationWorkItem(
                        OperationWorkItemKind.Lookup,
                        new SelectionSet(
                            index.GetId(childSelectionSet),
                            childSelectionSet,
                            childType,
                            path.AppendField(responseName)),
                        FromSchema: fromSchema)
                    {
                        Dependents = dependents,
                        ParentDepth = parentDepth,
                        Conditions = conditions,
                        SourceSchemaNodePolicy = descendantPolicy
                    });
                continue;
            }

            directSelections ??= [];
            directSelections.Add(selection);
        }

        if (directSelections is not null)
        {
            var directSelectionSet = directSelections.Count == leftover.Selections.Count
                ? leftover
                : new SelectionSetNode(directSelections);
            index.Register(selectionSetId, directSelectionSet);

            backlog = backlog.Push(
                new OperationWorkItem(
                    OperationWorkItemKind.Lookup,
                    new SelectionSet(selectionSetId, directSelectionSet, entityType, path),
                    FromSchema: fromSchema)
                {
                    Dependents = dependents,
                    ParentDepth = parentDepth,
                    Conditions = conditions,
                    SourceSchemaNodePolicy = descendantPolicy
                });
        }

        return backlog;
    }

    private SelectionSetNode? TryInlineFieldRequirements(
        FieldRequirementWorkItem workItem,
        int dependentStepId,
        ref PlanNode current,
        OperationPlanStep currentStep,
        SelectionSetIndexBuilder index,
        ref Backlog backlog,
        ref ImmutableList<PlanStep> steps,
        List<(int Provider, int Dependent)>? depthUpdates,
        out RequirementAliasContext requirementAliases)
    {
        var compositeField = workItem.Selection.Field;
        var sourceField = compositeField.Sources[current.SchemaName];
        var sourceRequirements = sourceField.Requirements!;
        requirementAliases = new RequirementAliasContext(
            sourceRequirements.Fields,
            current.RequirementAliases,
            aliasTypeConditions: false);

        if (sourceRequirements.Requirements is not { } requirements)
        {
            return null;
        }

        return TryInlineRequirements(
            requirements,
            new RequirementTarget(
                workItem.Selection.SelectionSetId,
                workItem.Selection.Field.DeclaringType,
                workItem.Selection.Path),
            workItem.SourceSchemaNodePolicy,
            dependentStepId,
            ref current,
            currentStep,
            allowRequiringSchemaSteps: false,
            index,
            ref backlog,
            ref steps,
            depthUpdates,
            requirementAliases);
    }

    // Tries to inline the requirement selections into the steps that select the selection set of
    // the target. Returns the selections that no step could take, or null if all were inlined.
    // The excluded step and the steps that depend on it never take the selections, and steps of
    // the requiring schema only take them when allowRequiringSchemaSteps is set.
    private SelectionSetNode? TryInlineRequirements(
        SelectionSetNode requirementSelections,
        RequirementTarget target,
        SourceSchemaNodePlanningPolicy? sourceSchemaNodePolicy,
        int dependentStepId,
        ref PlanNode current,
        OperationPlanStep? excludedStep,
        bool allowRequiringSchemaSteps,
        SelectionSetIndexBuilder index,
        ref Backlog backlog,
        ref ImmutableList<PlanStep> steps,
        List<(int Provider, int Dependent)>? depthUpdates,
        RequirementAliasContext requirementAliases)
    {
        var requirements = requirementSelections;

        if (index.IsRegistered(requirements))
        {
            // if we already used the same requirements object and have indexed it
            // we will do a deep clone of the syntax tree so that the planner does
            // not get confused and sees them as different requirements.
            requirements = SyntaxRewriter.Create(
                node =>
                {
                    if (node is FieldNode { SelectionSet: null } leafField)
                    {
                        return new FieldNode(
                            leafField.Name,
                            leafField.Alias,
                            leafField.Directives,
                            leafField.Arguments,
                            leafField.SelectionSet);
                    }

                    return node;
                }).Rewrite(requirements)!;
        }

        // A requirement field that shares a response name with a sibling client
        // selection but carries different arguments must resolve into its own response
        // slot; otherwise the requirement fetch and the client selection merge under the
        // same field and produce mismatched results (for example a limited list fetched
        // twice with different limits). The requirement may be resolved by a separate
        // re-entrant lookup that never inlines next to the client selection, so the
        // in-step collision check cannot see the conflict. Detect it here against the
        // sibling selections and mint an alias so the requirement carries a distinct
        // response name through partitioning, leftover re-rooting and the internal
        // operation.
        if (requirementAliases.AliasTypeConditions)
        {
            MintSiblingCollisionAliases(requirements, target.SelectionSetId, index, requirementAliases, target.Type);
        }

        var siblings = new List<ScopedRequirementField>();
        if (index.TryGetSelectionSet(target.SelectionSetId, out var originalSelections))
        {
            CollectRequirementFields(originalSelections, siblings, target.Type, default);
        }

        var existingRequirements = FindSelectionSet(
            current.InternalOperationDefinition.SelectionSet,
            index,
            target.SelectionSetId);
        if (existingRequirements is not null && !ReferenceEquals(existingRequirements, originalSelections))
        {
            CollectRequirementFields(existingRequirements, siblings, target.Type, default);
        }

        requirements = SeparateRequirementCollisions(requirements, siblings, target.Type, requirementAliases, index);

        var fullRequirements = requirements;

        index.Register(
            target.SelectionSetId,
            requirements);

        // Register the requirement's nested selection sets so the partitioner can
        // resolve their identifiers while inlining into candidate steps. The aliased
        // requirement is inlined into the internal operation only after the loop
        // (aliases are minted during inlining), so the identifier registration that
        // inlining performs must happen up front here.
        RegisterRequirementSelectionSets(requirements, index);

        foreach (var (step, stepIndex, schemaName) in current.GetCandidateSteps(target.SelectionSetId))
        {
            if (IsOrDependsOn(step, excludedStep, steps))
            {
                // we cannot inline the field requirements into the step that requires
                // or into an operation step that depends on it.
                continue;
            }

            if (!allowRequiringSchemaSteps
                && schemaName.Equals(current.SchemaName, StringComparison.Ordinal))
            {
                // the required data is not natively resolvable in the requiring field's schema
                // (composition forbids declaring the required leaves there), so a step of that
                // schema could only carry the path, adding a dead selection and a spurious dependency.
                continue;
            }

            if (!TryInlineSelectionSetIntoStep(
                step,
                target.SelectionSetId,
                target.Type,
                target.Path,
                requirements,
                dependentStepId,
                index,
                requirementAliases,
                out var updatedStep,
                out var unresolvable,
                out var nestedFieldsWithRequirements,
                treatSourceExternalAsUnresolvable: sourceSchemaNodePolicy is not null))
            {
                // if we cannot resolve any selection with the current source we cannot inline the
                // field requirements into this step.
                continue;
            }

            steps = steps.SetItem(stepIndex, updatedStep);
            if (depthUpdates is not null
                && !step.Dependents.Contains(dependentStepId)
                && updatedStep.Dependents.Contains(dependentStepId))
            {
                depthUpdates.Add((step.Id, dependentStepId));
            }

            requirements = null;

            // fields of the inlined requirement that carry their own requirements are not
            // resolvable in the step yet, so they are planned on behalf of the step.
            backlog = backlog.PushRequirements(
                nestedFieldsWithRequirements,
                new StepConsumer(step.Id),
                [dependentStepId],
                GetOperationStepDepth(current, step.Id),
                sourceSchemaNodePolicy is null
                    ? null
                    : SourceSchemaNodePlanningPolicy.Descendant,
                keyProviderStepId: current.Options.UseDependencyDepth ? step.Id : null);

            if (!unresolvable.IsEmpty)
            {
                // if we have unresolvable parts of the requirements we will take the top level
                // parts that are not resolvable and try to resolve them in the next iteration.
                // Unresolvable child selections are pushed to the backlog and will be processed
                // in a later planing iteration.
                var top = unresolvable.Peek();
                if (top.SelectionSet.Id == target.SelectionSetId)
                {
                    unresolvable = unresolvable.Pop(out top);
                    requirements = top.SelectionSet.Node;
                }

                foreach (var entry in unresolvable.Reverse())
                {
                    backlog = backlog.Push(
                        new OperationWorkItem(
                            OperationWorkItemKind.Lookup,
                            entry.SelectionSet,
                            FromSchema: current.SchemaName)
                        {
                            // the requiring step also depends on the lookups that
                            // resolve the parts this step could not inline.
                            Dependents = ImmutableHashSet<int>.Empty.Add(dependentStepId),
                            ParentDepth = GetOperationStepDepth(current, step.Id),
                            KeyProviderStepId = current.Options.UseDependencyDepth ? step.Id : null,
                            Conditions = entry.Conditions,
                            SourceSchemaNodePolicy = sourceSchemaNodePolicy is null
                                ? null
                                : SourceSchemaNodePlanningPolicy.Descendant
                        });
                }
            }

            if (requirements is null)
            {
                // if requirements has become null we have inlined
                // all requirements and can stop.
                break;
            }
        }

        var internalRequirements = requirementAliases.ApplyAliases(fullRequirements);
        index.Register(target.SelectionSetId, internalRequirements);

        var internalOperation =
            InlineSelectionsIntoOverallOperation(
                current.InternalOperationDefinition,
                index,
                target.Type,
                target.SelectionSetId,
                internalRequirements);
        current = current with { InternalOperationDefinition = internalOperation };

        // Fallback: if no candidate step was found via exact selection set ID match,
        // walk the internal operation AST to find the nearest ancestor step and the
        // complete connector chain to the target selection set. An ancestor step of the
        // requiring field's schema is skipped for the same reason as in the candidate loop.
        if (requirements is not null
            && TryFindAncestorStepForRequirement(
                current.InternalOperationDefinition,
                steps,
                index,
                target.SelectionSetId,
                target.Path) is { } ancestorMatch
            && !IsOrDependsOn(ancestorMatch.Step, excludedStep, steps)
            && (allowRequiringSchemaSteps
                || !string.Equals(ancestorMatch.Step.SchemaName, current.SchemaName, StringComparison.Ordinal)))
        {
            if (TryInlineIntoAncestorStep(
                ancestorMatch, requirements, target.Path,
                dependentStepId, index, ref steps, out var unresolvable,
                out var nestedAncestorFieldsWithRequirements,
                treatSourceExternalAsUnresolvable: sourceSchemaNodePolicy is not null))
            {
                requirements = null;
                if (depthUpdates is not null && !ancestorMatch.Step.Dependents.Contains(dependentStepId))
                {
                    depthUpdates.Add((ancestorMatch.Step.Id, dependentStepId));
                }

                backlog = backlog.PushRequirements(
                    nestedAncestorFieldsWithRequirements,
                    new StepConsumer(ancestorMatch.Step.Id),
                    [dependentStepId],
                    GetOperationStepDepth(current, ancestorMatch.Step.Id),
                    sourceSchemaNodePolicy is null
                        ? null
                        : SourceSchemaNodePlanningPolicy.Descendant,
                    keyProviderStepId: current.Options.UseDependencyDepth ? ancestorMatch.Step.Id : null);

                if (!unresolvable.IsEmpty)
                {
                    var top = unresolvable.Peek();
                    if (top.SelectionSet.Id == target.SelectionSetId)
                    {
                        unresolvable = unresolvable.Pop(out top);
                        requirements = top.SelectionSet.Node;
                    }

                    foreach (var entry in unresolvable.Reverse())
                    {
                        backlog = backlog.Push(
                            new OperationWorkItem(
                                OperationWorkItemKind.Lookup,
                                entry.SelectionSet,
                                FromSchema: current.SchemaName)
                            {
                                Dependents = ImmutableHashSet<int>.Empty.Add(dependentStepId),
                                ParentDepth = GetOperationStepDepth(current, ancestorMatch.Step.Id),
                                KeyProviderStepId = current.Options.UseDependencyDepth ? ancestorMatch.Step.Id : null,
                                Conditions = entry.Conditions,
                                SourceSchemaNodePolicy = sourceSchemaNodePolicy is null
                                    ? null
                                    : SourceSchemaNodePlanningPolicy.Descendant
                            });
                    }
                }
            }
        }

        return requirements;
    }

    private static bool IsOrDependsOn(
        OperationPlanStep step,
        OperationPlanStep? other,
        ImmutableList<PlanStep> steps)
        => other is not null
            && (step.Id == other.Id || step.DependsOn(other, steps));

    private bool TryInlineSelectionSetIntoStep(
        OperationPlanStep step,
        uint targetSelectionSetId,
        ITypeDefinition selectionSetType,
        SelectionPath path,
        SelectionSetNode requirementSelections,
        int dependentStepId,
        SelectionSetIndexBuilder index,
        RequirementAliasContext requirementAliases,
        out OperationPlanStep updatedStep,
        out ImmutableStack<ConditionedSelectionSet> unresolvable,
        out ImmutableStack<ConditionedFieldSelection> fieldsWithRequirements,
        bool treatSourceExternalAsUnresolvable = false)
    {
        index.Register(targetSelectionSetId, requirementSelections);

        var input = new SelectionSetPartitionerInput
        {
            SchemaName = step.SchemaName!,
            SelectionSet = new SelectionSet(
                targetSelectionSetId,
                requirementSelections,
                selectionSetType,
                path),
            SelectionSetIndex = index,
            TreatSourceExternalAsUnresolvable = treatSourceExternalAsUnresolvable,
            // Only the step's entity entry root is constrained by the entering lookup's key;
            // nested positions stay permissive.
            EntryKeyCoverage =
                step.Lookup is not null && targetSelectionSetId == step.RootSelectionSetId
                    ? step.Lookup.Requirements
                    : null
        };

        var (resolvable, partitionUnresolvable, partitionFieldsWithRequirements, _) =
            _partitioner.Partition(input);

        if (resolvable is not { Selections.Count: > 0 })
        {
            updatedStep = step;
            unresolvable = [];
            fieldsWithRequirements = [];
            return false;
        }

        fieldsWithRequirements = partitionFieldsWithRequirements;

        var existingSelectionSet = FindSelectionSet(
            step.Definition.SelectionSet,
            index,
            targetSelectionSetId);

        if (existingSelectionSet is not null)
        {
            var stepSiblings = new List<ScopedRequirementField>();
            CollectRequirementFields(existingSelectionSet, stepSiblings, selectionSetType, default);
            List<ScopedRequirementField>? siblings = null;
            List<ISelectionNode>? selectionsToInline = null;
            List<ISelectionNode>? collidingSelections = null;

            for (var i = 0; i < resolvable.Selections.Count; i++)
            {
                var selection = resolvable.Selections[i];

                if (selection is FieldNode field
                    && !IsResponseKeyAvailable(
                        stepSiblings,
                        CreateScopedRequirementField(field, selectionSetType, default),
                        field.Alias?.Value ?? field.Name.Value))
                {
                    if (siblings is null)
                    {
                        siblings = [.. stepSiblings];
                        CollectRequirementFields(resolvable, siblings, selectionSetType, default);
                        if (index.TryGetSelectionSet(targetSelectionSetId, out var originalSelections))
                        {
                            CollectRequirementFields(originalSelections, siblings, selectionSetType, default);
                        }
                    }

                    var scoped = CreateScopedRequirementField(field, selectionSetType, default);
                    var internalAlias = requirementAliases.MintAlias(field,
                        alias => IsResponseKeyAvailable(siblings, scoped, alias));
                    var aliasedField = CreateFieldWithAlias(field, internalAlias);

                    collidingSelections ??= [];
                    collidingSelections.Add(aliasedField);

                    if (selectionsToInline is null)
                    {
                        selectionsToInline = [with(resolvable.Selections.Count)];
                        for (var j = 0; j < i; j++)
                        {
                            selectionsToInline.Add(resolvable.Selections[j]);
                        }
                    }
                }
                else
                {
                    selectionsToInline?.Add(selection);
                }
            }

            if (collidingSelections is not null)
            {
                var conditions = Array.Empty<ExecutionNodeCondition>();

                if (!partitionUnresolvable.IsEmpty)
                {
                    var top = partitionUnresolvable.Peek();

                    if (top.SelectionSet.Id == targetSelectionSetId)
                    {
                        partitionUnresolvable = partitionUnresolvable.Pop(out top);
                        conditions = top.Conditions;

                        var mergedSelections = new List<ISelectionNode>(
                            top.SelectionSet.Node.Selections.Count + collidingSelections.Count);
                        mergedSelections.AddRange(top.SelectionSet.Node.Selections);
                        mergedSelections.AddRange(collidingSelections);
                        collidingSelections = mergedSelections;
                    }
                }

                var collidingSelectionSet = new SelectionSetNode(collidingSelections);
                index.Register(targetSelectionSetId, collidingSelectionSet);

                partitionUnresolvable = partitionUnresolvable.Push(
                    new ConditionedSelectionSet(
                        new SelectionSet(
                            targetSelectionSetId,
                            collidingSelectionSet,
                            selectionSetType,
                            path),
                        conditions));

                if (selectionsToInline is not { Count: > 0 })
                {
                    updatedStep = step;
                    unresolvable = partitionUnresolvable;
                    return true;
                }

                resolvable = resolvable.WithSelections(selectionsToInline);
            }
        }

        // the resolvable part of the requirement could be different from the requirement
        // if we are unable to inline the complete requirement into a single plan step.
        // in this case we will register the resolvable part as part of the requirements selection set
        // so that they logically belong together.
        if (resolvable != requirementSelections)
        {
            index.Register(targetSelectionSetId, resolvable);
        }

        var operation =
            InlineSelections(
                step.Definition,
                index,
                selectionSetType,
                targetSelectionSetId,
                resolvable);

        updatedStep = step with
        {
            Definition = operation,

            // the step containing the field requirements is now dependent on this step.
            Dependents = step.Dependents.Add(dependentStepId)
        };

        unresolvable = partitionUnresolvable;
        return true;
    }

    private static SelectionSetNode? FindSelectionSet(
        SelectionSetNode selectionSet,
        SelectionSetIndexBuilder index,
        uint targetSelectionSetId)
    {
        if (index.IsRegistered(selectionSet)
            && index.GetId(selectionSet) == targetSelectionSetId)
        {
            return selectionSet;
        }

        foreach (var selection in selectionSet.Selections)
        {
            switch (selection)
            {
                case FieldNode { SelectionSet: not null } field:
                {
                    var result = FindSelectionSet(
                        field.SelectionSet,
                        index,
                        targetSelectionSetId);

                    if (result is not null)
                    {
                        return result;
                    }

                    break;
                }

                case InlineFragmentNode inlineFragment:
                {
                    var result = FindSelectionSet(
                        inlineFragment.SelectionSet,
                        index,
                        targetSelectionSetId);

                    if (result is not null)
                    {
                        return result;
                    }

                    break;
                }
            }
        }

        return null;
    }

    private static FieldNode CreateFieldWithAlias(FieldNode field, string internalAlias)
        => new(
            field.Name,
            new NameNode(internalAlias),
            field.Directives,
            field.Arguments,
            field.SelectionSet);

    // Mints an alias for each requirement field that collides with a sibling client selection of the
    // selection set. With aliasTypeConditions set, a client field in an inline fragment at any depth
    // collides, and so do the fields inside type conditions of the requirements.
    private void MintSiblingCollisionAliases(
        SelectionSetNode requirements,
        uint selectionSetId,
        SelectionSetIndexBuilder index,
        RequirementAliasContext requirementAliases,
        ITypeDefinition? parentType = null)
    {
        if (index.TryGetSelectionSet(selectionSetId, out var siblingSelections))
        {
            var aliasTypeConditions = requirementAliases.AliasTypeConditions;
            var siblings = new List<ScopedRequirementField>();
            CollectRequirementFields(siblingSelections, siblings, parentType, default);

            foreach (var selection in requirements.Selections)
            {
                if (selection is FieldNode field
                    && HasArgumentConflict(field, siblingSelections.Selections, aliasTypeConditions))
                {
                    var scoped = CreateScopedRequirementField(field, parentType, default);
                    requirementAliases.MintAlias(field,
                        alias => IsResponseKeyAvailable(siblings, scoped, alias));
                }
                else if (aliasTypeConditions
                    && selection is InlineFragmentNode { TypeCondition: not null } fragment)
                {
                    foreach (var fragmentSelection in fragment.SelectionSet.Selections)
                    {
                        if (fragmentSelection is FieldNode fragmentField
                            && HasArgumentConflict(
                                fragmentField,
                                siblingSelections.Selections,
                                inlineFragments: true))
                        {
                            var fragmentType = GetRequirementFragmentType(fragment, parentType);
                            var types = NarrowRequirementTypes(default, fragment, fragmentType);
                            var scoped = CreateScopedRequirementField(fragmentField, fragmentType, types);
                            requirementAliases.MintAlias(fragmentField,
                                alias => IsResponseKeyAvailable(siblings, scoped, alias));
                        }
                    }
                }
            }
        }
    }

    private SelectionSetNode SeparateRequirementCollisions(
        SelectionSetNode requirements,
        List<ScopedRequirementField> siblings,
        ITypeDefinition? parentType,
        RequirementAliasContext aliases,
        SelectionSetIndexBuilder index)
    {
        return Rewrite(requirements, parentType, default, recordAliases: true);

        SelectionSetNode Rewrite(
            SelectionSetNode selectionSet,
            ITypeDefinition? selectionType,
            ImmutableArray<FusionObjectTypeDefinition> types,
            bool recordAliases)
        {
            List<ISelectionNode>? rewritten = null;
            for (var i = 0; i < selectionSet.Selections.Count; i++)
            {
                var selection = selectionSet.Selections[i];
                var updated = selection;

                if (selection is FieldNode field)
                {
                    var key = new RequirementFieldSelectionKey(field);
                    var scoped = CreateScopedRequirementField(field, selectionType, types);
                    if ((recordAliases && aliases.TryGetAlias(field, out _))
                        || !IsResponseKeyAvailable(siblings, scoped, scoped.ResponseName))
                    {
                        bool IsAvailable(string alias) => IsResponseKeyAvailable(siblings, scoped, alias);
                        bool IsPresent(string alias) => siblings.Any(sibling =>
                            alias.Equals(sibling.ResponseName, StringComparison.Ordinal)
                            && key.Matches(sibling.Field)
                            && TypesOverlap(types, sibling.Types));

                        string alias;
                        if (recordAliases)
                        {
                            alias = aliases.MintAlias(field, IsAvailable, IsPresent);
                        }
                        else
                        {
                            aliases.Adopt(aliases.Registry.GetOrAdd(field, out alias, IsAvailable, IsPresent));
                        }

                        field = CreateFieldWithAlias(field, alias);
                    }

                    if (field.SelectionSet is { } children)
                    {
                        var childSiblings = new List<ScopedRequirementField>();
                        foreach (var sibling in siblings)
                        {
                            if (sibling.Field.SelectionSet is { } siblingChildren
                                && sibling.ResponseName.Equals(
                                    field.Alias?.Value ?? field.Name.Value, StringComparison.Ordinal)
                                && key.Matches(sibling.Field)
                                && TypesOverlap(types, sibling.Types))
                            {
                                CollectRequirementFields(
                                    siblingChildren, childSiblings, sibling.OutputType?.NamedType(), default);
                            }
                        }

                        var childAliases = new RequirementAliasContext(
                            [], aliases.Registry, aliases.AliasTypeConditions);
                        var rewrittenChildren = SeparateRequirementCollisions(
                            children, childSiblings, scoped.OutputType?.NamedType(), childAliases, index);
                        aliases.Adopt(childAliases.Registry);
                        if (!ReferenceEquals(children, rewrittenChildren))
                        {
                            field = field.WithSelectionSet(rewrittenChildren);
                        }
                    }

                    siblings.Add(scoped with { Field = field });
                    updated = field;
                }
                else if (selection is InlineFragmentNode fragment)
                {
                    var fragmentType = GetRequirementFragmentType(fragment, selectionType);
                    var fragmentTypes = NarrowRequirementTypes(types, fragment, fragmentType);
                    var children = Rewrite(
                        fragment.SelectionSet, fragmentType, fragmentTypes, aliases.AliasTypeConditions);
                    if (!ReferenceEquals(fragment.SelectionSet, children))
                    {
                        updated = fragment.WithSelectionSet(children);
                    }
                }

                if (!ReferenceEquals(selection, updated))
                {
                    rewritten ??= [.. selectionSet.Selections];
                    rewritten[i] = updated;
                }
            }

            if (rewritten is null)
            {
                return selectionSet;
            }

            var result = selectionSet.WithSelections(rewritten);
            if (index.IsRegistered(selectionSet))
            {
                index.Register(selectionSet, result);
            }

            return result;
        }
    }

    private void CollectRequirementFields(
        SelectionSetNode selectionSet,
        List<ScopedRequirementField> fields,
        ITypeDefinition? parentType,
        ImmutableArray<FusionObjectTypeDefinition> types)
        => CollectRequirementFields(selectionSet, fields, parentType, types,
            compareDeclaredInterface: false);

    private void CollectRequirementFields(
        SelectionSetNode selectionSet,
        List<ScopedRequirementField> fields,
        ITypeDefinition? parentType,
        ImmutableArray<FusionObjectTypeDefinition> types,
        bool compareDeclaredInterface)
    {
        foreach (var selection in selectionSet.Selections)
        {
            if (selection is FieldNode field)
            {
                fields.Add(CreateScopedRequirementField(field, parentType, types));
            }
            else if (selection is InlineFragmentNode fragment)
            {
                var fragmentType = GetRequirementFragmentType(fragment, parentType);
                var sameScope = compareDeclaredInterface
                    && ReferenceEquals(parentType, fragmentType);
                var fragmentTypes = sameScope
                    ? types
                    : NarrowRequirementTypes(
                        compareDeclaredInterface ? [] : types,
                        fragment,
                        fragmentType);
                CollectRequirementFields(
                    fragment.SelectionSet, fields, fragmentType, fragmentTypes, sameScope);
            }
        }
    }

    private ScopedRequirementField CreateScopedRequirementField(
        FieldNode field,
        ITypeDefinition? parentType,
        ImmutableArray<FusionObjectTypeDefinition> types)
    {
        IType? outputType = null;
        if (field.Name.Value.Equals(IntrospectionFieldNames.TypeName, StringComparison.Ordinal))
        {
            outputType = new NonNullType(_schema.Types.GetType("String", allowInaccessibleFields: true));
        }
        else if (parentType is FusionComplexTypeDefinition complexType
            && complexType.Fields.TryGetField(field.Name.Value, allowInaccessibleFields: true, out var definition))
        {
            outputType = definition.Type;
        }

        return new ScopedRequirementField(field, types, outputType);
    }

    private ITypeDefinition? GetRequirementFragmentType(InlineFragmentNode fragment, ITypeDefinition? parentType)
        => fragment.TypeCondition is { } condition
            ? _schema.Types.GetType(condition.Name.Value, allowInaccessibleFields: true)
            : parentType;

    private ImmutableArray<FusionObjectTypeDefinition> NarrowRequirementTypes(
        ImmutableArray<FusionObjectTypeDefinition> types,
        InlineFragmentNode fragment,
        ITypeDefinition? fragmentType)
    {
        if (fragment.TypeCondition is null || fragmentType is null)
        {
            return types;
        }

        var possibleTypes = _schema.GetPossibleTypes(fragmentType, includeInaccessible: true);
        return types.IsDefault ? possibleTypes : [.. types.Where(possibleTypes.Contains)];
    }

    private static bool TypesOverlap(
        ImmutableArray<FusionObjectTypeDefinition> left,
        ImmutableArray<FusionObjectTypeDefinition> right)
        => (left.IsDefault || !left.IsEmpty)
            && (right.IsDefault || !right.IsEmpty)
            && (left.IsDefault || right.IsDefault || left.Any(right.Contains));

    private bool IsResponseKeyAvailable(
        List<ScopedRequirementField> siblings,
        ScopedRequirementField field,
        string responseName)
    {
        var key = new RequirementFieldSelectionKey(field.Field);
        foreach (var sibling in siblings)
        {
            if (responseName.Equals(sibling.ResponseName, StringComparison.Ordinal)
                && ((!key.Matches(sibling.Field) && TypesOverlap(field.Types, sibling.Types))
                    || !HaveCompatibleResponseShapes(field, sibling)))
            {
                return false;
            }
        }

        return true;
    }

    private bool HaveCompatibleResponseShapes(ScopedRequirementField left, ScopedRequirementField right)
    {
        if (left.OutputType is not { } leftType || right.OutputType is not { } rightType)
        {
            return true;
        }

        while (true)
        {
            if (leftType is NonNullType leftNonNull && rightType is NonNullType rightNonNull)
            {
                leftType = leftNonNull.InnerType();
                rightType = rightNonNull.InnerType();
            }
            else if (leftType is ListType leftList && rightType is ListType rightList)
            {
                leftType = leftList.ElementType;
                rightType = rightList.ElementType;
            }
            else if (leftType is NonNullType or ListType || rightType is NonNullType or ListType)
            {
                return false;
            }
            else
            {
                break;
            }
        }

        var leftNamed = leftType.NamedType();
        var rightNamed = rightType.NamedType();
        if (leftNamed.Kind is TypeKind.Scalar or TypeKind.Enum || rightNamed.Kind is TypeKind.Scalar or TypeKind.Enum)
        {
            return leftNamed.Kind == rightNamed.Kind
                && leftNamed.Name.Equals(rightNamed.Name, StringComparison.Ordinal);
        }

        if (left.Field.SelectionSet is not { } leftSelections || right.Field.SelectionSet is not { } rightSelections
            || (ReferenceEquals(leftNamed, rightNamed) && ReferenceEquals(leftSelections, rightSelections)))
        {
            return true;
        }

        var leftFields = new List<ScopedRequirementField>();
        var rightFields = new List<ScopedRequirementField>();
        CollectRequirementFields(leftSelections, leftFields, leftNamed, default);
        CollectRequirementFields(rightSelections, rightFields, rightNamed, default);
        foreach (var leftChild in leftFields)
        {
            foreach (var rightChild in rightFields)
            {
                if (leftChild.ResponseName.Equals(rightChild.ResponseName, StringComparison.Ordinal)
                    && !HaveCompatibleResponseShapes(leftChild, rightChild))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private readonly record struct ScopedRequirementField(
        FieldNode Field,
        ImmutableArray<FusionObjectTypeDefinition> Types,
        IType? OutputType)
    {
        public string ResponseName => Field.Alias?.Value ?? Field.Name.Value;
    }

    // Mints and applies the aliases of requirement fields that collide with sibling selections. With
    // aliasTypeConditions set, fields inside inline fragments with a type condition are aliased too.
    private sealed class RequirementAliasContext(
        ImmutableArray<IValueSelectionNode?> fieldSelectionMaps,
        RequirementAliasRegistry registry,
        bool aliasTypeConditions)
    {
        private readonly Dictionary<IValueSelectionNode, string> _aliasesByMap = [];
        private readonly List<RequirementFieldAlias> _aliases = [];
        private RequirementAliasRegistry _registry = registry;

        public RequirementAliasRegistry Registry => _registry;

        public bool AliasTypeConditions => aliasTypeConditions;

        public IReadOnlyList<RequirementFieldAlias> Aliases => _aliases;

        public void Adopt(RequirementAliasRegistry registry) => _registry = registry;

        public string? GetInternalAlias(IValueSelectionNode fieldSelectionMap)
            => _aliasesByMap.GetValueOrDefault(fieldSelectionMap);

        public string MintAlias(
            FieldNode field,
            Func<string, bool>? isAvailable = null,
            Func<string, bool>? isPresent = null)
        {
            var key = new RequirementFieldSelectionKey(field);
            for (var i = 0; i < _aliases.Count; i++)
            {
                var existing = _aliases[i];
                if (!existing.Key.Matches(field))
                {
                    continue;
                }

                if (isAvailable?.Invoke(existing.Alias) != false)
                {
                    return existing.Alias;
                }

                _registry = _registry.GetOrAdd(field, out var replacement, isAvailable, isPresent);
                _aliases[i] = new RequirementFieldAlias(key, replacement);
                RecordMapAliases(key, replacement);
                return replacement;
            }

            _registry = _registry.GetOrAdd(field, out var alias, isAvailable, isPresent);
            _aliases.Add(new RequirementFieldAlias(key, alias));
            RecordMapAliases(key, alias);
            return alias;
        }

        public SelectionSetNode ApplyAliases(SelectionSetNode selectionSet)
        {
            if (_aliases.Count == 0)
            {
                return selectionSet;
            }

            List<ISelectionNode>? selections = null;

            for (var i = 0; i < selectionSet.Selections.Count; i++)
            {
                var selection = selectionSet.Selections[i];
                var rewritten = selection;

                if (selection is FieldNode field && TryGetAlias(field, out var alias))
                {
                    rewritten = field.Alias?.Value.Equals(alias, StringComparison.Ordinal) == true
                        ? field
                        : CreateFieldWithAlias(field, alias);
                }
                else if (aliasTypeConditions
                    && selection is InlineFragmentNode { TypeCondition: not null } fragment)
                {
                    var fragmentSelections = ApplyAliases(fragment.SelectionSet);

                    if (!ReferenceEquals(fragmentSelections, fragment.SelectionSet))
                    {
                        rewritten = new InlineFragmentNode(
                            fragment.Location,
                            fragment.TypeCondition,
                            fragment.Directives,
                            fragmentSelections);
                    }
                }

                if (!ReferenceEquals(rewritten, selection) && selections is null)
                {
                    selections = [with(selectionSet.Selections.Count)];
                    for (var j = 0; j < i; j++)
                    {
                        selections.Add(selectionSet.Selections[j]);
                    }
                }

                selections?.Add(rewritten);
            }

            return selections is null ? selectionSet : selectionSet.WithSelections(selections);
        }

        public bool TryGetAlias(
            FieldNode field,
            [NotNullWhen(true)] out string? alias)
        {
            for (var i = 0; i < _aliases.Count; i++)
            {
                if (_aliases[i].Key.Matches(field))
                {
                    alias = _aliases[i].Alias;
                    return true;
                }
            }

            alias = null;
            return false;
        }

        private void RecordMapAliases(RequirementFieldSelectionKey key, string alias)
        {
            for (var i = 0; i < fieldSelectionMaps.Length; i++)
            {
                var map = fieldSelectionMaps[i];

                if (map is null
                    || !MatchesSingleParentSelection(map, key))
                {
                    continue;
                }

                _aliasesByMap[map] = alias;
            }
        }

        private static bool MatchesSingleParentSelection(
            IValueSelectionNode map,
            RequirementFieldSelectionKey key)
        {
            if (!UsesExtendedRequirementSyntax(map))
            {
                return TryCreateRootFieldSelectionKey(map, out var mapKey) && key.Equals(mapKey);
            }

            // Inspect the same parent dependencies used to plan the producer, not the nested reads.
            var selections = ValueSelectionToSelectionSetRewriter.Rewrite([map]);
            var matched = false;
            return MatchesRootSelections(selections, key, ref matched) && matched;
        }

        private static bool MatchesRootSelections(
            SelectionSetNode selections,
            RequirementFieldSelectionKey key,
            ref bool matched)
        {
            foreach (var selection in selections.Selections)
            {
                switch (selection)
                {
                    case FieldNode field when key.Matches(field):
                        matched = true;
                        break;

                    case InlineFragmentNode fragment
                        when MatchesRootSelections(fragment.SelectionSet, key, ref matched):
                        break;

                    default:
                        return false;
                }
            }

            return true;
        }

        private static bool TryCreateRootFieldSelectionKey(
            IValueSelectionNode selection,
            out RequirementFieldSelectionKey key)
        {
            switch (selection)
            {
                case PathNode { ContextName: not null }:
                    key = default;
                    return false;

                case PathNode path:
                    return TryCreateRootFieldSelectionKey(path.PathSegment, out key);

                case PathObjectValueSelectionNode pathObject:
                    return TryCreateRootFieldSelectionKey(pathObject.Path, out key);

                case PathListValueSelectionNode pathList:
                    return TryCreateRootFieldSelectionKey(pathList.Path, out key);

                case ObjectValueSelectionNode { Fields.Length: 1 } objectValue:
                    var field = objectValue.Fields[0];

                    if (field.ValueSelection is null)
                    {
                        key = new RequirementFieldSelectionKey(
                            field.Name.Value,
                            FieldSelectionMapValueNodeConverter.Convert(field.Arguments));
                        return true;
                    }

                    return TryCreateRootFieldSelectionKey(field.ValueSelection, out key);

                default:
                    key = default;
                    return false;
            }
        }

        private static bool TryCreateRootFieldSelectionKey(
            PathSegmentNode pathSegment,
            out RequirementFieldSelectionKey key)
        {
            key = new RequirementFieldSelectionKey(
                pathSegment.FieldName.Value,
                FieldSelectionMapValueNodeConverter.Convert(pathSegment.Arguments));
            return true;
        }
    }

    private readonly struct RequirementFieldSelectionKey
    {
        private readonly IReadOnlyList<ArgumentNode> _arguments;

        public RequirementFieldSelectionKey(FieldNode field)
            : this(field.Name.Value, field.Arguments)
        {
        }

        public RequirementFieldSelectionKey(string name, IReadOnlyList<ArgumentNode> arguments)
        {
            Name = name;
            _arguments = arguments;
        }

        public string Name { get; }

        public bool Matches(FieldNode field)
            => string.Equals(Name, field.Name.Value, StringComparison.Ordinal)
                && ArgumentsEqual(_arguments, field.Arguments);

        public bool Equals(RequirementFieldSelectionKey other)
            => string.Equals(Name, other.Name, StringComparison.Ordinal)
                && ArgumentsEqual(_arguments, other._arguments);

        private static bool ArgumentsEqual(
            IReadOnlyList<ArgumentNode> left,
            IReadOnlyList<ArgumentNode> right)
        {
            if (left.Count != right.Count)
            {
                return false;
            }

            for (var i = 0; i < left.Count; i++)
            {
                if (!SyntaxComparer.BySyntax.Equals(left[i], right[i]))
                {
                    return false;
                }
            }

            return true;
        }
    }

    private readonly struct RequirementFieldAlias(RequirementFieldSelectionKey key, string alias)
    {
        public RequirementFieldSelectionKey Key { get; } = key;

        public string Alias { get; } = alias;
    }

    /// <summary>
    /// An operation-level registry that assigns a stable internal alias to each distinct
    /// requirement-field identity (field name and arguments). Identical identities from any
    /// requiring field resolve to the same alias so their fetches merge, while identities that
    /// differ by arguments receive distinct aliases. The registry is threaded through the plan
    /// node like other operation-level plan state and is immutable so planner branches stay
    /// isolated.
    /// </summary>
    internal readonly struct RequirementAliasRegistry
    {
        private readonly ImmutableArray<RequirementFieldAlias> _entries;

        private readonly int _nextAliasId;

        private RequirementAliasRegistry(ImmutableArray<RequirementFieldAlias> entries, int nextAliasId)
        {
            _entries = entries;
            _nextAliasId = nextAliasId;
        }

        public static RequirementAliasRegistry Empty { get; } = new([], 0);

        public RequirementAliasRegistry GetOrAdd(
            FieldNode field,
            out string alias,
            Func<string, bool>? isAvailable,
            Func<string, bool>? isPresent)
        {
            string? reusable = null;
            foreach (var entry in _entries)
            {
                if (!entry.Key.Matches(field) || isAvailable?.Invoke(entry.Alias) == false)
                {
                    continue;
                }

                if (isPresent is null || isPresent(entry.Alias))
                {
                    alias = entry.Alias;
                    return this;
                }

                reusable ??= entry.Alias;
            }

            if (reusable is not null)
            {
                alias = reusable;
                return this;
            }

            var nextAliasId = _nextAliasId;
            do
            {
                alias = $"fusion__requirement_{field.Name.Value}_{nextAliasId++}";
            } while (isAvailable?.Invoke(alias) == false);

            return new(
                _entries.Add(new RequirementFieldAlias(new RequirementFieldSelectionKey(field), alias)), nextAliasId);
        }
    }

    private static bool HasArgumentConflict(
        FieldNode requirementField,
        IReadOnlyList<ISelectionNode> existingSelections,
        bool inlineFragments)
    {
        if (HasArgumentConflict(requirementField, existingSelections))
        {
            return true;
        }

        if (!inlineFragments)
        {
            return false;
        }

        foreach (var selection in existingSelections)
        {
            if (selection is InlineFragmentNode fragment
                && HasArgumentConflict(
                    requirementField,
                    fragment.SelectionSet.Selections,
                    inlineFragments: true))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasArgumentConflict(
        FieldNode requirementField,
        IReadOnlyList<ISelectionNode> existingSelections)
    {
        var responseName = requirementField.Alias?.Value ?? requirementField.Name.Value;

        foreach (var selection in existingSelections)
        {
            if (selection is not FieldNode existingField)
            {
                continue;
            }

            var existingResponseName = existingField.Alias?.Value ?? existingField.Name.Value;

            if (!responseName.Equals(existingResponseName, StringComparison.Ordinal))
            {
                continue;
            }

            if (!new RequirementFieldSelectionKey(requirementField).Matches(existingField))
            {
                return true;
            }
        }

        return false;
    }

    private OperationDefinitionNode InlineSelectionsIntoOverallOperation(
        OperationDefinitionNode operation,
        SelectionSetIndexBuilder index,
        ITypeDefinition selectionSetType,
        uint targetSelectionSetId,
        SelectionSetNode selectionsToInline)
    {
        // If we're looking for a selection set in the overall operation,
        // we need to ensure that we're not looking for a cloned selection set
        // and instead are looking for the original selection set.
        // Cloned selections can happen for instance if we're expanding an interface
        // selection set to multiple selection sets for each concrete type.
        if (index.TryGetOriginalIdFromCloned(targetSelectionSetId, out var originalId))
        {
            targetSelectionSetId = originalId;
        }

        if (index.TryTakeConcreteBranchScope(
            targetSelectionSetId,
            out var branchScope))
        {
            index.Register(targetSelectionSetId, selectionsToInline);

            selectionsToInline = new SelectionSetNode(
            [
                new InlineFragmentNode(
                    null,
                    new NamedTypeNode(branchScope.TypeCondition),
                    [],
                    selectionsToInline)
            ]);

            targetSelectionSetId = branchScope.ParentSelectionSetId;
        }

        return InlineSelections(
            operation,
            index,
            selectionSetType,
            targetSelectionSetId,
            selectionsToInline,
            inlineInternal: true);
    }

    internal static void RegisterRequirementSelectionSets(
        SelectionSetNode selectionSet,
        SelectionSetIndexBuilder index)
    {
        var backlog = new Stack<SelectionSetNode>();
        backlog.Push(selectionSet);

        while (backlog.TryPop(out var current))
        {
            if (!index.IsRegistered(current))
            {
                index.Register(current);
            }

            foreach (var selection in current.Selections)
            {
                switch (selection)
                {
                    case FieldNode { SelectionSet: { } fieldSelectionSet }:
                        backlog.Push(fieldSelectionSet);
                        break;

                    case InlineFragmentNode { SelectionSet: { } fragmentSelectionSet }:
                        backlog.Push(fragmentSelectionSet);
                        break;
                }
            }
        }
    }

    private OperationDefinitionNode InlineSelections(
        OperationDefinitionNode operation,
        SelectionSetIndexBuilder index,
        ITypeDefinition selectionSetType,
        uint targetSelectionSetId,
        SelectionSetNode selectionsToInline,
        bool inlineInternal = false)
    {
        List<SelectionSetNode>? backlog = null;
        var didInline = false;

        var rewriter = SyntaxRewriter.Create<List<ISyntaxNode>>(
            rewrite: (node, path) =>
            {
                if (node is not SelectionSetNode selectionSet)
                {
                    return node;
                }

                // if the node was rewritten we keep track that the rewritten node and
                // the original node are semantically equivalent.
                var originalSelectionSet = (SelectionSetNode)path.Peek();
                var id = index.GetId(originalSelectionSet);

                if (!ReferenceEquals(originalSelectionSet, selectionSet))
                {
                    index.Register(originalSelectionSet, selectionSet);
                }

                if (targetSelectionSetId != id)
                {
                    return node;
                }

                SelectionSetNode newSelectionSet;

                if (inlineInternal)
                {
                    var size = selectionSet.Selections.Count + selectionsToInline.Selections.Count;
                    var selections = new List<ISelectionNode>(size);
                    selections.AddRange(originalSelectionSet.Selections);

                    foreach (var selection in selectionsToInline.Selections)
                    {
                        var markedSelection = MarkInternalSubtree(selection, index);

                        selections.Add(markedSelection);

                        switch (markedSelection)
                        {
                            case FieldNode field:
                                IndexInternalSelections(field.SelectionSet, index, ref backlog);
                                break;

                            case InlineFragmentNode inlineFragment:
                                IndexInternalSelections(inlineFragment.SelectionSet, index, ref backlog);
                                break;
                        }
                    }

                    newSelectionSet = new SelectionSetNode(selections);
                }
                else
                {
                    newSelectionSet = _mergeRewriter.Merge(
                        selectionSet,
                        selectionsToInline,
                        selectionSetType,
                        index);
                }

                didInline = true;

                index.Register(originalSelectionSet, newSelectionSet);
                return newSelectionSet;
            },
            enter: (node, path) =>
            {
                path.Push(node);
                return path;
            },
            leave: (_, path) => path.Pop());

        var rewrittenOperation = (OperationDefinitionNode)rewriter.Rewrite(operation, [])!;

        if (!didInline)
        {
            throw new InvalidOperationException(
                $"Selections `{selectionsToInline}` could not be inlined into selection set of type "
                + $"'{selectionSetType.Name}', as no selection set with the id {targetSelectionSetId} was found.");
        }

        return rewrittenOperation;

        static ISelectionNode MarkInternalSubtree(
            ISelectionNode selection,
            SelectionSetIndexBuilder index)
        {
            switch (selection)
            {
                case FieldNode field:
                    var fieldWithDirectives = field.WithDirectives(AddInternalDirective(field));

                    if (field.SelectionSet is null)
                    {
                        return fieldWithDirectives;
                    }

                    return fieldWithDirectives.WithSelectionSet(
                        MarkInternalSelections(field.SelectionSet, index));

                case InlineFragmentNode { SelectionSet: { } selectionSet } inlineFragment:
                    return inlineFragment.WithSelectionSet(MarkInternalSelections(selectionSet, index));

                default:
                    return selection;
            }
        }

        static SelectionSetNode MarkInternalSelections(
            SelectionSetNode selectionSet,
            SelectionSetIndexBuilder index)
        {
            var selections = new List<ISelectionNode>(selectionSet.Selections.Count);

            foreach (var childSelection in selectionSet.Selections)
            {
                selections.Add(MarkInternalSubtree(childSelection, index));
            }

            var markedSelectionSet = selectionSet.WithSelections(selections);

            if (!index.IsRegistered(selectionSet))
            {
                index.Register(selectionSet);
            }

            index.Register(selectionSet, markedSelectionSet);

            return markedSelectionSet;
        }

        static IReadOnlyList<DirectiveNode> AddInternalDirective(IHasDirectives selection)
        {
            var directives = new List<DirectiveNode>(selection.Directives.Count + 1);

            if (selection.Directives.Count > 0)
            {
                directives.AddRange(selection.Directives);
            }

            if (!directives.Any(t => t.Name.Value.Equals("fusion__requirement", StringComparison.Ordinal)))
            {
                directives.Add(new DirectiveNode("fusion__requirement"));
            }

            return directives;
        }

        // when we inline selections into the internal operation definition
        // we inline them as separate non-mergeable. This is so we can better
        // keep track of what is data and what is requirement.
        //
        static void IndexInternalSelections(
            SelectionSetNode? selectionSet,
            SelectionSetIndexBuilder index,
            ref List<SelectionSetNode>? backlog)
        {
            if (selectionSet is null)
            {
                return;
            }

            backlog ??= [];
            backlog.Clear();
            backlog.Push(selectionSet);

            while (backlog.TryPop(out var current))
            {
                if (!index.IsRegistered(current))
                {
                    index.Register(current);
                }

                foreach (var selection in current.Selections)
                {
                    switch (selection)
                    {
                        case FieldNode { SelectionSet: { } fieldSelectionSet }:
                            backlog.Push(fieldSelectionSet);
                            break;

                        case InlineFragmentNode { SelectionSet: { } fragmentSelectionSet }:
                            backlog.Push(fragmentSelectionSet);
                            break;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Returns whether the composite schema has any interface field whose ownership diverges
    /// across concrete types (see <see cref="InterfaceFieldOwnershipDiverges"/>). The result is
    /// computed once per schema and cached so that operations against a schema without divergence
    /// (the common case) skip the expansion walk entirely.
    /// </summary>
    private bool SchemaHasDivergentInterfaceFields()
    {
        if (_schemaHasDivergentInterfaceFields is { } cached)
        {
            return cached;
        }

        var result = false;

        foreach (var type in _schema.Types)
        {
            if (type is not FusionInterfaceTypeDefinition interfaceType)
            {
                continue;
            }

            foreach (var field in interfaceType.Fields)
            {
                if (InterfaceFieldOwnershipDiverges(interfaceType, field.Name))
                {
                    result = true;
                    break;
                }
            }

            if (result)
            {
                break;
            }
        }

        _schemaHasDivergentInterfaceFields = result;
        return result;
    }

    /// <summary>
    /// Expands interface-level fields whose ownership diverges across concrete types into a
    /// per-concrete inline fragment (one <c>... on ConcreteType { field }</c> per possible type),
    /// leaving every non-diverging selection untouched.
    /// </summary>
    /// <remarks>
    /// The rewrite is response equivalent to the un-expanded operation: each fragment reuses the
    /// original field node verbatim, so its response name (alias), argument values, and directives
    /// (for example <c>@skip</c>/<c>@include</c>) are preserved on every copy, and the runtime
    /// response shape is unchanged. It merely moves the field from the interface level to the
    /// concrete level so a source schema that no longer owns the field on a concrete type (for
    /// example after an <c>@override</c>) routes that branch to the owner instead of resolving a
    /// stale value at the interface level.
    /// </remarks>
    private OperationDefinitionNode ExpandDivergentInterfaceFields(
        OperationDefinitionNode operation,
        ITypeDefinition rootType)
    {
        var rewriter = SyntaxRewriter.Create<Stack<ITypeDefinition>>(
            (node, path) =>
            {
                if (node is not SelectionSetNode selectionSet
                    || path.Peek() is not FusionInterfaceTypeDefinition interfaceType)
                {
                    return node;
                }

                List<ISelectionNode>? rewritten = null;
                Dictionary<int, List<(int Index, FieldNode Field)>>? merged = null;

                for (var i = 0; i < selectionSet.Selections.Count; i++)
                {
                    var selection = selectionSet.Selections[i];

                    // A field selected directly on an interface can look resolvable in a source
                    // schema because the interface declares it there, even though a concrete type
                    // that implements the interface there no longer owns the field (for example
                    // after an @override moved it to another schema). Expanding the field into a
                    // per-concrete inline fragment lets the planner route each branch to its owner
                    // instead of resolving a stale value at the interface level.
                    if (selection is FieldNode fieldNode
                        && !fieldNode.Name.Value.Equals(IntrospectionFieldNames.TypeName)
                        && InterfaceFieldOwnershipDiverges(interfaceType, fieldNode.Name.Value))
                    {
                        rewritten ??= [.. selectionSet.Selections.Take(i)];

                        foreach (var possibleType in _schema.GetPossibleTypes(interfaceType, includeInaccessible: true))
                        {
                            // A sibling fragment on the same type receives the field, so the
                            // concrete selections are planned as one branch instead of two
                            // identical lookups that target the same path.
                            var fragmentIndex = IndexOfPlainInlineFragment(selectionSet, possibleType.Name);

                            if (fragmentIndex == -1)
                            {
                                rewritten.Add(new InlineFragmentNode(
                                    null,
                                    new NamedTypeNode(possibleType.Name),
                                    [],
                                    new SelectionSetNode([fieldNode])));
                            }
                            else if (!((InlineFragmentNode)selectionSet.Selections[fragmentIndex])
                                .SelectionSet.Selections.Contains(fieldNode, SyntaxComparer.BySyntax))
                            {
                                merged ??= [];

                                if (!merged.TryGetValue(fragmentIndex, out var fields))
                                {
                                    fields = [];
                                    merged.Add(fragmentIndex, fields);
                                }

                                fields.Add((i, fieldNode));
                            }
                        }
                    }
                    else
                    {
                        rewritten?.Add(selection);
                    }
                }

                if (rewritten is null)
                {
                    return node;
                }

                if (merged is not null)
                {
                    foreach (var (fragmentIndex, fields) in merged)
                    {
                        var fragment = (InlineFragmentNode)selectionSet.Selections[fragmentIndex];
                        var selections = new List<ISelectionNode>();

                        // Fields written before the fragment lead its selections and fields written
                        // after it trail them, which keeps the response order of the document.
                        foreach (var (index, field) in fields)
                        {
                            if (index < fragmentIndex)
                            {
                                selections.Add(field);
                            }
                        }

                        selections.AddRange(fragment.SelectionSet.Selections);

                        foreach (var (index, field) in fields)
                        {
                            if (index > fragmentIndex)
                            {
                                selections.Add(field);
                            }
                        }

                        rewritten[rewritten.IndexOf(fragment)] =
                            fragment.WithSelectionSet(fragment.SelectionSet.WithSelections(selections));
                    }
                }

                return selectionSet.WithSelections(rewritten);
            },
            (node, path) =>
            {
                if (node is FieldNode { SelectionSet: not null } fieldNode
                    && path.Peek() is FusionComplexTypeDefinition complexType)
                {
                    var field = complexType.Fields.GetField(fieldNode.Name.Value, allowInaccessibleFields: true);

                    path.Push(field.Type.NamedType());
                }
                else if (node is InlineFragmentNode { TypeCondition: { } typeCondition })
                {
                    path.Push(_schema.Types.GetType(typeCondition.Name.Value, allowInaccessibleFields: true));
                }

                return path;
            },
            (node, path) =>
            {
                if (node is FieldNode { SelectionSet: not null } or InlineFragmentNode { TypeCondition: not null })
                {
                    path.Pop();
                }
            });

        var context = new Stack<ITypeDefinition>();
        context.Push(rootType);

        return (OperationDefinitionNode)rewriter.Rewrite(operation, context)!;
    }

    /// <summary>
    /// Returns the index of the first inline fragment in <paramref name="selectionSet"/> whose
    /// type condition is <paramref name="typeName"/> and that has no directives, or -1 if none exists.
    /// </summary>
    private static int IndexOfPlainInlineFragment(SelectionSetNode selectionSet, string typeName)
    {
        for (var i = 0; i < selectionSet.Selections.Count; i++)
        {
            if (selectionSet.Selections[i] is InlineFragmentNode { TypeCondition: { } typeCondition } fragment
                && fragment.Directives.Count == 0
                && typeCondition.Name.Value.Equals(typeName, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Determines whether a field declared on an interface has diverging ownership across the
    /// interface's possible object types. Divergence occurs when a source schema declares the
    /// field on the interface, yet a concrete type that implements the interface in that schema
    /// does not own the field there (for example after an <c>@override</c> moved the field to
    /// another schema). Such a field cannot be resolved uniformly at the interface level.
    /// </summary>
    private bool InterfaceFieldOwnershipDiverges(
        FusionInterfaceTypeDefinition interfaceType,
        string fieldName)
    {
        if (!interfaceType.Fields.TryGetField(fieldName, allowInaccessibleFields: true, out var interfaceField))
        {
            return false;
        }

        foreach (var interfaceSource in interfaceField.Sources)
        {
            // Requirements keep their existing requirement-inlining handling, and an external
            // interface field is not claimed as resolvable by that schema in the first place.
            if (interfaceSource.IsExternal || interfaceSource.Requirements is not null)
            {
                continue;
            }

            var schemaName = interfaceSource.SchemaName;

            foreach (var possibleType in _schema.GetPossibleTypes(interfaceType, includeInaccessible: true))
            {
                // Only concrete types this schema can return through the interface are relevant.
                if (!possibleType.Sources.TryGetMember(schemaName, out var typeSource)
                    || !typeSource.Implements.Contains(interfaceType.Name))
                {
                    continue;
                }

                if (!possibleType.Fields.TryGetField(fieldName, allowInaccessibleFields: true, out var concreteField)
                    || !concreteField.Sources.TryGetMember(schemaName, out var concreteSource)
                    || concreteSource.IsExternal)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private OperationDefinitionNode AddTypeNameToAbstractSelections(
        OperationDefinitionNode operation,
        ITypeDefinition rootType)
    {
        var rewriter = SyntaxRewriter.Create<Stack<ITypeDefinition>>(
            (node, path) =>
            {
                if (node is not FieldNode { SelectionSet: { } selectionSet } fieldNode)
                {
                    return node;
                }

                var type = path.Peek();

                if (type.IsAbstractType() && !selectionSet.Selections.Any(IsTypeNameSelection))
                {
                    // we add the __typename field to all selection sets that have
                    // an abstract type context as we need the type context for
                    // runtime decisions.
                    //
                    // The __typename field is marked as a requirement to differentiate between a user
                    // required __typename and a runtime required type information.
                    var typenameNode = new FieldNode(IntrospectionFieldNames.TypeName)
                        .WithDirectives([new DirectiveNode("fusion__requirement")]);

                    return fieldNode.WithSelectionSet(new SelectionSetNode([
                        typenameNode, .. selectionSet.Selections
                    ]));
                }

                return node;
            },
            (node, path) =>
            {
                if (node is FieldNode { SelectionSet: not null } fieldNode
                    && path.Peek() is FusionComplexTypeDefinition complexType)
                {
                    var field = complexType.Fields.GetField(fieldNode.Name.Value, allowInaccessibleFields: true);

                    path.Push(field.Type.NamedType());
                }
                else if (node is InlineFragmentNode { TypeCondition: { } typeCondition })
                {
                    path.Push(_schema.Types.GetType(typeCondition.Name.Value, allowInaccessibleFields: true));
                }

                return path;
            },
            (node, path) =>
            {
                if (node is FieldNode { SelectionSet: not null } or InlineFragmentNode { TypeCondition: not null })
                {
                    path.Pop();
                }
            });

        var context = new Stack<ITypeDefinition>();
        context.Push(rootType);

        return (OperationDefinitionNode)rewriter.Rewrite(operation, context)!;
    }

    private static bool IsTypeNameSelection(ISelectionNode selection)
    {
        if (selection is FieldNode field)
        {
            return field.Name.Value.Equals(IntrospectionFieldNames.TypeName)
                && field.Alias is null;
        }

        return false;
    }

    private AncestorStepMatch? TryFindAncestorStepForRequirement(
        OperationDefinitionNode internalOperation,
        ImmutableList<PlanStep> steps,
        SelectionSetIndexBuilder index,
        uint targetSelectionSetId,
        SelectionPath targetPath)
    {
        // Walk the internal operation AST depth-first, tracking:
        // - A stack of (SelectionSetNode, ISelectionNode, ITypeDefinition) from root to current
        // - The current type at each level
        var path = new List<(SelectionSetNode SelectionSet, ISelectionNode ConnectingNode, ITypeDefinition Type)>();
        var rootType = _schema.GetOperationType(internalOperation.Operation);

        return WalkSelectionSet(
            internalOperation.SelectionSet, rootType, path,
            SelectionPath.Root, _schema, steps, index, targetSelectionSetId, targetPath);

        static AncestorStepMatch? WalkSelectionSet(
            SelectionSetNode selectionSet,
            ITypeDefinition currentType,
            List<(SelectionSetNode SelectionSet, ISelectionNode ConnectingNode, ITypeDefinition Type)> path,
            SelectionPath currentPath,
            FusionSchemaDefinition schema,
            ImmutableList<PlanStep> steps,
            SelectionSetIndexBuilder index,
            uint targetSelectionSetId,
            SelectionPath targetPath)
        {
            var selectionSetId = index.GetId(selectionSet);

            if (selectionSetId == targetSelectionSetId
                && currentPath.Equals(targetPath))
            {
                // Found the target. Trace back to find the deepest ancestor SS ID
                // that exists in any step's SelectionSets.
                for (var i = path.Count - 1; i >= 0; i--)
                {
                    var entry = path[i];

                    if (entry.ConnectingNode is not InlineFragmentNode)
                    {
                        continue;
                    }

                    var candidateSelectionSetId = index.GetId(entry.SelectionSet);

                    for (var s = 0; s < steps.Count; s++)
                    {
                        if (steps[s] is OperationPlanStep step
                            && step.SelectionSets.Contains(candidateSelectionSetId)
                            && step.Target.IsParentOfOrSame(targetPath)
                            && !string.IsNullOrEmpty(step.SchemaName)
                            && IsConnectorChainResolvable(path, i, currentType, step.SchemaName))
                        {
                            var connectors = new List<AncestorConnector>(path.Count - i);
                            for (var j = i; j < path.Count; j++)
                            {
                                connectors.Add(
                                    new AncestorConnector(
                                        index.GetId(path[j].SelectionSet),
                                        path[j].ConnectingNode));
                            }

                            return new AncestorStepMatch(
                                step,
                                s,
                                candidateSelectionSetId,
                                entry.Type,
                                targetSelectionSetId,
                                currentType,
                                connectors);
                        }
                    }
                }

                return null;
            }

            foreach (var selection in selectionSet.Selections)
            {
                switch (selection)
                {
                    case FieldNode { SelectionSet: not null } fieldNode:
                        if (currentType is FusionComplexTypeDefinition complexType
                            && complexType.Fields.TryGetField(
                                fieldNode.Name.Value,
                                allowInaccessibleFields: true,
                                out var field))
                        {
                            var fieldType = field.Type.NamedType();
                            path.Add((selectionSet, fieldNode, currentType));
                            var result = WalkSelectionSet(
                                fieldNode.SelectionSet,
                                fieldType,
                                path,
                                currentPath.AppendField(fieldNode.Alias?.Value ?? fieldNode.Name.Value),
                                schema,
                                steps,
                                index,
                                targetSelectionSetId,
                                targetPath);
                            if (result is not null)
                            {
                                return result;
                            }
                            path.RemoveAt(path.Count - 1);
                        }
                        break;

                    case InlineFragmentNode inlineFragment:
                        var fragmentType = inlineFragment.TypeCondition is not null
                            ? schema.Types.GetType(
                                inlineFragment.TypeCondition.Name.Value,
                                allowInaccessibleFields: true)
                            : currentType;

                        path.Add((selectionSet, inlineFragment, currentType));
                        var fragmentPath = inlineFragment.TypeCondition is null
                            ? currentPath
                            : currentPath.AppendFragment(inlineFragment.TypeCondition.Name.Value);
                        var fragmentResult = WalkSelectionSet(
                            inlineFragment.SelectionSet,
                            fragmentType,
                            path,
                            fragmentPath,
                            schema,
                            steps,
                            index,
                            targetSelectionSetId,
                            targetPath);
                        if (fragmentResult is not null)
                        {
                            return fragmentResult;
                        }
                        path.RemoveAt(path.Count - 1);
                        break;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Determines whether the source schema <paramref name="schemaName"/> resolves every
    /// connector of <paramref name="path"/> from <paramref name="startIndex"/> down to the
    /// requirement target, whose type is <paramref name="targetType"/>.
    /// </summary>
    /// <remarks>
    /// 1. When the planner wants to fold a requirement (like an entity key) into an already-planned fetch,
    ///    it has to wrap that requirement in all the intermediate fields and fragments that lead down to it.
    ///    This method checks that the chosen source schema actually declares every one of those intermediate steps.
    /// 2. It walks the recorded path entry by entry: for each field connector,
    ///    the field must exist on its declaring type in that specific schema (and not be @external);
    ///    for each inline-fragment connector, the type condition must exist in that schema.
    /// 3. If any link in the chain fails, the whole ancestor step is rejected,
    ///    so the planner falls back to sourcing the requirement from a step that genuinely owns the path
    ///    (instead of emitting a document the subgraph would reject).
    /// </remarks>
    private static bool IsConnectorChainResolvable(
        List<(SelectionSetNode SelectionSet, ISelectionNode ConnectingNode, ITypeDefinition Type)> path,
        int startIndex,
        ITypeDefinition targetType,
        string schemaName)
    {
        for (var i = startIndex; i < path.Count; i++)
        {
            switch (path[i].ConnectingNode)
            {
                case FieldNode fieldNode:
                    if (path[i].Type is not FusionComplexTypeDefinition complexType
                        || !complexType.Fields.TryGetField(
                            fieldNode.Name.Value,
                            allowInaccessibleFields: true,
                            out var field)
                        || !field.Sources.TryGetMember(schemaName, out var source)
                        || source.IsExternal)
                    {
                        return false;
                    }
                    break;

                case InlineFragmentNode { TypeCondition: not null }:
                    // a connector's own type is the declaring type of the next connector,
                    // and for the last connector it is the type of the requirement target.
                    var typeCondition = i + 1 < path.Count ? path[i + 1].Type : targetType;

                    if (!typeCondition.ExistsInSchema(schemaName))
                    {
                        return false;
                    }
                    break;
            }
        }

        return true;
    }

    private bool TryInlineIntoAncestorStep(
        AncestorStepMatch match,
        SelectionSetNode requirements,
        SelectionPath path,
        int dependentStepId,
        SelectionSetIndexBuilder index,
        ref ImmutableList<PlanStep> steps,
        out ImmutableStack<ConditionedSelectionSet> unresolvable,
        out ImmutableStack<ConditionedFieldSelection> fieldsWithRequirements,
        bool treatSourceExternalAsUnresolvable = false)
    {
        unresolvable = [];
        fieldsWithRequirements = [];

        var input = new SelectionSetPartitionerInput
        {
            SchemaName = match.Step.SchemaName!,
            SelectionSet = new SelectionSet(
                match.TargetSelectionSetId,
                requirements,
                match.TargetType,
                path),
            SelectionSetIndex = index,
            TreatSourceExternalAsUnresolvable = treatSourceExternalAsUnresolvable,
            // Only the step's entity entry root is constrained by the entering lookup's key;
            // nested positions stay permissive.
            EntryKeyCoverage =
                match.Step.Lookup is not null
                    && match.TargetSelectionSetId == match.Step.RootSelectionSetId
                    ? match.Step.Lookup.Requirements
                    : null
        };

        var (resolvable, partitionUnresolvable, partitionFieldsWithRequirements, _) =
            _partitioner.Partition(input);

        if (resolvable is not { Selections.Count: > 0 })
        {
            return false;
        }

        if (resolvable != requirements)
        {
            index.Register(match.TargetSelectionSetId, resolvable);
        }

        var wrappedSelections = WrapSelectionsInConnectors(match.Connectors, resolvable, index);

        var operation = InlineSelections(
            match.Step.Definition,
            index,
            match.Type,
            match.SelectionSetId,
            wrappedSelections);

        EnsureAllSelectionSetsRegistered(operation.SelectionSet, index);

        var updatedStep = match.Step with
        {
            Definition = operation,
            SelectionSets = SelectionSetIndexer.CreateIdSet(operation.SelectionSet, index),
            Dependents = match.Step.Dependents.Add(dependentStepId)
        };

        steps = steps.SetItem(match.StepIndex, updatedStep);
        unresolvable = partitionUnresolvable;
        fieldsWithRequirements = partitionFieldsWithRequirements;

        return true;
    }

    private static SelectionSetNode WrapSelectionsInConnectors(
        List<AncestorConnector> connectors,
        SelectionSetNode selections,
        SelectionSetIndexBuilder index)
    {
        var current = selections;

        for (var i = connectors.Count - 1; i >= 0; i--)
        {
            var connector = connectors[i];
            ISelectionNode wrappedSelection = connector.Node switch
            {
                FieldNode field => field.WithSelectionSet(current),
                InlineFragmentNode fragment => fragment.WithSelectionSet(current),
                _ => throw new InvalidOperationException(
                    $"Unsupported ancestor connector '{connector.Node.Kind}'.")
            };

            current = new SelectionSetNode(
            [
                wrappedSelection
            ]);
            index.Register(connector.SelectionSetId, current);
        }

        return current;
    }

    private static void EnsureAllSelectionSetsRegistered(
        SelectionSetNode selectionSet,
        SelectionSetIndexBuilder index)
    {
        var stack = new List<SelectionSetNode>
        {
            selectionSet
        };

        while (stack.Count > 0)
        {
            var current = stack[^1];
            stack.RemoveAt(stack.Count - 1);

            if (!index.IsRegistered(current))
            {
                index.Register(current);
            }

            foreach (var selection in current.Selections)
            {
                switch (selection)
                {
                    case FieldNode { SelectionSet: { } fieldSelectionSet }:
                        stack.Add(fieldSelectionSet);
                        break;

                    case InlineFragmentNode { SelectionSet: { } fragmentSelectionSet }:
                        stack.Add(fragmentSelectionSet);
                        break;
                }
            }
        }
    }

    private readonly record struct RequirementTarget(
        uint SelectionSetId,
        ITypeDefinition Type,
        SelectionPath Path);

    private readonly record struct AncestorStepMatch(
        OperationPlanStep Step,
        int StepIndex,
        uint SelectionSetId,
        ITypeDefinition Type,
        uint TargetSelectionSetId,
        ITypeDefinition TargetType,
        List<AncestorConnector> Connectors);

    private readonly record struct AncestorConnector(
        uint SelectionSetId,
        ISelectionNode Node);

    private readonly record struct PlanResult(
        OperationDefinitionNode InternalOperationDefinition,
        ImmutableList<PlanStep> Steps,
        int SearchSpace,
        int ExpandedNodes,
        int StepCount);

    private readonly struct OperationStepCostState(
        int maxDepth,
        int excessFanout,
        ImmutableDictionary<int, int> opsPerLevel,
        ImmutableDictionary<int, int> stepDepths)
    {
        public int MaxDepth { get; } = maxDepth;

        public int ExcessFanout { get; } = excessFanout;

        public ImmutableDictionary<int, int> OpsPerLevel { get; } = opsPerLevel;

        public ImmutableDictionary<int, int> StepDepths { get; } = stepDepths;
    }
}
