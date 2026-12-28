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
using NameNode = HotChocolate.Language.NameNode;
using ThrowHelper = HotChocolate.Fusion.Execution.ThrowHelper;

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
    private FrozenSet<string>? _schemasWithProvides;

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

    public static Version Version { get; } = new(2, 49, 0);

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

        return names is null ? [] : names.ToFrozenSet(StringComparer.Ordinal);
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

        return requirementIds is null ? [] : requirementIds.ToFrozenSet();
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

        // We make sure that the cancellation token is observed right at the beginning of the method,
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
            // set indexing so the synthesized fragments receive stable IDs like any query-authored
            // fragment (the lookup requirement inlining later resolves IDs against this operation).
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
            var hasDeferredFragments = false;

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
                    hasDeferredFragments =
                        splitResult.IncrementalPlanDescriptors.Any(static d => !d.Path.IsRoot);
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

            node = node with { HasDeferredFragments = hasDeferredFragments };

            var internalOperationDefinition = mainOperationDefinition;
            ImmutableList<PlanStep> planSteps = [];

            // The backlog is only empty for pure introspection queries, which the
            // gateway serves directly without planning against any source schema.
            if (!node.Backlog.IsEmpty)
            {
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

                if (planSteps.IsEmpty)
                {
                    var plan = Plan(
                        id,
                        node,
                        selectionSet,
                        budget,
                        cancellationToken);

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
                    hasDeferredFragments,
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
                    hasDeferredFragments,
                    cancellationToken);
            }

            var operationPlan = BuildExecutionPlan(
                operation,
                mainOperationDefinition,
                planSteps,
                hasDeferredFragments,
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
        PlanNode seed,
        SelectionSet? selectionSet,
        PlanningBudget budget,
        CancellationToken cancellationToken)
    {
        var possiblePlans = CreateSeededQueue(seed, selectionSet, avoidCyclicSteps: false);
        var plan = Search(operationId, possiblePlans, budget, out var stats, cancellationToken);

        if (plan.HasValue || !stats.HasCyclicPlans || seed.HasDeferredFragments)
        {
            return plan;
        }

        // Every complete plan was cyclic, so a second search rejects the choices that close a cycle.
        // It runs only when the first search finds no plan, so a plan found without it is kept.
        possiblePlans = CreateSeededQueue(seed, selectionSet, avoidCyclicSteps: true);
        plan = Search(operationId, possiblePlans, budget, out var retryStats, cancellationToken);

        return plan is { } result
            ? result with
            {
                SearchSpace = Math.Max(stats.SearchSpace, retryStats.SearchSpace),
                ExpandedNodes = stats.ExpandedNodes + retryStats.ExpandedNodes
            }
            : null;
    }

    // Creates a queue with the plans that a search starts from: one per schema that can resolve the
    // selection set, the branches of the next work item if there is no selection set, or only the
    // seed if it already has a schema or cannot be branched.
    private PlanQueue CreateSeededQueue(
        PlanNode seed,
        SelectionSet? selectionSet,
        bool avoidCyclicSteps)
    {
        var possiblePlans = new PlanQueue(_schema)
        {
            AvoidCyclicSteps = avoidCyclicSteps,
            HasConditions = !seed.HasDeferredFragments && HasConditions(seed.OperationDefinition.SelectionSet)
        };

        if (selectionSet is not null)
        {
            foreach (var (schemaName, resolutionCost) in _schema.GetPossibleSchemas(selectionSet))
            {
                possiblePlans.Enqueue(
                    seed with
                    {
                        SchemaName = schemaName,
                        ResolutionCost = resolutionCost
                    });
            }
        }
        else if (seed.SchemaName == Planning.PlanNode.UnresolvedSchemaName)
        {
            possiblePlans.EnqueueBranches(seed);
        }

        if (possiblePlans.Count < 1)
        {
            possiblePlans.Enqueue(seed);
        }

        return possiblePlans;
    }

    // Determines whether a selection has an @include or @skip directive.
    private static bool HasConditions(SelectionSetNode selectionSet)
    {
        foreach (var selection in selectionSet.Selections)
        {
            foreach (var directive in selection.Directives)
            {
                if (directive.Name.Value is "include" or "skip")
                {
                    return true;
                }
            }

            var childSelectionSet = selection switch
            {
                FieldNode field => field.SelectionSet,
                InlineFragmentNode fragment => fragment.SelectionSet,
                _ => null
            };

            if (childSelectionSet is not null && HasConditions(childSelectionSet))
            {
                return true;
            }
        }

        return false;
    }

    private PlanResult? Search(
        string operationId,
        PlanQueue possiblePlans,
        PlanningBudget budget,
        out SearchStats stats,
        CancellationToken cancellationToken)
    {
        var hasCyclicPlans = false;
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
            hasCyclicPlans = true;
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
                    hasCyclicPlans = true;
                    continue;
                }

                // We found a complete plan. Keep it if it is cheaper than the current best plan.
                // If cost is the same, use a deterministic tie-break so results stay stable.
                var completeCost = current.PathCost;

                if (completeCost < bestCompletePlanCost
                    || (completeCost.Equals(bestCompletePlanCost)
                        && bestCompletePlan is not null
                        && ComparePlansForTieBreak(
                            current,
                            bestCompletePlan,
                            ref bestSurvivingStepCount) < 0))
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

        stats = new SearchStats(searchSpace, expandedNodes, hasCyclicPlans);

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

        var candidates = new PlanQueue(_schema)
        {
            AvoidCyclicSteps = possiblePlans.AvoidCyclicSteps,
            HasConditions = possiblePlans.HasConditions
        };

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
    /// transforms first, then fewer operation steps, then step IDs and schema names.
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

        var survivingStepComparison = CountSurvivingOperationSteps(left.Steps)
            .CompareTo(rightSurvivingStepCount);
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
        seed = seed with
        {
            SchemaName = subscriptionField.SchemaName,
            EventStreamDirective = subscriptionField.Directive,
            ResolutionCost = 0
        };

        var plan = Plan(operationId, seed, selectionSet: null, budget, cancellationToken);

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
        => PlanSelections(
            workItem,
            current,
            lookup: null,
            backlog,
            possiblePlans,
            depthUpdates: null,
            stepConditions: workItem.Conditions);

    private void PlanLookupSelections(
        OperationWorkItem workItem,
        Lookup lookup,
        PlanNode current,
        Backlog backlog,
        PlanQueue possiblePlans)
    {
        var depthUpdates = CreateDependencyDepthUpdates(current);
        var stepId = current.Steps.NextId();
        var stepConditions = possiblePlans.HasConditions
            ? GetLookupStepConditions(workItem, lookup.SchemaName)
            : workItem.Conditions;
        current = InlineLookupRequirements(
            workItem.SelectionSet,
            current,
            lookup,
            workItem.EstimatedDepth,
            backlog,
            stepConditions,
            possiblePlans.GetReaderConditions(stepConditions),
            workItem.AllowSourceSchemaReentry,
            workItem.SourceSchemaNodePolicy,
            consumerStep: null,
            possiblePlans.AvoidCyclicSteps ? workItem.Dependents : [],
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
            depthUpdates,
            stepConditions);
    }

    // Gets the conditions of the work item and the conditions that all of its selections that the
    // schema can serve have in common.
    private static ExecutionNodeCondition[] GetLookupStepConditions(
        OperationWorkItem workItem,
        string schemaName)
    {
        List<ISelectionNode>? selections = null;
        var availableSelections = workItem.SelectionSet.Selections;

        for (var i = 0; i < availableSelections.Count; i++)
        {
            var selection = availableSelections[i];

            if (selection is FieldNode field
                && workItem.SelectionSet.Type is FusionComplexTypeDefinition type
                && type.Fields.TryGetField(field.Name.Value, allowInaccessibleFields: true, out var definition)
                && !definition.Sources.TryGetMember(schemaName, out _))
            {
                continue;
            }

            if (selection.Directives.Count == 0)
            {
                return workItem.Conditions;
            }

            selections ??= [];
            selections.Add(selection);
        }

        if (selections is null)
        {
            return workItem.Conditions;
        }

        var leafConditions = new List<HashSet<ExecutionNodeCondition>>();
        CollectLeafConditions(new SelectionSetNode(selections), [], leafConditions);

        if (leafConditions.Count == 0)
        {
            return workItem.Conditions;
        }

        var commonConditions = leafConditions[0];

        for (var i = 1; i < leafConditions.Count; i++)
        {
            commonConditions.IntersectWith(leafConditions[i]);
        }

        return CombineConditions(workItem.Conditions, SortConditions(commonConditions));
    }

    private void PlanSelections(
        OperationWorkItem workItem,
        PlanNode current,
        Lookup? lookup,
        Backlog backlog,
        PlanQueue possiblePlans,
        List<(int Provider, int Dependent)>? depthUpdates,
        ExecutionNodeCondition[] stepConditions)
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

        // A source schema is asked once for a root field that a root step already fetches.
        var rootStepIndex = FindRootStepForSelections(
            current, workItem, lookup, resolvable, stepConditions, out var mergeSelections);

        if (rootStepIndex >= 0)
        {
            stepId = current.Steps[rootStepIndex].Id;
            stepDepth = GetOperationStepDepth(current, stepId);
        }

        // Steps that depend on this work item's data also depend on the parts that
        // this step could not resolve, so the child lookups inherit its dependents.
        backlog = backlog.PushUnresolvable(
            KeepConditions(
                current,
                workItem,
                AddConditions(unresolvable, possiblePlans.GetReaderConditions(workItem.Conditions))),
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
            AddConditions(fieldsWithRequirements, possiblePlans.GetReaderConditions(workItem.Conditions)),
            new StepConsumer(stepId),
            workItem.Dependents,
            stepDepth,
            workItem.SourceSchemaNodePolicy is null
                ? null
                : SourceSchemaNodePlanningPolicy.Descendant,
            keyProviderStepId: current.Options.UseDependencyDepth ? stepId : null);

        if (rootStepIndex >= 0)
        {
            UseRootStep(current, rootStepIndex, mergeSelections, workItem, resolvable, index, backlog, possiblePlans);
            return;
        }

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
            Conditions = stepConditions,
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
            DeferAnchorPath = current.DeferAnchorPath,
            HasDeferredFragments = current.HasDeferredFragments
        };

        EnqueueWithDependencyDepths(possiblePlans, next, depthUpdates, step);
    }

    private bool IsQueryRootSelection(SelectionSet selectionSet)
        => selectionSet.Type.Name.Equals(_schema.QueryType.Name, StringComparison.Ordinal);

    // Gets the index of the root query step of the current source schema that fetches the same root
    // field as the selections of a root work item and serves them, or -1. Under the same conditions the selections are
    // merged into it; otherwise it must run whenever they run and already select all of them.
    private int FindRootStepForSelections(
        PlanNode current,
        OperationWorkItem workItem,
        Lookup? lookup,
        SelectionSetNode selections,
        ExecutionNodeCondition[] conditions,
        out bool mergeSelections)
    {
        mergeSelections = false;

        if (lookup is not null
            || !workItem.SelectionSet.Path.IsRoot
            || !IsQueryRootSelection(workItem.SelectionSet)
            || current.DeferAnchorPath is not null
            || current.HasDeferredFragments)
        {
            return -1;
        }

        for (var i = 0; i < current.Steps.Count; i++)
        {
            if (current.Steps[i] is not OperationPlanStep { Lookup: null } step
                || !step.Target.IsRoot
                || step.Definition.Operation != OperationType.Query
                || !string.Equals(step.SchemaName, current.SchemaName, StringComparison.Ordinal)
                || IsOrDependsOnAny(step, workItem.Dependents, current.Steps)
                || !HasSameRootField(step.Definition.SelectionSet, selections))
            {
                continue;
            }

            if (step.Conditions.SequenceEqual(conditions))
            {
                mergeSelections = true;
                return i;
            }

            if (RunsForConditions(step, conditions) && ContainsSelections(step.Definition.SelectionSet, selections))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool HasSameRootField(SelectionSetNode existing, SelectionSetNode added)
        => added.Selections.OfType<FieldNode>().Any(
            addedField => existing.Selections.OfType<FieldNode>().Any(
                existingField => SyntaxComparer.BySyntax.Equals(
                    existingField.WithSelectionSet(null),
                    addedField.WithSelectionSet(null))));

    // A fragment that selects no field at any depth is never sent, so it counts as contained.
    private static bool ContainsSelections(SelectionSetNode existing, SelectionSetNode added)
        => added.Selections.All(
            addedSelection => !SelectsField(addedSelection)
                || existing.Selections.Any(existingSelection => ContainsSelection(existingSelection, addedSelection)));

    private static bool ContainsSelection(ISelectionNode existing, ISelectionNode added)
        => (existing, added) switch
        {
            (FieldNode existingField, FieldNode addedField)
                => SyntaxComparer.BySyntax.Equals(
                        existingField.WithSelectionSet(null),
                        addedField.WithSelectionSet(null))
                    && (addedField.SelectionSet is null
                        || (existingField.SelectionSet is not null
                            && ContainsSelections(existingField.SelectionSet, addedField.SelectionSet))),
            (InlineFragmentNode existingFragment, InlineFragmentNode addedFragment)
                => existingFragment.TypeCondition?.Name.Value == addedFragment.TypeCondition?.Name.Value
                    && existingFragment.Directives.SequenceEqual(addedFragment.Directives, SyntaxComparer.BySyntax)
                    && ContainsSelections(existingFragment.SelectionSet, addedFragment.SelectionSet),
            _ => false
        };

    private static bool SelectsField(ISelectionNode selection)
        => selection is not InlineFragmentNode fragment || fragment.SelectionSet.Selections.Any(SelectsField);

    // Lets the root step at the given index serve the work item. With mergeSelections the
    // selections are inlined into that step; otherwise the step already selects them.
    private void UseRootStep(
        PlanNode current,
        int rootStepIndex,
        bool mergeSelections,
        OperationWorkItem workItem,
        SelectionSetNode resolvable,
        ISelectionSetIndex index,
        Backlog backlog,
        PlanQueue possiblePlans)
    {
        var step = (OperationPlanStep)current.Steps[rootStepIndex];

        if (mergeSelections)
        {
            var indexBuilder = index.ToBuilder();
            var operation = InlineSelections(
                step.Definition,
                indexBuilder,
                workItem.SelectionSet.Type,
                step.RootSelectionSetId,
                resolvable);
            EnsureAllSelectionSetsRegistered(operation.SelectionSet, indexBuilder);
            step = step with
            {
                Definition = operation,
                SelectionSets = SelectionSetIndexer.CreateIdSet(operation.SelectionSet, indexBuilder)
            };
            index = indexBuilder;
        }

        var next = current with
        {
            SelectionSetIndex = index,
            Backlog = backlog,
            RemainingCost = PlannerCostEstimator.EstimateRemainingCost(
                current.Options,
                current.MaxDepth,
                current.OpsPerLevel,
                backlog.Cost),
            Steps = current.Steps.SetItem(
                rootStepIndex,
                step with { Dependents = step.Dependents.Union(workItem.Dependents) })
        };

        EnqueueWithDependencyDepths(possiblePlans, next, depthUpdates: null, provider: null);
    }

    private PlanNode InlineLookupRequirements(
        SelectionSet workItemSelectionSet,
        PlanNode current,
        Lookup lookup,
        int lookupStepDepth,
        Backlog backlog,
        ExecutionNodeCondition[] conditions,
        ExecutionNodeCondition[]? readerConditions,
        bool allowSourceSchemaReentry,
        SourceSchemaNodePlanningPolicy? sourceSchemaNodePolicy,
        OperationPlanStep? consumerStep,
        ImmutableHashSet<int> excludedDependents,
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
                    _schema,
                    step,
                    workItemSelectionSet.Path,
                    lookup,
                    readerConditions,
                    allowSourceSchemaReentry,
                    consumerStep,
                    excludedDependents,
                    steps,
                    processed,
                    current.HasDeferredFragments))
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
                selectionSet,
                readerConditions))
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
                var keySelectionSetId = index.GetId(resolvable);
                var (keySelections, keySelectionsType) =
                    CreateLookupKeySelections(step, workItemSelectionSet, index, resolvable);
                var keySelectionSets =
                    CollectSelectionSetsToRedirect(
                        step,
                        conditions,
                        resolvable,
                        unresolvable,
                        [],
                        workItemSelectionSet.Id,
                        index,
                        current.HasDeferredFragments);

                var operation =
                    InlineSelections(
                        step.Definition,
                        index,
                        keySelectionsType,
                        keySelectionSetId,
                        keySelections);

                if (keySelectionSets is not null)
                {
                    unresolvable =
                        RedirectToMergedSelectionSets(
                            unresolvable,
                            GetMergedSelectionSetIds(keySelectionSets, index));

                    // Fields with requirements are planned against the id their selection set is registered with.
                    foreach (var entry in unresolvable)
                    {
                        index.Register(entry.SelectionSet.Id, entry.SelectionSet.Node);
                    }
                }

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
                    AddConditions(fieldsWithRequirements, readerConditions),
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
                        AddConditions(unresolvable, readerConditions),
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
                workItemSelectionSet.Path,
                readerConditions,
                current.HasDeferredFragments) is { } ancestorMatch
            && (consumerStep is null || !ancestorMatch.Step.DependsOn(consumerStep, steps))
            && !IsOrDependsOnAny(ancestorMatch.Step, excludedDependents, steps)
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
                providesScope: null,
                ref steps,
                out var unresolvable,
                out var ancestorFieldsWithRequirements,
                treatSourceExternalAsUnresolvable: sourceSchemaNodePolicy is not null))
            {
                selectionSet = null;
                depthUpdates?.Add((ancestorMatch.Step.Id, lookupStepId));

                backlog = backlog.PushRequirements(
                    AddConditions(ancestorFieldsWithRequirements, readerConditions),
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
                        AddConditions(unresolvable, readerConditions),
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
                conditions,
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

    // A lookup of an object type that resolves a selection set of an interface reads its key
    // in that interface selection set. Key fields that the schema of the step does not declare
    // on the interface are selected in a fragment on the object type.
    private (SelectionSetNode Selections, ITypeDefinition Type) CreateLookupKeySelections(
        OperationPlanStep step,
        SelectionSet workItemSelectionSet,
        SelectionSetIndexBuilder index,
        SelectionSetNode keySelections)
    {
        var path = workItemSelectionSet.Path;

        if (path.IsRoot
            || path[path.Length - 1].Kind is not SelectionPathSegmentKind.InlineFragment
            || workItemSelectionSet.Type is not FusionObjectTypeDefinition objectType
            || !TryGetStepSelectionSet(step, out var stepSelectionSet, out var stepType)
            || FindSelectionSetType(
                stepSelectionSet,
                stepType,
                index,
                index.GetId(keySelections)) is not FusionInterfaceTypeDefinition interfaceType
            || DeclaresAllFields(interfaceType, step.SchemaName!, keySelections))
        {
            return (keySelections, workItemSelectionSet.Type);
        }

        var objectSelections = new SelectionSetNode(keySelections.Selections);
        index.Register(objectSelections);

        var interfaceSelections = new SelectionSetNode(
        [
            new InlineFragmentNode(
                null,
                new NamedTypeNode(objectType.Name),
                [],
                objectSelections)
        ]);
        index.Register(index.GetId(keySelections), interfaceSelections);

        return (interfaceSelections, interfaceType);

        // The selection set of a step entered through a lookup starts below the lookup field.
        bool TryGetStepSelectionSet(
            OperationPlanStep step,
            [NotNullWhen(true)] out SelectionSetNode? selectionSet,
            [NotNullWhen(true)] out ITypeDefinition? type)
        {
            selectionSet = step.Definition.SelectionSet;

            if (step.Lookup is null)
            {
                type = _schema.GetOperationType(step.Definition.Operation);
                return true;
            }

            type = null;

            foreach (var pathFieldName in step.Lookup.Path)
            {
                if (!TryFindFieldWithSelectionSet(selectionSet, pathFieldName, out var pathField))
                {
                    return false;
                }

                selectionSet = pathField.SelectionSet!;
            }

            if (!TryFindFieldWithSelectionSet(selectionSet, step.Lookup.FieldName, out var lookupField))
            {
                return false;
            }

            selectionSet = lookupField.SelectionSet!;
            type = step.Lookup.FieldType;
            return true;
        }

        static bool DeclaresAllFields(
            FusionInterfaceTypeDefinition interfaceType,
            string schemaName,
            SelectionSetNode selections)
        {
            foreach (var selection in selections.Selections)
            {
                if (selection is not FieldNode fieldNode)
                {
                    return false;
                }

                if (fieldNode.Name.Value.Equals(IntrospectionFieldNames.TypeName, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!interfaceType.Fields.TryGetField(
                        fieldNode.Name.Value,
                        allowInaccessibleFields: true,
                        out var field)
                    || !field.Sources.TryGetMember(schemaName, out _))
                {
                    return false;
                }
            }

            return true;
        }
    }

    private static bool HasSelectionOutsideInterface(
        FusionInterfaceTypeDefinition interfaceType,
        SelectionSetNode selections)
    {
        foreach (var selection in selections.Selections)
        {
            if (selection is not FieldNode field
                || !interfaceType.Fields.ContainsName(field.Name.Value, allowInaccessibleFields: true))
            {
                return true;
            }
        }

        return false;
    }

    // Returns the type of the selection set with the given id below the selection set of the
    // given type, or null if the selection set is not found.
    private ITypeDefinition? FindSelectionSetType(
        SelectionSetNode selectionSet,
        ITypeDefinition type,
        SelectionSetIndexBuilder index,
        uint selectionSetId)
    {
        if (index.IsRegistered(selectionSet) && index.GetId(selectionSet) == selectionSetId)
        {
            return type;
        }

        foreach (var selection in selectionSet.Selections)
        {
            ITypeDefinition? result = null;

            switch (selection)
            {
                case FieldNode { SelectionSet: { } fieldSelectionSet } fieldNode
                    when type is FusionComplexTypeDefinition complexType
                        && complexType.Fields.TryGetField(
                            fieldNode.Name.Value,
                            allowInaccessibleFields: true,
                            out var field):
                    result = FindSelectionSetType(
                        fieldSelectionSet,
                        field.Type.NamedType(),
                        index,
                        selectionSetId);
                    break;

                case InlineFragmentNode fragment:
                    result = FindSelectionSetType(
                        fragment.SelectionSet,
                        fragment.TypeCondition is null
                            ? type
                            : _schema.Types.GetType(
                                fragment.TypeCondition.Name.Value,
                                allowInaccessibleFields: true),
                        index,
                        selectionSetId);
                    break;
            }

            if (result is not null)
            {
                return result;
            }
        }

        return null;
    }

    internal static bool IsEligibleLookupKeyProvider(
        FusionSchemaDefinition schema,
        OperationPlanStep step,
        SelectionPath path,
        Lookup lookup,
        ExecutionNodeCondition[]? conditions,
        bool allowSourceSchemaReentry,
        OperationPlanStep? consumerStep,
        ImmutableHashSet<int> excludedDependents,
        ImmutableList<PlanStep> steps,
        HashSet<string> processedSchemas,
        bool hasDeferredFragments)
        => step.Target.IsParentOfOrSame(path)
            && RunsForConditions(step, conditions)
            && (consumerStep is null || !step.DependsOn(consumerStep, steps))
            && !IsOrDependsOnAny(step, excludedDependents, steps)
            && RequirementTypeConditions.CanProvideValues(schema, step, path, path.Length, hasDeferredFragments)
            && processedSchemas.Add(step.SchemaName!)
            && (allowSourceSchemaReentry
                || !lookup.SchemaName.Equals(step.SchemaName)
                || CanProvideRequirementLookupKey(step, consumerStep, steps)
                || CanProvideConditionalLookupKey(step, path, lookup, conditions, consumerStep));

    /// <summary>
    /// Determines whether <paramref name="step"/> provides the key of a lookup into its own source
    /// schema because it selects the key already, or because it fetches the parent of an entity that
    /// a requirement is loaded for. Always <c>false</c> for an operation without conditions.
    /// </summary>
    private static bool CanProvideConditionalLookupKey(
        OperationPlanStep step,
        SelectionPath path,
        Lookup lookup,
        ExecutionNodeCondition[]? conditions,
        OperationPlanStep? consumerStep)
        => conditions is not null
            && ((consumerStep is not null && !step.Target.Equals(path))
                || ContainsSelectionsAtPath(
                    step.Definition.SelectionSet,
                    path.RelativeTo(step.Target),
                    lookup.Requirements,
                    conditions));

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

        // A node field branch is entered with the client's `id` argument, so no parent selection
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
        => ContainsSelectionsAtPath(current, path, required, conditions: null);

    /// <summary>
    /// Determines whether <paramref name="current"/> selects <paramref name="required"/> at
    /// <paramref name="path"/> whenever <paramref name="conditions"/> hold, or without any condition
    /// when they are <c>null</c>.
    /// </summary>
    internal static bool ContainsSelectionsAtPath(
        SelectionSetNode current,
        SelectionPath path,
        SelectionSetNode required,
        ExecutionNodeCondition[]? conditions)
        => ContainsSelectionsAtPath(current, path, pathIndex: 0, required, conditions ?? []);

    private static bool ContainsSelectionsAtPath(
        SelectionSetNode current,
        SelectionPath path,
        int pathIndex,
        SelectionSetNode required,
        ExecutionNodeCondition[] conditions)
    {
        if (pathIndex == path.Length)
        {
            return ContainsAllSelections(required, current)
                || (conditions.Length > 0 && ContainsAllSelections(required, current, conditions));
        }

        var segment = path[pathIndex];

        foreach (var selection in current.Selections)
        {
            if (!IsSelectedForConditions(selection, conditions))
            {
                continue;
            }

            if (selection is InlineFragmentNode { TypeCondition: null } wrapper
                && ContainsSelectionsAtPath(wrapper.SelectionSet, path, pathIndex, required, conditions))
            {
                return true;
            }

            switch (segment.Kind)
            {
                case SelectionPathSegmentKind.Field
                    when selection is FieldNode { SelectionSet: { } child } field
                        && (field.Alias?.Value ?? field.Name.Value).Equals(segment.Name, StringComparison.Ordinal):
                    if (ContainsSelectionsAtPath(child, path, pathIndex + 1, required, conditions))
                    {
                        return true;
                    }
                    break;

                case SelectionPathSegmentKind.InlineFragment
                    when selection is InlineFragmentNode { TypeCondition.Name.Value: var typeName } fragment
                        && typeName.Equals(segment.Name, StringComparison.Ordinal):
                    if (ContainsSelectionsAtPath(
                        fragment.SelectionSet,
                        path,
                        pathIndex + 1,
                        required,
                        conditions))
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

    // Matches each required selection against the selections that the conditions leave in place,
    // also inside of fragments without a type condition.
    private static bool ContainsAllSelections(
        SelectionSetNode required,
        SelectionSetNode existing,
        ExecutionNodeCondition[] conditions)
    {
        foreach (var requiredSelection in required.Selections)
        {
            if (!ContainsSelection(requiredSelection, existing, conditions))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ContainsSelection(
        ISelectionNode required,
        SelectionSetNode existing,
        ExecutionNodeCondition[] conditions)
    {
        foreach (var selection in existing.Selections)
        {
            if (!IsSelectedForConditions(selection, conditions))
            {
                continue;
            }

            var isCovered = (required, selection) switch
            {
                (_, InlineFragmentNode { TypeCondition: null } wrapper)
                    => ContainsSelection(required, wrapper.SelectionSet, conditions),
                (FieldNode { Directives.Count: 0 } requiredField, FieldNode field)
                    => SyntaxComparer.BySyntax.Equals(requiredField.Name, field.Name)
                        && SyntaxComparer.BySyntax.Equals(requiredField.Alias, field.Alias)
                        && requiredField.Arguments.SequenceEqual(field.Arguments, SyntaxComparer.BySyntax)
                        && (requiredField.SelectionSet is null
                            || (field.SelectionSet is not null
                                && ContainsAllSelections(requiredField.SelectionSet, field.SelectionSet, conditions))),
                (InlineFragmentNode { Directives.Count: 0 } requiredFragment, InlineFragmentNode fragment)
                    => SyntaxComparer.BySyntax.Equals(requiredFragment.TypeCondition, fragment.TypeCondition)
                        && ContainsAllSelections(requiredFragment.SelectionSet, fragment.SelectionSet, conditions),
                _ => false
            };

            if (isCovered)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Determines whether <paramref name="selection"/> has no directive other than <c>@include</c> and
    /// <c>@skip</c>, and is included whenever <paramref name="conditions"/> hold.
    /// </summary>
    private static bool IsSelectedForConditions(ISelectionNode selection, ExecutionNodeCondition[] conditions)
    {
        if (selection.Directives.Count == 0)
        {
            return true;
        }

        return conditions.Length > 0
            && ExtractConditions(selection.Directives) is { } selectionConditions
            && selectionConditions.Count == selection.Directives.Count
            && selectionConditions.TrueForAll(condition => Array.IndexOf(conditions, condition) >= 0);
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

        // The field gets an operation of its own if the step would lose entities by its type conditions,
        // or the field by those of the step.
        if (!CanShareOperation(_schema, current, currentStep, workItem))
        {
            return;
        }

        var steps = current.Steps;
        var index = current.SelectionSetIndex.ToBuilder();

        // The step cannot select the field a second time, because each selection reads its
        // requirements from variables of its own.
        if (!current.HasDeferredFragments
            && FindSelectionSet(currentStep.Definition.SelectionSet, index, workItem.Selection.SelectionSetId)
                is { } existingSelectionSet
            && HasArgumentConflict(workItem.Selection.Node, existingSelectionSet.Selections, inlineFragments: true))
        {
            return;
        }

        // next we try to inline the requirements into non-dependant siblings or parents.
        var requirementId = current.GetNextRequirementId(current.LastRequirementId);
        var requirementKey = $"__fusion_{requirementId}";
        var depthUpdates = CreateDependencyDepthUpdates(current);

        var success =
            TryInlineFieldRequirements(
                    workItem,
                    new ProvidesReader(workItem, currentStep, IsInlined: true),
                    stepConsumer.StepId,
                    ref current,
                    currentStep,
                    // the field becomes part of the step, so the step reads the requirements.
                    possiblePlans.GetReaderConditions(currentStep.Conditions),
                    excludedStepIds: null,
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
                possiblePlans.GetReaderConditions(workItem.Conditions),
                current,
                index,
                ref backlog,
                workItem.SourceSchemaNodePolicy);

        var operation =
            InlineSelections(
                currentStep.Definition,
                index,
                workItem.Selection.Field.DeclaringType,
                workItem.Selection.SelectionSetId,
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
                requirementAliases.GetInternalAlias(fieldSelectionMap));

            requirements = requirements.Add(argumentRequirementKey, operationRequirement);
        }

        var updatedStep = currentStep with
        {
            Definition = operation,
            Requirements = requirements
        };

        // The selection sets of a field with a type condition in its requirement are available
        // to the fields that are planned after it.
        if (_schema.HasTypeConditionsInRequirements
            && !current.HasDeferredFragments
            && RequirementTypeConditions.HasConditions(
                _schema,
                current.SchemaName,
                workItem.Selection.Field.DeclaringType,
                sourceField.Requirements))
        {
            updatedStep = updatedStep with
            {
                SelectionSets = SelectionSetIndexer.CreateIdSet(operation.SelectionSet, index)
            };
        }

        steps = steps.SetById(updatedStep);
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
            DeferAnchorPath = current.DeferAnchorPath,
            HasDeferredFragments = current.HasDeferredFragments
        };

        EnqueueWithDependencyDepths(possiblePlans, next, depthUpdates, provider: null);
    }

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

        var isInSchemaOfConsumer =
            string.Equals(currentStep.SchemaName, current.SchemaName, StringComparison.Ordinal);
        var isSplitFromConsumer =
            isInSchemaOfConsumer && !CanShareOperation(_schema, current, currentStep, workItem);
        ExecutionNodeCondition[] stepConditions = [];

        // The conditions of the work item are relative to the consumer step. A field that type conditions
        // keep apart from the other fields of that step is only fetched when the step is.
        if (currentStep.Conditions.Length > 0
            && isInSchemaOfConsumer
            && (isSplitFromConsumer || HasTypeConditions(current, currentStep, workItem, backlog)))
        {
            stepConditions = currentStep.Conditions;
        }

        var mergeWithExistingStep =
            TryFindMergeableRequirementLookupStep(
                current,
                workItem,
                stepConditions,
                lookup,
                stepConsumer.StepId,
                possiblePlans,
                out var existingStep,
                out var existingStepIndex,
                out var isSplitFromLookup);
        var isSplitByTypeConditions = !mergeWithExistingStep && (isSplitFromConsumer || isSplitFromLookup);
        var conditions = mergeWithExistingStep
            ? existingStep.Conditions
            : CombineConditions(stepConditions, workItem.Conditions);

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
                conditions,
                possiblePlans.GetReaderConditions(conditions),
                // A field that reads from a context is resolved through a lookup of the schema
                // that serves the step of its parent, so that step provides the lookup key.
                allowSourceSchemaReentry: workItem.Selection.Field.Sources[current.SchemaName]
                    .Requirements is { ContextRequirements.Count: > 0 },
                workItem.SourceSchemaNodePolicy,
                currentStep,
                possiblePlans.AvoidCyclicSteps ? workItem.Dependents : [],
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
            // The consumer step does not wait for a field that is split by type conditions, so the steps
            // that depend on the consumer step can provide the requirements of that field.
            leftoverRequirements =
                TryInlineFieldRequirements(
                    workItem,
                    new ProvidesReader(workItem, currentStep, IsInlined: false),
                    stepId,
                    ref current,
                    isSplitByTypeConditions ? null : mergeWithExistingStep ? existingStep : currentStep,
                    possiblePlans.GetReaderConditions(conditions),
                    isSplitByTypeConditions ? GetExcludedProviders(workItem, conditions, steps) : null,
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
                new ProvidesReader(workItem, currentStep, IsInlined: false),
                lookup,
                stepId,
                stepDepth,
                possiblePlans.GetReaderConditions(conditions),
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
                conditions,
                workItem.SourceSchemaNodePolicy);
        }

        var requirements = mergeWithExistingStep ? existingStep.Requirements : [];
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
                requirementAliases.GetInternalAlias(fieldSelectionMap));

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
                possiblePlans.GetReaderConditions(workItem.Conditions),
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

            if (existingSelectionSet is not null
                && HasArgumentConflict(selectionNode, existingSelectionSet.Selections))
            {
                selectionNode = CreateFieldWithAlias(
                    selectionNode,
                    requirementAliases.MintAlias(selectionNode));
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
                DeferAnchorPath = current.DeferAnchorPath,
                HasDeferredFragments = current.HasDeferredFragments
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
            Dependents = current.HasDeferredFragments && !isSplitByTypeConditions
                ? currentStep.Dependents.Remove(stepId)
                : workItem.Dependents,
            Conditions = conditions,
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
            DeferAnchorPath = current.DeferAnchorPath,
            HasDeferredFragments = current.HasDeferredFragments
        };

        EnqueueWithDependencyDepths(possiblePlans, next, depthUpdates, step);
    }

    private bool TryFindMergeableRequirementLookupStep(
        PlanNode current,
        FieldRequirementWorkItem workItem,
        ExecutionNodeCondition[] stepConditions,
        Lookup lookup,
        int consumerStepId,
        PlanQueue possiblePlans,
        out OperationPlanStep step,
        out int stepIndex,
        out bool isSplitByTypeConditions)
    {
        isSplitByTypeConditions = false;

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
                && ConditionsEqual(candidate.Conditions, stepConditions, workItem.Conditions)
                && !IsOrDependsOnAny(candidate, workItem.Dependents, current.Steps)
                && (!possiblePlans.AvoidCyclicSteps || candidate.Dependents.IsSubsetOf(workItem.Dependents))
                && (!possiblePlans.HasConditions
                    || !DelaysConditionalDependents(candidate, workItem, current.Steps)))
            {
                if (!CanShareOperation(_schema, current, candidate, workItem))
                {
                    isSplitByTypeConditions = true;
                    continue;
                }

                step = candidate;
                stepIndex = i;
                return true;
            }
        }

        step = null!;
        stepIndex = -1;
        return false;
    }

    /// <summary>
    /// Determines whether the field of <paramref name="workItem"/> can be fetched by <paramref name="step"/>:
    /// the requirements have the same type conditions, and a field with a type condition is not selected twice.
    /// All fields can share an operation if <see cref="PlanNode.HasDeferredFragments"/> is set.
    /// </summary>
    internal static bool CanShareOperation(
        FusionSchemaDefinition schema,
        PlanNode current,
        OperationPlanStep step,
        FieldRequirementWorkItem workItem)
        => current.HasDeferredFragments
            || (RequirementTypeConditions.CanAddField(
                    schema,
                    step,
                    workItem.Selection.Path,
                    workItem.Selection.Field.DeclaringType,
                    workItem.Selection.Field.Sources[current.SchemaName].Requirements)
                && !FetchesFieldWithTypeConditions(schema, current, step, workItem));

    /// <summary>
    /// Determines whether the field of <paramref name="workItem"/> has a requirement with a type condition
    /// and <paramref name="step"/> already selects its response name for the same entity.
    /// </summary>
    private static bool FetchesFieldWithTypeConditions(
        FusionSchemaDefinition schema,
        PlanNode current,
        OperationPlanStep step,
        FieldRequirementWorkItem workItem)
    {
        var selection = workItem.Selection;

        if (!schema.HasTypeConditionsInRequirements
            || selection.Field.Sources[current.SchemaName].Requirements is not { } requirements
            || !RequirementTypeConditions.HasConditions(
                schema,
                current.SchemaName,
                selection.Field.DeclaringType,
                requirements)
            || FindSelectionSet(
                step.Definition.SelectionSet,
                current.SelectionSetIndex,
                selection.SelectionSetId) is not { } selectionSet)
        {
            return false;
        }

        var responseName = selection.Node.Alias?.Value ?? selection.Node.Name.Value;

        foreach (var node in selectionSet.Selections)
        {
            if (node is FieldNode field
                && responseName.Equals(field.Alias?.Value ?? field.Name.Value, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Determines whether the field of <paramref name="workItem"/>, a field of the same entity in the
    /// <paramref name="backlog"/>, or a planned lookup of that entity has a requirement with a type
    /// condition. Always <c>false</c> if <see cref="PlanNode.HasDeferredFragments"/> is set.
    /// </summary>
    private bool HasTypeConditions(
        PlanNode current,
        OperationPlanStep step,
        FieldRequirementWorkItem workItem,
        Backlog backlog)
    {
        if (current.HasDeferredFragments || !_schema.HasTypeConditionsInRequirements)
        {
            return false;
        }

        return (workItem.Selection.Field.Sources.TryGetMember(step.SchemaName!, out var source)
                && source.Requirements is { } requirements
                && RequirementTypeConditions.HasConditions(
                    _schema,
                    step.SchemaName!,
                    workItem.Selection.Field.DeclaringType,
                    requirements))
            || HasTypeConditions(current, backlog, workItem.Selection.Path);
    }

    /// <summary>
    /// Determines whether a planned lookup of the entity at <paramref name="path"/>, or a field of that
    /// entity in the <paramref name="backlog"/>, has a requirement with a type condition.
    /// </summary>
    private bool HasTypeConditions(PlanNode current, Backlog backlog, SelectionPath path)
    {
        foreach (var item in backlog)
        {
            switch (item)
            {
                case OperationWorkItem { SelectionSet: { } selectionSet }
                    when selectionSet.Path.Equals(path)
                        && SelectsFieldWithTypeConditions(selectionSet.Type, selectionSet.Node):
                case FieldRequirementWorkItem { Selection: { } selection }
                    when selection.Path.Equals(path)
                        && HasTypeConditions(selection.Field):
                    return true;
            }
        }

        foreach (var planned in current.Steps)
        {
            if (planned is OperationPlanStep { Lookup: not null } step
                && step.Target.Equals(path)
                && !RequirementTypeConditions.CanProvideValues(
                    _schema,
                    step,
                    path,
                    path.Length,
                    current.HasDeferredFragments))
            {
                return true;
            }
        }

        return false;
    }

    private bool HasTypeConditions(FusionOutputFieldDefinition field)
    {
        foreach (var source in field.Sources.Members)
        {
            if (source.Requirements is { } requirements
                && RequirementTypeConditions.HasConditions(
                    _schema,
                    source.SchemaName,
                    field.DeclaringType,
                    requirements))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Adds the conditions of <paramref name="workItem"/> to the parts of its selection set in
    /// <paramref name="unresolvable"/> when a field of that entity has a requirement with a type condition.
    /// </summary>
    private ImmutableStack<ConditionedSelectionSet> KeepConditions(
        PlanNode current,
        OperationWorkItem workItem,
        ImmutableStack<ConditionedSelectionSet> unresolvable)
    {
        if (!_schema.HasTypeConditionsInRequirements
            || workItem.Conditions.Length == 0
            || current.HasDeferredFragments
            || unresolvable.IsEmpty
            || !(SelectsFieldWithTypeConditions(workItem.SelectionSet.Type, workItem.SelectionSet.Node)
                || HasTypeConditions(current, current.Backlog, workItem.SelectionSet.Path)))
        {
            return unresolvable;
        }

        return [.. unresolvable.Reverse().Select(AddConditions)];

        ConditionedSelectionSet AddConditions(ConditionedSelectionSet entry)
            => entry.SelectionSet.Id == workItem.SelectionSet.Id
                && entry.SelectionSet.Path.Equals(workItem.SelectionSet.Path)
                    ? entry with { Conditions = CombineConditions(workItem.Conditions, entry.Conditions) }
                    : entry;
    }

    private bool SelectsFieldWithTypeConditions(ITypeDefinition type, SelectionSetNode selectionSet)
    {
        for (var i = 0; i < selectionSet.Selections.Count; i++)
        {
            var selection = selectionSet.Selections[i];

            if (selection is InlineFragmentNode fragment)
            {
                var fragmentType = fragment.TypeCondition is { } typeCondition
                    ? _schema.Types[typeCondition.Name.Value]
                    : type;

                if (SelectsFieldWithTypeConditions(fragmentType, fragment.SelectionSet))
                {
                    return true;
                }
            }
            else if (selection is FieldNode fieldNode
                && type is FusionComplexTypeDefinition complexType
                && complexType.Fields.TryGetField(
                    fieldNode.Name.Value,
                    allowInaccessibleFields: true,
                    out var field))
            {
                if (HasTypeConditions(field))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Gets the steps that cannot provide the requirements of the field of <paramref name="workItem"/>:
    /// those that need the field, and those with a condition that is not one of <paramref name="conditions"/>.
    /// </summary>
    private static ImmutableHashSet<int> GetExcludedProviders(
        FieldRequirementWorkItem workItem,
        ExecutionNodeCondition[] conditions,
        ImmutableList<PlanStep> steps)
    {
        var excluded = workItem.Dependents;

        foreach (var step in steps)
        {
            if (step is OperationPlanStep operationStep
                && operationStep.Conditions.Any(condition => !conditions.Contains(condition)))
            {
                excluded = excluded.Add(step.Id);
            }
        }

        return excluded;
    }

    /// <summary>
    /// Determines whether <paramref name="step"/> is one of <paramref name="stepIds"/> or
    /// depends on one of them.
    /// </summary>
    private static bool IsOrDependsOnAny(
        OperationPlanStep step,
        ImmutableHashSet<int>? stepIds,
        ImmutableList<PlanStep> steps)
    {
        if (stepIds is null)
        {
            return false;
        }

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

    // Gets the conditions under which the field needs the provided fields, or null if its requirement
    // must not read them.
    private ExecutionNodeCondition[]? GetProvidesConditions(ProvidesReader reader, SelectionSetIndexBuilder index)
    {
        var (workItem, step, isInlined) = reader;

        if (isInlined && !HasSingleValuePerEntity(step, workItem.Selection.SelectionSetId, index))
        {
            return null;
        }

        if (!isInlined || HasConditions(step, workItem.Conditions))
        {
            return [.. step.Conditions.Union(workItem.Conditions)];
        }

        // The other fields of the step must not depend on a value that is only read under the
        // conditions of this field. So the field gets a lookup of its own, and only when there is
        // none, the value is read whenever the step runs.
        return _schema.GetPossibleLookups(workItem.Selection.Field.DeclaringType, step.SchemaName).IsEmpty
            ? step.Conditions
            : null;
    }

    // Determines whether the step is a lookup whose entity holds the selection set at most once, so
    // that one variable per entity can carry a value for it.
    private bool HasSingleValuePerEntity(
        OperationPlanStep step,
        uint selectionSetId,
        SelectionSetIndexBuilder index)
        => step.Lookup is not null
            && FindSelectionSet(step.Definition.SelectionSet, index, step.RootSelectionSetId) is { } entity
            && !IsBelowList(entity, step.Type, selectionSetId, index);

    private bool IsBelowList(
        SelectionSetNode selectionSet,
        ITypeDefinition type,
        uint targetSelectionSetId,
        SelectionSetIndexBuilder index)
    {
        foreach (var selection in selectionSet.Selections)
        {
            if (selection is InlineFragmentNode fragment)
            {
                var fragmentType = fragment.TypeCondition is null
                    ? type
                    : _schema.Types.GetType(fragment.TypeCondition.Name.Value, allowInaccessibleFields: true);

                if (IsBelowList(fragment.SelectionSet, fragmentType, targetSelectionSetId, index))
                {
                    return true;
                }
            }
            else if (selection is FieldNode { SelectionSet: { } children } fieldNode
                && type is FusionComplexTypeDefinition complexType
                && complexType.Fields.TryGetField(
                    fieldNode.Name.Value,
                    allowInaccessibleFields: true,
                    out var field)
                && (field.Type.IsListType()
                    ? FindSelectionSet(children, index, targetSelectionSetId) is not null
                    : IsBelowList(children, field.Type.AsTypeDefinition(), targetSelectionSetId, index)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasConditions(OperationPlanStep step, ExecutionNodeCondition[] conditions)
    {
        foreach (var condition in conditions)
        {
            if (Array.IndexOf(step.Conditions, condition) < 0)
            {
                return false;
            }
        }

        return true;
    }

    // Compares the conditions with the result of CombineConditions without creating it.
    private static bool ConditionsEqual(
        ExecutionNodeCondition[] combined,
        ExecutionNodeCondition[] stepConditions,
        ExecutionNodeCondition[] conditions)
    {
        if (!combined.AsSpan().StartsWith(stepConditions))
        {
            return false;
        }

        var index = stepConditions.Length;

        foreach (var condition in conditions)
        {
            if (stepConditions.AsSpan().Contains(condition))
            {
                continue;
            }

            if (index == combined.Length || !combined[index].Equals(condition))
            {
                return false;
            }

            index++;
        }

        return index == combined.Length;
    }

    /// <summary>
    /// Determines whether other dependents of the key-only step <paramref name="candidate"/> wait for
    /// the requirements of <paramref name="workItem"/> when its field is merged into the step. Always
    /// <c>false</c> when neither the work item nor a step has conditions.
    /// </summary>
    private static bool DelaysConditionalDependents(
        OperationPlanStep candidate,
        FieldRequirementWorkItem workItem,
        ImmutableList<PlanStep> steps)
        => IsKeyOnlyLookup(candidate)
            && (workItem.Conditions.Length > 0 || HasConditionalStep(steps))
            && !candidate.Dependents.IsSubsetOf(workItem.Dependents);

    internal static bool HasConditionalStep(ImmutableList<PlanStep> steps)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            if (steps[i] is OperationPlanStep { Conditions.Length: > 0 })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Determines whether <paramref name="step"/> runs whenever a reader with
    /// <paramref name="conditions"/> runs, so that the reader can depend on it.
    /// </summary>
    internal static bool RunsForConditions(
        OperationPlanStep step,
        ExecutionNodeCondition[]? conditions)
        => step.Conditions.Length == 0 || conditions is null || IsSubset(step.Conditions, conditions);

    internal static bool IsSubset(ExecutionNodeCondition[] subset, ExecutionNodeCondition[] superset)
    {
        foreach (var condition in subset)
        {
            if (Array.IndexOf(superset, condition) < 0)
            {
                return false;
            }
        }

        return true;
    }

    // Adds the conditions of a reader to the conditions of the selection sets planned for it.
    private static ImmutableStack<ConditionedSelectionSet> AddConditions(
        ImmutableStack<ConditionedSelectionSet> selectionSets,
        ExecutionNodeCondition[]? conditions)
    {
        if (conditions is null or [] || selectionSets.IsEmpty)
        {
            return selectionSets;
        }

        var result = ImmutableStack<ConditionedSelectionSet>.Empty;

        foreach (var entry in selectionSets.Reverse())
        {
            result = result.Push(entry with { Conditions = CombineConditions(conditions, entry.Conditions) });
        }

        return result;
    }

    // Adds the conditions of a reader to the conditions of the fields planned for it.
    private static ImmutableStack<ConditionedFieldSelection> AddConditions(
        ImmutableStack<ConditionedFieldSelection> fields,
        ExecutionNodeCondition[]? conditions)
    {
        if (conditions is null or [] || fields.IsEmpty)
        {
            return fields;
        }

        var result = ImmutableStack<ConditionedFieldSelection>.Empty;

        foreach (var entry in fields.Reverse())
        {
            result = result.Push(entry with { Conditions = CombineConditions(conditions, entry.Conditions) });
        }

        return result;
    }

    private static ExecutionNodeCondition[] CombineConditions(
        ExecutionNodeCondition[]? conditions,
        ExecutionNodeCondition[] additionalConditions)
    {
        if (conditions is null || IsSubset(conditions, additionalConditions))
        {
            return additionalConditions;
        }

        return IsSubset(additionalConditions, conditions)
            ? conditions
            : [.. conditions.Union(additionalConditions)];
    }

    private void PlanNodeLookup(
        NodeLookupWorkItem workItem,
        Lookup lookup,
        PlanNode current,
        PlanQueue possiblePlans,
        Backlog backlog)
    {
        if (current.Steps.ById(workItem.NodeStepId) is not NodeFieldPlanStep nodePlanStep)
        {
            throw ThrowHelper.NodeFieldPlanStepExpected(workItem.NodeStepId);
        }

        var stepId = current.Steps.NextId();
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
            Requirements = [],
            Target = SelectionPath.Root,
            Source = SelectionPath.Root,
            Lookup = lookup
        };

        var steps = current.Steps;

        // Add a new branch to the existing node plan step
        steps = steps.SetById(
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
            DeferAnchorPath = current.DeferAnchorPath,
            HasDeferredFragments = current.HasDeferredFragments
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
            Requirements = [],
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
                NodeStepId: nodeStep.Id,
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
            DeferAnchorPath = current.DeferAnchorPath,
            HasDeferredFragments = current.HasDeferredFragments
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
        ExecutionNodeCondition[]? conditions,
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
            AddConditions(unresolvable, conditions),
            current.SchemaName,
            stepDepth,
            sourceSchemaNodePolicy: descendantPolicy,
            keyProviderStepId: current.Options.UseDependencyDepth ? stepId : null);
        backlog = backlog.PushRequirements(
            AddConditions(fieldsWithRequirements, conditions),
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
        ProvidesReader providesReader,
        int dependentStepId,
        ref PlanNode current,
        OperationPlanStep? excludedStep,
        ExecutionNodeCondition[]? conditions,
        ImmutableHashSet<int>? excludedStepIds,
        SelectionSetIndexBuilder index,
        ref Backlog backlog,
        ref ImmutableList<PlanStep> steps,
        List<(int Provider, int Dependent)>? depthUpdates,
        out RequirementAliasContext requirementAliases)
    {
        var compositeField = workItem.Selection.Field;
        var sourceField = compositeField.Sources[current.SchemaName];
        var sourceRequirements = sourceField.Requirements!;
        var requirements = sourceRequirements.Requirements!;
        requirementAliases = new RequirementAliasContext(
            sourceRequirements.Fields,
            current.RequirementAliases,
            aliasTypeConditions: false);

        return TryInlineRequirements(
            requirements,
            new RequirementTarget(
                workItem.Selection.SelectionSetId,
                workItem.Selection.Field.DeclaringType,
                workItem.Selection.Path)
            {
                ProvidesReader = providesReader
            },
            conditions,
            workItem.SourceSchemaNodePolicy,
            dependentStepId,
            ref current,
            excludedStep,
            excludedStepIds,
            allowRequiringSchemaSteps: false,
            index,
            ref backlog,
            ref steps,
            depthUpdates,
            requirementAliases);
    }

    // Tries to inline the requirement selections into the steps that select the selection set of
    // the target. Returns the selections that no step could take, or null if all were inlined.
    // The excluded step, the steps that depend on it, and the steps that do not run for all
    // readers with the conditions never take the selections. Steps of the requiring schema only
    // take them when allowRequiringSchemaSteps is set.
    private SelectionSetNode? TryInlineRequirements(
        SelectionSetNode requirementSelections,
        RequirementTarget target,
        ExecutionNodeCondition[]? conditions,
        SourceSchemaNodePlanningPolicy? sourceSchemaNodePolicy,
        int dependentStepId,
        ref PlanNode current,
        OperationPlanStep? excludedStep,
        ImmutableHashSet<int>? excludedStepIds,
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
        MintSiblingCollisionAliases(requirements, target.SelectionSetId, index, requirementAliases);
        MintTypeConditionAliases(requirements, target, current, index, requirementAliases);

        // Applies the aliases settled for the context.
        requirements = requirementAliases.ApplyAliases(requirements);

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
            if (!RunsForConditions(step, conditions))
            {
                // we cannot inline the field requirements into a step that can be skipped
                // while the step that reads them runs.
                continue;
            }

            if (IsOrDependsOn(step, excludedStep, steps) || IsOrDependsOnAny(step, excludedStepIds, steps))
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

            if (!RequirementTypeConditions.CanProvideValues(
                _schema,
                step,
                target.Path,
                target.Path.Length,
                current.HasDeferredFragments))
            {
                // the step does not fetch the entities that its type conditions do not match.
                continue;
            }

            if (!TryInlineSelectionSetIntoStep(
                step,
                target.SelectionSetId,
                target.Type,
                target.Path,
                requirements,
                dependentStepId,
                conditions,
                index,
                requirementAliases,
                GetProvidesScope(current, step, target, index),
                current.HasDeferredFragments,
                current.DeferAnchorPath is null,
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
                AddConditions(nestedFieldsWithRequirements, conditions),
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
                            Conditions = CombineConditions(conditions, entry.Conditions),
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
        var internalRequirementsType = target.Type;

        // Outside of a deferred part, a requirement of an object type in a selection set of an
        // interface is selected in a fragment on the object type.
        if (current.DeferAnchorPath is null
            && target.Type is FusionObjectTypeDefinition requirementObjectType
            && !target.Path.IsRoot
            && target.Path[target.Path.Length - 1].Kind is SelectionPathSegmentKind.InlineFragment
            && FindSelectionSetType(
                current.InternalOperationDefinition.SelectionSet,
                _schema.GetOperationType(current.InternalOperationDefinition.Operation),
                index,
                index.TryGetOriginalIdFromCloned(target.SelectionSetId, out var originalTargetId)
                    ? originalTargetId
                    : target.SelectionSetId) is FusionInterfaceTypeDefinition interfaceType
            && HasSelectionOutsideInterface(interfaceType, internalRequirements))
        {
            var objectRequirements = new SelectionSetNode(internalRequirements.Selections);
            index.Register(objectRequirements);
            internalRequirements = new SelectionSetNode(
            [
                new InlineFragmentNode(
                    null,
                    new NamedTypeNode(requirementObjectType.Name),
                    [],
                    objectRequirements)
            ]);
            index.Register(target.SelectionSetId, internalRequirements);
            internalRequirementsType = interfaceType;
        }

        var internalOperation =
            InlineSelectionsIntoOverallOperation(
                current.InternalOperationDefinition,
                index,
                internalRequirementsType,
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
                target.Path,
                conditions,
                current.HasDeferredFragments) is { } ancestorMatch
            && !IsOrDependsOn(ancestorMatch.Step, excludedStep, steps)
            && !IsOrDependsOnAny(ancestorMatch.Step, excludedStepIds, steps)
            && (allowRequiringSchemaSteps
                || !string.Equals(ancestorMatch.Step.SchemaName, current.SchemaName, StringComparison.Ordinal)))
        {
            if (TryInlineIntoAncestorStep(
                ancestorMatch, requirements, target.Path,
                dependentStepId, index, GetProvidesScope(current, ancestorMatch, target, index),
                ref steps, out var unresolvable,
                out var nestedAncestorFieldsWithRequirements,
                treatSourceExternalAsUnresolvable: sourceSchemaNodePolicy is not null))
            {
                requirements = null;
                if (depthUpdates is not null && !ancestorMatch.Step.Dependents.Contains(dependentStepId))
                {
                    depthUpdates.Add((ancestorMatch.Step.Id, dependentStepId));
                }

                backlog = backlog.PushRequirements(
                    AddConditions(nestedAncestorFieldsWithRequirements, conditions),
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
                                Conditions = CombineConditions(conditions, entry.Conditions),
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
        ExecutionNodeCondition[]? readerConditions,
        SelectionSetIndexBuilder index,
        RequirementAliasContext requirementAliases,
        ProvidesScope? providesScope,
        bool hasDeferredFragments,
        bool allowObjectTypeCondition,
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
            _partitioner.Partition(input, providesScope);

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
            List<ISelectionNode>? selectionsToInline = null;
            List<ISelectionNode>? collidingSelections = null;

            for (var i = 0; i < resolvable.Selections.Count; i++)
            {
                var selection = resolvable.Selections[i];

                if (selection is FieldNode field
                    && HasArgumentConflict(
                        field,
                        existingSelectionSet.Selections,
                        requirementAliases.AliasTypeConditions))
                {
                    var internalAlias = requirementAliases.MintAlias(field);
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

        var resolvableSelectionSets =
            CollectSelectionSetsToRedirect(
                step,
                readerConditions,
                resolvable,
                partitionUnresolvable,
                fieldsWithRequirements,
                targetSelectionSetId,
                index,
                hasDeferredFragments);

        // A requirement of an object type in a selection set of an interface is selected in a
        // fragment on the object type.
        var (selectionsToWrite, selectionsToWriteType) =
            allowObjectTypeCondition
            && !path.IsRoot
            && path[path.Length - 1].Kind is SelectionPathSegmentKind.InlineFragment
            && selectionSetType is FusionObjectTypeDefinition
                ? CreateLookupKeySelections(
                    step,
                    new SelectionSet(targetSelectionSetId, resolvable, selectionSetType, path),
                    index,
                    resolvable)
                : (resolvable, selectionSetType);

        var operation =
            InlineSelections(
                step.Definition,
                index,
                selectionsToWriteType,
                targetSelectionSetId,
                selectionsToWrite);

        if (resolvableSelectionSets is not null)
        {
            var mergedIds = GetMergedSelectionSetIds(resolvableSelectionSets, index);
            partitionUnresolvable = RedirectToMergedSelectionSets(partitionUnresolvable, mergedIds);
            fieldsWithRequirements = RedirectToMergedSelectionSets(fieldsWithRequirements, mergedIds);
        }

        updatedStep = step with
        {
            Definition = operation,

            // the requirement can introduce selection sets whose unresolvable children are
            // planned as lookups, and those lookups read their key from this step.
            SelectionSets = hasDeferredFragments
                ? step.SelectionSets
                : SelectionSetIndexer.CreateIdSet(operation.SelectionSet, index),

            // the step containing the field requirements is now dependent on this step.
            Dependents = step.Dependents.Add(dependentStepId)
        };

        unresolvable = partitionUnresolvable;
        return true;
    }

    // Gets the fields that the parent fields in the step provide to the selection set with
    // @provides, or null if they provide none. An event stream message only holds the fields of
    // its own shape, so its parent fields provide none.
    private SelectionSetNode? GetProvidedFields(
        PlanNode current,
        OperationPlanStep step,
        uint selectionSetId,
        SelectionSetIndexBuilder index,
        out ITypeDefinition type)
    {
        type = step.Type;

        if (!HasProvides(step.SchemaName!)
            || (current.EventStreamDirective is not null
                && step.Definition.Operation is OperationType.Subscription)
            || FindSelectionSet(
                step.Definition.SelectionSet,
                index,
                step.RootSelectionSetId) is not { } root)
        {
            return null;
        }

        return _partitioner.GetProvidedFields(step.SchemaName!, root, step.Type, selectionSetId, index, out type);
    }

    // Gets what the parent fields in the step provide to the target, or null if they provide nothing
    // or the target must not read it.
    private ProvidesScope? GetProvidesScope(
        PlanNode current,
        OperationPlanStep step,
        RequirementTarget target,
        SelectionSetIndexBuilder index)
    {
        var provided = GetProvidedFields(current, step, target.SelectionSetId, index, out var type);

        // Inside a deferred part the provided fields of a type condition stay out of reach.
        var readerType = current.DeferAnchorPath is null ? target.Type : type;

        return _partitioner.GetFieldsProvidedOnType(type, readerType, provided) is { } fields
            ? CreateProvidesScope(current, fields, target, step, target.SelectionSetId, index)
            : null;
    }

    // Gets what the parent fields in the step and the connectors provide to the target, or null if
    // they provide nothing or the target must not read it.
    private ProvidesScope? GetProvidesScope(
        PlanNode current,
        AncestorStepMatch match,
        RequirementTarget target,
        SelectionSetIndexBuilder index)
        => GetProvidedFields(current, match, target.Type, index) is { } fields
            ? CreateProvidesScope(current, fields, target, match.Step, match.SelectionSetId, index)
            : null;

    // Creates the scope with the conditions of the reader that the step and the parents of the
    // provided fields do not carry already, or null if the reader must not read provided fields.
    private ProvidesScope? CreateProvidesScope(
        PlanNode current,
        SelectionSetNode fields,
        RequirementTarget target,
        OperationPlanStep step,
        uint selectionSetId,
        SelectionSetIndexBuilder index)
    {
        if (target.ProvidesReader is not { } reader)
        {
            return new ProvidesScope(fields, []);
        }

        if (GetProvidesConditions(reader, index) is not { } readerConditions)
        {
            return null;
        }

        var readerSelectionSetId = reader.WorkItem.Selection.SelectionSetId;

        // A field that reads the value through a context is below the target, so the conditions on
        // the path to the field apply to the value too.
        if (readerSelectionSetId != target.SelectionSetId
            && GetCommonConditions(
                current.InternalOperationDefinition.SelectionSet,
                readerSelectionSetId,
                index,
                []) is { } pathConditions)
        {
            readerConditions = [.. readerConditions.Union(pathConditions)];
        }

        ExecutionNodeCondition[] conditions = [.. readerConditions.Except(step.Conditions)];

        if (conditions.Length > 0)
        {
            var parentConditions =
                GetCommonConditions(step.Definition.SelectionSet, selectionSetId, index, []) ?? [];
            conditions = [.. conditions.Except(parentConditions)];
        }

        return new ProvidesScope(fields, conditions);
    }

    // Gets the conditions that every occurrence of the target selection set is below, or null if it
    // does not occur.
    private static ExecutionNodeCondition[]? GetCommonConditions(
        SelectionSetNode selectionSet,
        uint targetSelectionSetId,
        SelectionSetIndexBuilder index,
        ExecutionNodeCondition[] conditions)
    {
        if (index.IsRegistered(selectionSet) && index.GetId(selectionSet) == targetSelectionSetId)
        {
            return conditions;
        }

        ExecutionNodeCondition[]? common = null;

        foreach (var selection in selectionSet.Selections)
        {
            var child = selection switch
            {
                FieldNode field => field.SelectionSet,
                InlineFragmentNode fragment => fragment.SelectionSet,
                _ => null
            };

            if (child is null)
            {
                continue;
            }

            var childConditions = ExtractConditions(selection.Directives) is { } added
                ? [.. conditions, .. added]
                : conditions;

            if (GetCommonConditions(child, targetSelectionSetId, index, childConditions) is { } found)
            {
                common = common is null ? found : [.. common.Intersect(found)];
            }
        }

        return common;
    }

    private bool HasProvides(string schemaName)
    {
        _schemasWithProvides ??= _schema.Types.AsEnumerable(allowInaccessibleFields: true)
            .OfType<FusionComplexTypeDefinition>()
            .SelectMany(type => type.Fields.AsEnumerable(allowInaccessibleFields: true))
            .SelectMany(field => field.Sources.Members)
            .Where(source => source.Provides is not null)
            .Select(source => source.SchemaName)
            .ToFrozenSet(StringComparer.Ordinal);

        return _schemasWithProvides.Contains(schemaName);
    }

    // The unresolvable parts are only planned against the selection sets of the step if the step
    // runs whenever their reader runs. Returns null if there is nothing to redirect, and always for
    // an operation with a deferred fragment below the operation root.
    private static List<(SelectionSetNode Node, uint Id)>? CollectSelectionSetsToRedirect(
        OperationPlanStep step,
        ExecutionNodeCondition[]? readerConditions,
        SelectionSetNode resolvable,
        ImmutableStack<ConditionedSelectionSet> unresolvable,
        ImmutableStack<ConditionedFieldSelection> fieldsWithRequirements,
        uint targetSelectionSetId,
        SelectionSetIndexBuilder index,
        bool hasDeferredFragments)
    {
        if (hasDeferredFragments || !RunsForConditions(step, readerConditions))
        {
            return null;
        }

        if (unresolvable.All(entry => entry.SelectionSet.Id == targetSelectionSetId)
            && fieldsWithRequirements.All(entry => entry.FieldSelection.SelectionSetId == targetSelectionSetId))
        {
            return null;
        }

        List<(SelectionSetNode Node, uint Id)> selectionSets = [];
        CollectChildSelectionSetIds(resolvable, index, selectionSets);
        return selectionSets;
    }

    private static void CollectChildSelectionSetIds(
        SelectionSetNode selectionSet,
        SelectionSetIndexBuilder index,
        List<(SelectionSetNode Node, uint Id)> selectionSets)
    {
        foreach (var selection in selectionSet.Selections)
        {
            var child = selection switch
            {
                FieldNode field => field.SelectionSet,
                InlineFragmentNode inlineFragment => inlineFragment.SelectionSet,
                _ => null
            };

            if (child is null)
            {
                continue;
            }

            if (index.IsRegistered(child))
            {
                selectionSets.Add((child, index.GetId(child)));
            }

            CollectChildSelectionSetIds(child, index, selectionSets);
        }
    }

    // A selection set of a requirement that merged into a selection set the step already had now
    // has the id of that selection set. Returns the new id by the id before the merge.
    private static Dictionary<uint, uint> GetMergedSelectionSetIds(
        List<(SelectionSetNode Node, uint Id)> selectionSetsBeforeInlining,
        SelectionSetIndexBuilder index)
    {
        var mergedIds = new Dictionary<uint, uint>();

        foreach (var (node, id) in selectionSetsBeforeInlining)
        {
            var mergedId = index.GetId(node);

            if (mergedId != id)
            {
                mergedIds.TryAdd(id, mergedId);
            }
        }

        return mergedIds;
    }

    private static ImmutableStack<ConditionedSelectionSet> RedirectToMergedSelectionSets(
        ImmutableStack<ConditionedSelectionSet> unresolvable,
        Dictionary<uint, uint> mergedIds)
    {
        var redirected = ImmutableStack<ConditionedSelectionSet>.Empty;

        foreach (var entry in unresolvable.Reverse())
        {
            redirected = redirected.Push(
                mergedIds.TryGetValue(entry.SelectionSet.Id, out var mergedId)
                    ? entry with { SelectionSet = entry.SelectionSet with { Id = mergedId } }
                    : entry);
        }

        return redirected;
    }

    private static ImmutableStack<ConditionedFieldSelection> RedirectToMergedSelectionSets(
        ImmutableStack<ConditionedFieldSelection> fieldsWithRequirements,
        Dictionary<uint, uint> mergedIds)
    {
        var redirected = ImmutableStack<ConditionedFieldSelection>.Empty;

        foreach (var entry in fieldsWithRequirements.Reverse())
        {
            redirected = redirected.Push(
                mergedIds.TryGetValue(entry.FieldSelection.SelectionSetId, out var mergedId)
                    ? entry with { FieldSelection = entry.FieldSelection with { SelectionSetId = mergedId } }
                    : entry);
        }

        return redirected;
    }

    private static SelectionSetNode? FindSelectionSet(
        SelectionSetNode selectionSet,
        ISelectionSetIndex index,
        uint targetSelectionSetId)
    {
        if (index.IsRegistered(selectionSet)
            && index.GetId(selectionSet) == targetSelectionSetId)
        {
            return selectionSet;
        }

        for (var i = 0; i < selectionSet.Selections.Count; i++)
        {
            switch (selectionSet.Selections[i])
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
    private static void MintSiblingCollisionAliases(
        SelectionSetNode requirements,
        uint selectionSetId,
        SelectionSetIndexBuilder index,
        RequirementAliasContext requirementAliases)
    {
        if (index.TryGetSelectionSet(selectionSetId, out var siblingSelections))
        {
            var aliasTypeConditions = requirementAliases.AliasTypeConditions;

            foreach (var selection in requirements.Selections)
            {
                if (selection is FieldNode field
                    && HasArgumentConflict(field, siblingSelections.Selections, aliasTypeConditions))
                {
                    requirementAliases.MintAlias(field);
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
                            requirementAliases.MintAlias(fragmentField);
                        }
                    }
                }
            }
        }
    }

    // Mints an alias for each requirement field of an object type that is selected below its type
    // condition in a selection set of an abstract type, when another possible type of that selection
    // set has a field of the same name with another type.
    private void MintTypeConditionAliases(
        SelectionSetNode requirements,
        RequirementTarget target,
        PlanNode current,
        SelectionSetIndexBuilder index,
        RequirementAliasContext requirementAliases)
    {
        if (current.DeferAnchorPath is not null
            || target.Type is not FusionObjectTypeDefinition objectType
            || target.Path.IsRoot
            || target.Path[target.Path.Length - 1].Kind is not SelectionPathSegmentKind.InlineFragment
            || FindSelectionSetType(
                current.InternalOperationDefinition.SelectionSet,
                _schema.GetOperationType(current.InternalOperationDefinition.Operation),
                index,
                index.TryGetOriginalIdFromCloned(target.SelectionSetId, out var originalTargetId)
                    ? originalTargetId
                    : target.SelectionSetId) is not { } selectionSetType
            || !selectionSetType.IsAbstractType())
        {
            return;
        }

        var possibleTypes = _schema.GetPossibleTypes(selectionSetType, includeInaccessible: true);

        foreach (var selection in requirements.Selections)
        {
            if (selection is not FieldNode field
                || !objectType.Fields.TryGetField(field.Name.Value, allowInaccessibleFields: true, out var ownField))
            {
                continue;
            }

            foreach (var possibleType in possibleTypes)
            {
                if (!ReferenceEquals(possibleType, objectType)
                    && possibleType.Fields.TryGetField(
                        field.Name.Value,
                        allowInaccessibleFields: true,
                        out var otherField)
                    && !ownField.Type.Equals(otherField.Type, TypeComparison.Structural))
                {
                    requirementAliases.MintAlias(field, objectType.Name + "." + field.Name.Value);
                    break;
                }
            }
        }
    }

    // Mints and applies the aliases of requirement fields that collide with client selections. With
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

        public string MintAlias(FieldNode field) => MintAlias(field, field.Name.Value);

        // Mints an alias that the registry shares between the fields of the given registry name.
        public string MintAlias(FieldNode field, string registryName)
        {
            for (var i = 0; i < _aliases.Count; i++)
            {
                if (_aliases[i].Key.Matches(field))
                {
                    return _aliases[i].Alias;
                }
            }

            _registry = _registry.GetOrAdd(registryName, field, out var alias);
            var key = new RequirementFieldSelectionKey(field);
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

        private bool TryGetAlias(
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
                    || _aliasesByMap.ContainsKey(map)
                    || !TryCreateRootFieldSelectionKey(map, out var mapKey)
                    || !key.Equals(mapKey))
                {
                    continue;
                }

                _aliasesByMap.Add(map, alias);
            }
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

        private RequirementAliasRegistry(
            ImmutableArray<RequirementFieldAlias> entries)
            => _entries = entries;

        public static RequirementAliasRegistry Empty { get; } = new([]);

        public bool IsEmpty => _entries.IsDefaultOrEmpty;

        public RequirementAliasRegistry GetOrAdd(FieldNode field, out string alias)
            => GetOrAdd(field.Name.Value, field, out alias);

        public RequirementAliasRegistry GetOrAdd(string registryName, FieldNode field, out string alias)
        {
            var entries = _entries;
            var key = new RequirementFieldSelectionKey(registryName, field.Arguments);

            for (var i = 0; i < entries.Length; i++)
            {
                if (entries[i].Key.Equals(key))
                {
                    alias = entries[i].Alias;
                    return this;
                }
            }

            alias = $"fusion__requirement_{field.Name.Value}_{entries.Length}";
            return new(entries.Add(new RequirementFieldAlias(key, alias)));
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

            if (requirementField.Arguments.Count != existingField.Arguments.Count)
            {
                return true;
            }

            for (var i = 0; i < requirementField.Arguments.Count; i++)
            {
                if (!SyntaxComparer.BySyntax.Equals(
                    requirementField.Arguments[i],
                    existingField.Arguments[i]))
                {
                    return true;
                }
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
                $"Selections '{selectionsToInline}' could not be inlined into selection set of type "
                + $"'{selectionSetType.Name}', as no selection set with the ID "
                + $"'{targetSelectionSetId}' was found.");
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
        SelectionPath targetPath,
        ExecutionNodeCondition[]? conditions,
        bool hasDeferredFragments)
    {
        // Walk the internal operation AST depth-first, tracking:
        // - A stack of (SelectionSetNode, ISelectionNode, ITypeDefinition) from root to current
        // - The current type at each level
        var path = new List<(SelectionSetNode SelectionSet, ISelectionNode ConnectingNode, ITypeDefinition Type)>();
        var rootType = _schema.GetOperationType(internalOperation.Operation);

        return WalkSelectionSet(
            internalOperation.SelectionSet, rootType, path,
            SelectionPath.Root, _schema, steps, index, targetSelectionSetId, targetPath, conditions,
            hasDeferredFragments);

        static AncestorStepMatch? WalkSelectionSet(
            SelectionSetNode selectionSet,
            ITypeDefinition currentType,
            List<(SelectionSetNode SelectionSet, ISelectionNode ConnectingNode, ITypeDefinition Type)> path,
            SelectionPath currentPath,
            FusionSchemaDefinition schema,
            ImmutableList<PlanStep> steps,
            SelectionSetIndexBuilder index,
            uint targetSelectionSetId,
            SelectionPath targetPath,
            ExecutionNodeCondition[]? conditions,
            bool hasDeferredFragments)
        {
            var selectionSetId = index.GetId(selectionSet);

            if (selectionSetId == targetSelectionSetId
                && currentPath.Equals(targetPath))
            {
                // Found the target. Trace back to find the deepest ancestor SS ID
                // that exists in any step's SelectionSets.
                var ancestorPathLength = targetPath.Length;

                for (var i = path.Count - 1; i >= 0; i--)
                {
                    var entry = path[i];

                    if (entry.ConnectingNode is not InlineFragmentNode { TypeCondition: null })
                    {
                        ancestorPathLength--;
                    }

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
                            && RunsForConditions(step, conditions)
                            && RequirementTypeConditions.CanProvideValues(
                                schema,
                                step,
                                targetPath,
                                ancestorPathLength,
                                hasDeferredFragments)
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
                                targetPath,
                                conditions,
                                hasDeferredFragments);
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
                            targetPath,
                            conditions,
                            hasDeferredFragments);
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
        ProvidesScope? providesScope,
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
            _partitioner.Partition(input, providesScope);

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

    // Gets the fields that the parent fields in the step and the connectors provide to the target.
    private SelectionSetNode? GetProvidedFields(
        PlanNode current,
        AncestorStepMatch match,
        ITypeDefinition readerType,
        SelectionSetIndexBuilder index)
    {
        var schemaName = match.Step.SchemaName!;

        if (!HasProvides(schemaName))
        {
            return null;
        }

        var fields = GetProvidedFields(current, match.Step, match.SelectionSetId, index, out _);
        var type = match.Type;

        foreach (var connector in match.Connectors)
        {
            if (!_partitioner.TryEnterProvidesScope(
                schemaName,
                connector.Node,
                type,
                fields,
                out _,
                out var childType,
                out fields))
            {
                return null;
            }

            type = childType;
        }

        return _partitioner.GetFieldsProvidedOnType(
            type,
            current.DeferAnchorPath is null ? readerType : type,
            fields);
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
        SelectionPath Path)
    {
        // The field that needs the requirement, or null if the requirement is not read for a field.
        public ProvidesReader? ProvidesReader { get; init; }
    }

    // The field that needs a requirement, and the step that holds it. The field is either inlined
    // into that step or gets a lookup of its own.
    private readonly record struct ProvidesReader(
        FieldRequirementWorkItem WorkItem,
        OperationPlanStep Step,
        bool IsInlined);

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

    private readonly record struct SearchStats(
        int SearchSpace,
        int ExpandedNodes,
        bool HasCyclicPlans);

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
