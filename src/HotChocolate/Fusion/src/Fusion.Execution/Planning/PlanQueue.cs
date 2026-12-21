using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using HotChocolate.Execution;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Planning.Partitioners;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Types;
using Lookup = HotChocolate.Fusion.Types.Metadata.Lookup;
using ThrowHelper = HotChocolate.Fusion.Execution.ThrowHelper;

namespace HotChocolate.Fusion.Planning;

/// <summary>
/// A priority queue of plan nodes, ordered by cost (lowest first).
/// Handles scoring and branch expansion so the planner can focus on
/// search logic rather than queue mechanics.
/// </summary>
internal sealed class PlanQueue(FusionSchemaDefinition schema)
{
    private readonly PriorityQueue<PlanNode, double> _queue = new();
    private PlanStateKeyBuilder? _stateKeys;
    private Dictionary<string, double>? _bestPathCosts;

    /// <summary>
    /// The number of plan nodes currently in the queue.
    /// </summary>
    public int Count => _queue.Count;

    /// <summary>
    /// Removes and returns the cheapest plan node.
    /// </summary>
    public bool TryDequeue(out PlanNode node, out double priority)
        => _queue.TryDequeue(out node!, out priority);

    /// <summary>
    /// Returns the cheapest plan node without removing it.
    /// </summary>
    public bool TryPeek(out PlanNode node, out double priority)
        => _queue.TryPeek(out node!, out priority);

    /// <summary>
    /// Removes all plan nodes from the queue.
    /// </summary>
    public void Clear()
    {
        _queue.Clear();
        _bestPathCosts?.Clear();
    }

    /// <summary>
    /// Enqueues and scores a single plan node to this queue.
    /// </summary>
    public void Enqueue(PlanNode node)
    {
        if (node.Options is { DeduplicateStates: true, UseDependencyDepth: true }
            && (_stateKeys ??= new PlanStateKeyBuilder(schema)).Create(node) is { } key)
        {
            var costs = _bestPathCosts ??= [with(StringComparer.Ordinal)];
            var pathCost = node.PathCost;
            if (costs.TryGetValue(key, out var bestPathCost) && bestPathCost <= pathCost)
            {
                return;
            }

            costs[key] = pathCost;
        }

        _queue.Enqueue(node, PlannerCostEstimator.ScoreNode(node, schema));
    }

    /// <summary>
    /// Expands a plan node's next work item into all possible branches
    /// (one per candidate schema or lookup) and enqueues each branch.
    /// </summary>
    public void EnqueueBranches(PlanNode planNodeTemplate)
    {
        var nextWorkItem =
            planNodeTemplate.Backlog.IsEmpty
                ? null
                : planNodeTemplate.Backlog.Peek();

        // we reset the resolution cost so that the next plan is not chosen based
        // on the last resolutions cost.
        planNodeTemplate = planNodeTemplate with { ResolutionCost = 0 };

        switch (nextWorkItem)
        {
            case null:
            case NodeFieldWorkItem:
                Enqueue(planNodeTemplate);
                break;

            case OperationWorkItem { Kind: OperationWorkItemKind.Root } wi:
                EnqueueRootPlanNodes(planNodeTemplate, wi);
                break;

            case OperationWorkItem { Kind: OperationWorkItemKind.Lookup } wi:
                EnqueueLookupPlanNodes(planNodeTemplate, wi, excludedSchema: null);
                break;

            case FieldRequirementWorkItem wi:
                EnqueueRequirePlanNodes(planNodeTemplate, wi);
                break;

            case NodeLookupWorkItem { Lookup: null } wi:
                EnqueueNodeLookupPlanNodes(planNodeTemplate, wi);
                break;

            default:
                throw new NotSupportedException(
                    "The work item type is not supported.");
        }
    }

    internal void EnqueueRootPlanNodes(
        PlanNode planNodeTemplate,
        OperationWorkItem workItem)
    {
        var candidateSchemas = schema.GetPossibleSchemas(workItem.SelectionSet).ToArray();

        if (planNodeTemplate.Options.ReduceLookupOrder
            && candidateSchemas.Length > 1
            && planNodeTemplate.OperationDefinition.Operation == OperationType.Query
            && planNodeTemplate.EventStreamDirective is null
            && workItem.Dependents.IsEmpty
            && workItem.SourceSchemaNodePolicy is null
            && workItem.SelectionSet.Path.IsRoot
            && workItem.SelectionSet.Type is FusionObjectTypeDefinition queryType
            && TryGetIndependentRootSchema(
                queryType,
                workItem,
                candidateSchemas,
                out var independentSchema,
                out var independentCost))
        {
            Enqueue(planNodeTemplate with
            {
                SchemaName = independentSchema,
                ResolutionCost = independentCost
            });
            return;
        }

        foreach (var (schemaName, resolutionCost) in candidateSchemas)
        {
            Enqueue(planNodeTemplate with
            {
                SchemaName = schemaName,
                ResolutionCost = resolutionCost
            });
        }
    }

    private bool TryGetIndependentRootSchema(
        FusionObjectTypeDefinition queryType,
        OperationWorkItem workItem,
        (string SchemaName, double Cost)[] candidateSchemas,
        [NotNullWhen(true)] out string? schemaName,
        out double cost)
    {
        schemaName = null;
        cost = 0;

        foreach (var source in queryType.Sources)
        {
            if (!source.Contexts.IsEmpty)
            {
                return false;
            }
        }

        var fields = new List<(FieldNode Field, FieldResolutionInfo Resolution)>();

        if (!TryCollectTargetFields(queryType, workItem.SelectionSet.Selections, fields)
            || fields.Count == 0)
        {
            return false;
        }

        foreach (var (candidate, candidateCost) in candidateSchemas)
        {
            var servesField = false;
            var independent = true;

            foreach (var (field, resolution) in fields)
            {
                if (!resolution.ContainsSchema(candidate))
                {
                    continue;
                }

                servesField = true;
                var definition = queryType.Fields.GetField(field.Name.Value, allowInaccessibleFields: true);

                if (resolution.Schemas.Length != 1
                    || schema.IsFieldProvided(queryType, field.Name.Value)
                    || !definition.Sources.TryGetMember(candidate, out var source)
                    || source.IsExternal
                    || source.IsSourceExternal
                    || source.Requirements is not null
                    || source.Provides is not null
                    || field.Directives.Count > 0)
                {
                    independent = false;
                    break;
                }
            }

            if (servesField
                && independent
                && (schemaName is null
                    || string.CompareOrdinal(candidate, schemaName) < 0))
            {
                schemaName = candidate;
                cost = candidateCost;
            }
        }

        return schemaName is not null;
    }

    public void EnqueueOmittedLookupBranches(PlanNode split, string keptSchema)
        => EnqueueLookupPlanNodes(split, (OperationWorkItem)split.Backlog.Peek(), keptSchema);

    private void EnqueueLookupPlanNodes(
        PlanNode planNodeTemplate,
        OperationWorkItem workItem,
        string? excludedSchema)
    {
        var backlog = planNodeTemplate.Backlog.Pop(out _);
        var type = (FusionComplexTypeDefinition)workItem.SelectionSet.Type;
        var candidates = planNodeTemplate.Options.UseDependencyDepth
            ? planNodeTemplate.GetCandidateSteps(workItem.SelectionSet.Id).ToArray()
            : null;
        var allCandidateSchemas = candidates is null
            ? planNodeTemplate.GetCandidateSchemas(workItem.SelectionSet.Id)
            : candidates.Select(candidate => candidate.SchemaName).ToImmutableHashSet();

        // If this work item already carries a chosen lookup, keep it and
        // only align the node schema to the lookup schema.
        if (workItem.Lookup is not null)
        {
            var branchBacklog = backlog.Push(candidates is null ? workItem : BindLookup(workItem.Lookup));
            var branchRemainingCost = EstimateRemainingCost(planNodeTemplate, branchBacklog);

            Enqueue(planNodeTemplate with
            {
                SchemaName = workItem.Lookup.SchemaName,
                ResolutionCost = GetResolutionCost(workItem.SelectionSet, workItem.Lookup.SchemaName),
                Backlog = branchBacklog,
                RemainingCost = branchRemainingCost
            });
            return;
        }

        // For abstract types, try to resolve through per-concrete-type lookups
        // before falling through to the standard abstract-type lookup path.
        if (type.Kind is TypeKind.Interface or TypeKind.Union)
        {
            TryEnqueueConcreteTypeLookupPlanNodes(
                planNodeTemplate,
                workItem,
                backlog,
                allCandidateSchemas,
                type);
        }

        // Materialized once so both this check and the self-reentry exclusion below
        // share the same candidate set.
        var candidateSchemas = schema.GetPossibleSchemas(workItem.SelectionSet).ToArray();

        if (excludedSchema is null
            && candidates is not null
            && planNodeTemplate.Options.ReduceLookupOrder
            && candidateSchemas.Length > 1
            && type is FusionObjectTypeDefinition objectType
            && !workItem.AllowSourceSchemaReentry
            && workItem.SourceSchemaNodePolicy is null
            && workItem.Dependents.IsEmpty
            && planNodeTemplate.EventStreamDirective is null
            && TryGetIndependentLookup(
                objectType,
                workItem,
                candidateSchemas,
                candidates,
                allCandidateSchemas,
                planNodeTemplate.OperationStepDepths,
                out var independentLookup,
                out var independentCost))
        {
            EnqueueDirectLookup(
                independentLookup, independentCost,
                BindLookup(independentLookup) with { LookupOrderSplit = planNodeTemplate });
            return;
        }

        // True only when the sole schema able to serve this selection is also the one
        // the self-reentry rule excludes, leaving zero candidate plans otherwise.
        var onlyCandidateIsExcludedSelf = !workItem.AllowSourceSchemaReentry
            && candidateSchemas is [(var soleSchema, _)]
            && soleSchema.Equals(workItem.FromSchema, StringComparison.Ordinal);

        // Each branch starts from the same popped template and mutates a local copy
        // of backlog state. This avoids recomputing backlog shape from collections
        // for every candidate.
        foreach (var (toSchema, resolutionCost) in candidateSchemas)
        {
            if (toSchema == excludedSchema
                || (!workItem.AllowSourceSchemaReentry
                    && toSchema == workItem.FromSchema
                    && !onlyCandidateIsExcludedSelf))
            {
                continue;
            }

            if (schema.TryGetBestDirectLookup(
                type,
                allCandidateSchemas.Remove(toSchema),
                toSchema,
                out var bestLookup))
            {
                EnqueueDirectLookup(bestLookup, resolutionCost, BindLookup(bestLookup));

                // A self-cyclic direct lookup requires, as its input key, the very fields it is
                // asked to produce, so it cannot bootstrap that key on its own. In that case we do
                // not let it suppress the parent-path walk: the parent path can supply the key from
                // an enclosing entity, which yields an acyclic plan.
                if (IsSelfCyclicLookup(workItem, bestLookup))
                {
                    EnqueueParentPathLookupPlanNodes(planNodeTemplate, workItem, backlog, toSchema, resolutionCost);
                }

                continue;
            }

            var hasEnqueuedResolvingDirectLookup = false;
            foreach (var lookup in schema.GetPossibleLookupsOrdered(workItem.SelectionSet.Type, toSchema))
            {
                var branchBacklog = backlog.Push(BindLookup(lookup));
                var branchRemainingCost = EstimateRemainingCost(planNodeTemplate, branchBacklog);
                Enqueue(planNodeTemplate with
                {
                    SchemaName = toSchema,
                    ResolutionCost = resolutionCost,
                    Backlog = branchBacklog,
                    RemainingCost = branchRemainingCost
                });

                // A self-cyclic lookup makes no progress on its own (see above), so it does not
                // count as a resolving direct lookup that can suppress the parent-path walk.
                if (!IsSelfCyclicLookup(workItem, lookup))
                {
                    hasEnqueuedResolvingDirectLookup = true;
                }
            }

            // If we did not find a direct lookup that can resolve the current selection set on its
            // own, we attempt to walk up the path we came from to see if we can lookup a parent type
            // or if we can just reuse the entire path we came from, e.g. viewer { ... }.
            if (!hasEnqueuedResolvingDirectLookup)
            {
                EnqueueParentPathLookupPlanNodes(planNodeTemplate, workItem, backlog, toSchema, resolutionCost);
            }
        }

        void EnqueueDirectLookup(Lookup lookup, double resolutionCost, OperationWorkItem boundWorkItem)
        {
            var branchBacklog = backlog.Push(boundWorkItem);
            Enqueue(planNodeTemplate with
            {
                SchemaName = lookup.SchemaName,
                ResolutionCost = resolutionCost,
                Backlog = branchBacklog,
                RemainingCost = EstimateRemainingCost(planNodeTemplate, branchBacklog)
            });
        }

        OperationWorkItem BindLookup(Lookup lookup)
        {
            if (candidates is not null)
            {
                foreach (var (step, _, fromSchema) in candidates)
                {
                    var path = workItem.SelectionSet.Path;
                    if ((!workItem.AllowSourceSchemaReentry && fromSchema == lookup.SchemaName)
                        || !step.Target.IsParentOfOrSame(path))
                    {
                        continue;
                    }

                    if (OperationPlanner.ContainsSelectionsAtPath(
                            step.Definition.SelectionSet, path.RelativeTo(step.Target), lookup.Requirements)
                        || (schema.TryGetBestDirectLookup(type, fromSchema, lookup.SchemaName, out var directLookup)
                            && ReferenceEquals(lookup, directLookup)))
                    {
                        return workItem with
                        {
                            Lookup = lookup,
                            ParentDepth = planNodeTemplate.OperationStepDepths[step.Id],
                            KeyProviderStepId = step.Id
                        };
                    }
                }
            }

            return workItem with { Lookup = lookup };
        }
    }

    private bool TryGetIndependentLookup(
        FusionObjectTypeDefinition type,
        OperationWorkItem workItem,
        (string SchemaName, double Cost)[] candidateSchemas,
        (OperationPlanStep Step, int Index, string SchemaName)[] keyCandidates,
        ImmutableHashSet<string> existingSchemas,
        ImmutableDictionary<int, int> stepDepths,
        [NotNullWhen(true)] out Lookup? lookup,
        out double cost)
    {
        lookup = null;
        cost = 0;

        if (keyCandidates.Length == 0)
        {
            return false;
        }

        var fields = new List<(FieldNode Field, FieldResolutionInfo Resolution)>();

        if (!TryCollectTargetFields(type, workItem.SelectionSet.Selections, fields)
            || fields.Count == 0)
        {
            return false;
        }

        foreach (var (candidate, candidateCost) in candidateSchemas)
        {
            if (candidate == workItem.FromSchema)
            {
                continue;
            }

            var servesField = false;
            var independent = true;
            List<SelectionSetNode>? fieldRequirements = null;

            foreach (var (field, resolution) in fields)
            {
                if (!resolution.ContainsSchema(candidate))
                {
                    continue;
                }

                servesField = true;
                var definition = type.Fields.GetField(field.Name.Value, allowInaccessibleFields: true);

                if (resolution.Schemas.Length != 1
                    || schema.IsFieldProvided(type, field.Name.Value)
                    || !definition.Sources.TryGetMember(candidate, out var source)
                    || source.IsExternal
                    || source.IsSourceExternal
                    || field.Directives.Count > 0)
                {
                    independent = false;
                    break;
                }

                if (source.Requirements is { } requirements)
                {
                    if (!requirements.ContextRequirements.IsEmpty
                        || requirements.Requirements is not { } reqSelections)
                    {
                        independent = false;
                        break;
                    }

                    fieldRequirements ??= [];
                    fieldRequirements.Add(reqSelections);
                }

                if (field.SelectionSet is { } child
                    && !IsIndependentSubtree(definition.Type.AsTypeDefinition(), child, candidate))
                {
                    independent = false;
                    break;
                }
            }

            if (servesField
                && independent
                && schema.TryGetBestDirectLookup(type, existingSchemas.Remove(candidate), candidate, out var direct)
                && !IsSelfCyclicLookup(workItem, direct)
                && HasIndependentKey(
                    type,
                    workItem.SelectionSet.Path,
                    direct,
                    keyCandidates,
                    stepDepths,
                    out var keyProviderDepth)
                && (fieldRequirements is null
                    || HasSatisfiedFieldRequirements(
                        type,
                        workItem.SelectionSet.Path,
                        fieldRequirements,
                        candidate,
                        keyCandidates,
                        stepDepths,
                        keyProviderDepth))
                && !AddsCompetingKeyProvider(type, direct, candidateSchemas, existingSchemas))
            {
                lookup = direct;
                cost = candidateCost;
                return true;
            }
        }

        return false;
    }

    private bool TryCollectTargetFields(
        FusionObjectTypeDefinition type,
        IReadOnlyList<ISelectionNode> selections,
        List<(FieldNode Field, FieldResolutionInfo Resolution)> fields)
    {
        foreach (var selection in selections)
        {
            switch (selection)
            {
                case FieldNode field:
                    if (field.Name.Value == IntrospectionFieldNames.TypeName)
                    {
                        continue;
                    }

                    if (!schema.TryGetFieldResolution(type, field.Name.Value, out var resolution)
                        || resolution.Schemas.IsEmpty)
                    {
                        return false;
                    }

                    fields.Add((field, resolution));
                    break;

                case InlineFragmentNode { Directives.Count: 0 } fragment
                    when fragment.TypeCondition is not { } typeCondition
                        || typeCondition.Name.Value.Equals(type.Name, StringComparison.Ordinal)
                        || type.Implements.ContainsName(typeCondition.Name.Value):
                    if (!TryCollectTargetFields(type, fragment.SelectionSet.Selections, fields))
                    {
                        return false;
                    }

                    break;

                default:
                    return false;
            }
        }

        return true;
    }

    private bool AddsCompetingKeyProvider(
        FusionObjectTypeDefinition type,
        Lookup entryLookup,
        (string SchemaName, double Cost)[] candidateSchemas,
        ImmutableHashSet<string> existingSchemas)
    {
        var candidate = entryLookup.SchemaName;
        foreach (var (otherCandidate, _) in candidateSchemas)
        {
            if (otherCandidate == candidate
                || !schema.TryGetBestDirectLookup(type, candidate, otherCandidate, out var direct))
            {
                continue;
            }

            var providers = existingSchemas.Remove(otherCandidate);
            if (schema.TryGetBestDirectLookup(type, providers, otherCandidate, out var existingLookup))
            {
                if (!schema.TryGetBestDirectLookup(
                    type, providers.Add(candidate), otherCandidate, out var updatedLookup)
                    || !ReferenceEquals(existingLookup, updatedLookup))
                {
                    return true;
                }

                continue;
            }

            // A source-external field can only echo a key supplied at entry.
            if (direct.Requirements.Selections.Any(selection => selection is FieldNode { SelectionSet: null } field
                && !RequirementsContainField(entryLookup.Requirements, field.Name.Value)
                && type.Fields.GetField(field.Name.Value, allowInaccessibleFields: true).Sources
                    .TryGetMember(candidate, out var source)
                && (source.IsExternal || source.IsSourceExternal)))
            {
                continue;
            }

            foreach (var source in type.Sources)
            {
                var otherProvider = source.SchemaName;
                if (otherProvider != candidate
                    && otherProvider != otherCandidate
                    && !existingSchemas.Contains(otherProvider)
                    && schema.TryGetBestDirectLookup(type, otherProvider, otherCandidate, out _))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool HasIndependentKey(
        FusionObjectTypeDefinition type,
        SelectionPath path,
        Lookup lookup,
        (OperationPlanStep Step, int Index, string SchemaName)[] keyCandidates,
        ImmutableDictionary<int, int> stepDepths,
        out int maxProviderDepth)
    {
        maxProviderDepth = 0;

        foreach (var source in type.Sources)
        {
            if (source.SchemaName != lookup.SchemaName
                && schema.TryGetBestDirectLookup(type, source.SchemaName, lookup.SchemaName, out var other)
                && !ReferenceEquals(other, lookup))
            {
                return false;
            }
        }

        foreach (var selection in lookup.Requirements.Selections)
        {
            if (selection is not FieldNode { SelectionSet: null, Directives.Count: 0 } field
                || !schema.TryGetFieldResolution(type, field.Name.Value, out var resolution))
            {
                return false;
            }

            var minFieldDepth = int.MaxValue;
            foreach (var (step, _, schemaName) in keyCandidates)
            {
                if (schemaName != lookup.SchemaName
                    && step.Target.IsParentOfOrSame(path)
                    && resolution.ContainsSchema(schemaName)
                    && !resolution.HasRequirements(schemaName))
                {
                    var depth = stepDepths.GetValueOrDefault(step.Id, 1);
                    if (depth < minFieldDepth)
                    {
                        minFieldDepth = depth;
                    }
                }
            }

            if (minFieldDepth == int.MaxValue)
            {
                return false;
            }

            if (minFieldDepth > maxProviderDepth)
            {
                maxProviderDepth = minFieldDepth;
            }
        }

        return true;
    }

    private bool HasSatisfiedFieldRequirements(
        FusionObjectTypeDefinition type,
        SelectionPath path,
        List<SelectionSetNode> fieldRequirements,
        string candidateSchema,
        (OperationPlanStep Step, int Index, string SchemaName)[] keyCandidates,
        ImmutableDictionary<int, int> stepDepths,
        int maxAllowedDepth)
    {
        foreach (var requirements in fieldRequirements)
        {
            foreach (var selection in requirements.Selections)
            {
                if (selection is not FieldNode { SelectionSet: null, Directives.Count: 0 } field
                    || schema.IsFieldProvided(type, field.Name.Value)
                    || !schema.TryGetFieldResolution(type, field.Name.Value, out var resolution))
                {
                    return false;
                }

                var satisfied = false;

                foreach (var (step, _, schemaName) in keyCandidates)
                {
                    if (schemaName != candidateSchema
                        && step.Target.IsParentOfOrSame(path)
                        && stepDepths.GetValueOrDefault(step.Id, 1) <= maxAllowedDepth
                        && resolution.ContainsSchema(schemaName)
                        && !resolution.HasRequirements(schemaName))
                    {
                        satisfied = true;
                        break;
                    }
                }

                if (!satisfied)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private bool IsIndependentSubtree(
        ITypeDefinition type,
        SelectionSetNode selectionSet,
        string ownerSchema)
    {
        if (type is not FusionObjectTypeDefinition objectType)
        {
            return false;
        }

        foreach (var selection in selectionSet.Selections)
        {
            switch (selection)
            {
                case FieldNode field:
                    if (field.Directives.Count > 0)
                    {
                        return false;
                    }

                    if (field.Name.Value == IntrospectionFieldNames.TypeName)
                    {
                        continue;
                    }

                    if (schema.IsFieldProvided(objectType, field.Name.Value)
                        || !schema.TryGetFieldResolution(objectType, field.Name.Value, out var resolution))
                    {
                        return false;
                    }

                    if (resolution.HasRequirements(ownerSchema))
                    {
                        return false;
                    }

                    var fieldDef = objectType.Fields.GetField(field.Name.Value, allowInaccessibleFields: true);

                    if (fieldDef.Sources.TryGetMember(ownerSchema, out var source)
                        && source.Provides is not null)
                    {
                        return false;
                    }

                    if (field.SelectionSet is { } child
                        && !IsIndependentSubtree(fieldDef.Type.AsTypeDefinition(), child, ownerSchema))
                    {
                        return false;
                    }

                    break;

                case InlineFragmentNode { Directives.Count: 0 } fragment
                    when fragment.TypeCondition is not { } typeCondition
                        || typeCondition.Name.Value.Equals(objectType.Name, StringComparison.Ordinal)
                        || objectType.Implements.ContainsName(typeCondition.Name.Value):
                    if (!IsIndependentSubtree(objectType, fragment.SelectionSet, ownerSchema))
                    {
                        return false;
                    }

                    break;

                default:
                    return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Walks up the path of the work item's selection set to enqueue plan branches that resolve it
    /// through a parent-type lookup on <paramref name="toSchema"/> (or reuse the whole path up to the
    /// root, e.g. <c>viewer { ... }</c>).
    /// </summary>
    private void EnqueueParentPathLookupPlanNodes(
        PlanNode planNodeTemplate,
        OperationWorkItem workItem,
        Backlog backlog,
        string toSchema,
        double resolutionCost)
    {
        foreach (var (lookupThroughPathWorkItem, cost, index) in LookupPathSearch.GetPossibleLookupsThroughPath(
            planNodeTemplate,
            workItem,
            toSchema,
            schema).OrderBy(
            static t => t.WorkItem.Lookup is { } lookup
                ? PlannerTopologyCache.CreateLookupOrderingKey(lookup)
                : string.Empty,
            StringComparer.Ordinal))
        {
            var branchBacklog = backlog.Push(lookupThroughPathWorkItem);
            var branchRemainingCost = EstimateRemainingCost(planNodeTemplate, branchBacklog);
            Enqueue(planNodeTemplate with
            {
                SchemaName = toSchema,
                SelectionSetIndex = index,
                ResolutionCost = resolutionCost + cost,
                Backlog = branchBacklog,
                RemainingCost = branchRemainingCost
            });
        }
    }

    /// <summary>
    /// Determines whether <paramref name="lookup"/> is self-cyclic for the given work item, meaning
    /// every field the work item asks it to produce is itself one of the key fields the lookup
    /// requires as input. Such a lookup cannot make progress on its own; the key must be supplied
    /// from the parent path instead.
    /// </summary>
    internal static bool IsSelfCyclicLookup(OperationWorkItem workItem, Lookup lookup)
    {
        var requested = workItem.SelectionSet.Node.Selections;

        if (requested.Count == 0)
        {
            return false;
        }

        foreach (var selection in requested)
        {
            if (selection is not FieldNode field
                || !RequirementsContainField(lookup.Requirements, field.Name.Value))
            {
                return false;
            }
        }

        return true;
    }

    private static bool RequirementsContainField(SelectionSetNode requirements, string fieldName)
    {
        foreach (var selection in requirements.Selections)
        {
            if (selection is FieldNode field
                && field.Name.Value.Equals(fieldName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Resolves an abstract type (interface/union) by finding per-concrete-type lookups.
    /// First tries to keep all concrete types on a single schema (fewer network hops),
    /// then falls back to spreading each concrete type to its best available schema.
    /// </summary>
    private bool TryEnqueueConcreteTypeLookupPlanNodes(
        PlanNode planNodeTemplate,
        OperationWorkItem workItem,
        Backlog backlog,
        ImmutableHashSet<string> allCandidateSchemas,
        FusionComplexTypeDefinition type)
    {
        var enqueued = false;
        var hasCoveringAbstractLookup = false;
        var possibleTypes = schema.GetPossibleTypes(type, includeInaccessible: true);

        if (possibleTypes.IsEmpty)
        {
            return false;
        }

        var candidateSchemas = schema.GetPossibleSchemas(workItem.SelectionSet).ToArray();

        // Phase 1: we try to find a single schema that can resolve all concrete types as
        // this would allow us to batch all requests to these into a single GraphQL batch request.
        foreach (var (toSchema, resolutionCost) in candidateSchemas)
        {
            if (IsExcludedSelf(workItem, toSchema, candidateSchemas))
            {
                continue;
            }

            var fromSchemas = allCandidateSchemas.Remove(toSchema);

            // If the target schema has a directly resolvable lookup returning the abstract type,
            // let the normal lookup path handle it instead of requiring a lookup for every concrete
            // type. Interface-object metadata alone is not enough: a non-resolvable key does not
            // provide a transition into the target schema.
            if (schema.TryGetBestDirectLookup(type, fromSchemas, toSchema, out var abstractLookup)
                && abstractLookup.FieldType.Name.Equals(type.Name, StringComparison.Ordinal))
            {
                hasCoveringAbstractLookup = true;
                continue;
            }

            var branchBacklog = backlog;
            var allFound = true;

            // for each concrete type that implements the abstract type,
            // find a lookup in the target schema.
            foreach (var possibleType in possibleTypes)
            {
                var concreteLookup = GetConcreteTypeLookup(possibleType, allCandidateSchemas, toSchema);

                // If any concrete type lacks a lookup we skip this schema.
                if (concreteLookup is null)
                {
                    allFound = false;
                    break;
                }

                // rewrite the selection set to target the concrete type with a
                // fragment path so the executor can match the runtime type.
                var selectionSet = new SelectionSet(
                    workItem.SelectionSet.Id,
                    workItem.SelectionSet.Node,
                    possibleType,
                    workItem.SelectionSet.Path.AppendFragment(possibleType.Name));

                var lookupWorkItem = workItem with { SelectionSet = selectionSet, Lookup = concreteLookup };
                branchBacklog = branchBacklog.Push(lookupWorkItem);
            }

            if (!allFound)
            {
                continue;
            }

            // all concrete types have lookups in this schema, enqueue a single plan node
            // that fans out to each concrete type at execution time.
            var branchRemainingCost = EstimateRemainingCost(planNodeTemplate, branchBacklog);
            Enqueue(planNodeTemplate with
            {
                SchemaName = toSchema,
                ResolutionCost = resolutionCost,
                Backlog = branchBacklog,
                RemainingCost = branchRemainingCost
            });

            enqueued = true;
        }

        if (enqueued || hasCoveringAbstractLookup)
        {
            return enqueued;
        }

        // Phase 2: if we do not find a single schema that can resolve all concrete types we
        // try to distribute each concrete type to the best available schema.
        var crossBacklog = backlog;
        string? topSchema = null;
        double topCost = 0;

        foreach (var possibleType in possibleTypes)
        {
            // rewrite the selection set to target the concrete type with a
            // fragment path so the executor can match the runtime type.
            var selectionSet = new SelectionSet(
                workItem.SelectionSet.Id,
                workItem.SelectionSet.Node,
                possibleType,
                workItem.SelectionSet.Path.AppendFragment(possibleType.Name));

            Lookup? concreteLookup = null;
            string? lookupSchema = null;
            double lookupCost = 0;

            var concreteCandidateSchemas = schema.GetPossibleSchemas(selectionSet).ToArray();

            // scan candidate schemas for the best lookup for this concrete type.
            foreach (var (candidateSchema, candidateCost) in concreteCandidateSchemas)
            {
                if (IsExcludedSelf(workItem, candidateSchema, concreteCandidateSchemas))
                {
                    continue;
                }

                if (GetConcreteTypeLookup(possibleType, allCandidateSchemas, candidateSchema) is { } candidateLookup)
                {
                    concreteLookup = candidateLookup;
                    lookupSchema = candidateSchema;
                    lookupCost = candidateCost;
                    break;
                }
            }

            // If any concrete type lacks a lookup we bail out;
            // otherwise, we could end up with silent failures at runtime.
            if (concreteLookup is null)
            {
                return false;
            }

            // The backlog is LIFO, so the last pushed item is processed first.
            // Track its schema so the plan node's SchemaName matches.
            topSchema = lookupSchema;
            topCost = lookupCost;

            var lookupWorkItem = workItem with { SelectionSet = selectionSet, Lookup = concreteLookup };
            crossBacklog = crossBacklog.Push(lookupWorkItem);
        }

        if (topSchema is null)
        {
            return false;
        }

        // all concrete types have lookups, enqueue a single plan node
        // that fans out to each concrete type at execution time.
        var crossRemainingCost = EstimateRemainingCost(planNodeTemplate, crossBacklog);
        Enqueue(planNodeTemplate with
        {
            SchemaName = topSchema,
            ResolutionCost = topCost,
            Backlog = crossBacklog,
            RemainingCost = crossRemainingCost
        });

        return true;
    }

    /// <summary>
    /// Determines whether the self-reentry rule excludes <paramref name="toSchema"/> for
    /// <paramref name="workItem"/>. The schema the selection set came from is only re-entered
    /// when it is the only one of <paramref name="candidateSchemas"/>.
    /// </summary>
    private static bool IsExcludedSelf(
        OperationWorkItem workItem,
        string toSchema,
        (string SchemaName, double Cost)[] candidateSchemas)
        => !workItem.AllowSourceSchemaReentry
            && toSchema.Equals(workItem.FromSchema, StringComparison.Ordinal)
            && candidateSchemas.Length > 1;

    /// <summary>
    /// Gets the lookup that resolves <paramref name="possibleType"/> in <paramref name="toSchema"/>,
    /// or <c>null</c> if there is none. Internal lookups are only used when no plan step holds the
    /// selection set yet, as for the leftovers of a requirement.
    /// </summary>
    private Lookup? GetConcreteTypeLookup(
        FusionComplexTypeDefinition possibleType,
        ImmutableHashSet<string> allCandidateSchemas,
        string toSchema)
    {
        if (schema.TryGetBestDirectLookup(
            possibleType,
            allCandidateSchemas.Remove(toSchema),
            toSchema,
            out var directLookup))
        {
            return directLookup;
        }

        return schema
            .GetPossibleLookupsOrdered(possibleType, toSchema)
            .FirstOrDefault(
                t => (!t.IsInternal || allCandidateSchemas.IsEmpty)
                    && t.FieldType.Name.Equals(possibleType.Name, StringComparison.Ordinal));
    }

    private static double EstimateRemainingCost(PlanNode planNodeTemplate, Backlog branchBacklog)
        => PlannerCostEstimator.EstimateRemainingCost(
            planNodeTemplate.Options,
            planNodeTemplate.MaxDepth,
            planNodeTemplate.OpsPerLevel,
            branchBacklog.Cost);

    private double GetResolutionCost(SelectionSet selectionSet, string schemaName)
    {
        foreach (var (candidateSchema, candidateCost) in schema.GetPossibleSchemas(selectionSet))
        {
            if (candidateSchema.Equals(schemaName, StringComparison.Ordinal))
            {
                return candidateCost;
            }
        }

        throw new InvalidOperationException(
            $"Schema '{schemaName}' is not a valid candidate for selection set '{selectionSet.Type.Name}'.");
    }

    private void EnqueueNodeLookupPlanNodes(
        PlanNode planNodeTemplate,
        NodeLookupWorkItem workItem)
    {
        var backlog = planNodeTemplate.Backlog.Pop(out _);
        var type = workItem.SelectionSet.Type;
        var hasEnqueuedLookup = false;

        // Same branching rule as lookup work items:
        // copy backlog state per branch, then
        // materialize a new node with the
        // branch-local lower bound.
        foreach (var (schemaName, resolutionCost) in schema.GetPossibleSchemas(
            workItem.SelectionSet,
            workItem.SourceSchemaNodePolicy?.AllowedSchemaNames))
        {
            var policy = workItem.SourceSchemaNodePolicy;
            if (policy?.Allows(schemaName) == false)
            {
                continue;
            }

            // If we have multiple ID lookups in a single schema,
            // we try to choose one that returns the desired type directly
            // and not an abstract type.
            var byIdLookup = SelectNodeBranchLookup(schema, type, schemaName);

            if (byIdLookup is null)
            {
                continue;
            }

            var candidateBacklog = backlog;
            if (policy is { CandidateGroupId: { } candidateGroupId })
            {
                policy = policy.BindCandidate(schemaName);
                candidateBacklog = backlog.BindSourceSchemaNodeCandidate(
                    candidateGroupId,
                    schemaName);
            }

            var lookupWorkItem = workItem with
            {
                Lookup = byIdLookup,
                SourceSchemaNodePolicy = policy
            };
            var branchBacklog = candidateBacklog.Push(lookupWorkItem);
            var branchRemainingCost = EstimateRemainingCost(planNodeTemplate, branchBacklog);
            Enqueue(planNodeTemplate with
            {
                SchemaName = schemaName,
                ResolutionCost = resolutionCost,
                Backlog = branchBacklog,
                RemainingCost = branchRemainingCost
            });

            hasEnqueuedLookup = true;
        }

        // It could be that we didn't find a suitable source schema for the requested selections
        // that also has a by ID resolver.
        // In this case we enqueue the best matching by ID lookup of any source schema.
        if (!hasEnqueuedLookup)
        {
            Lookup? byIdLookup;
            if (workItem.SourceSchemaNodePolicy?.AllowedSchemaNames is not { } allowedSchemaNames)
            {
                byIdLookup = SelectNodeBranchLookup(schema, type, schemaName: null);
            }
            else
            {
                byIdLookup = null;
                var schemaNames = allowedSchemaNames.ToArray();
                Array.Sort(schemaNames, StringComparer.Ordinal);

                foreach (var schemaName in schemaNames)
                {
                    byIdLookup = SelectNodeBranchLookup(schema, type, schemaName);
                    if (byIdLookup is not null)
                    {
                        break;
                    }
                }
            }

            if (byIdLookup is null)
            {
                if (workItem.SourceSchemaNodePolicy is not null)
                {
                    return;
                }

                throw ThrowHelper.NodeLookupNotFound(type.Name);
            }

            var policy = workItem.SourceSchemaNodePolicy;
            var candidateBacklog = backlog;
            if (policy is { CandidateGroupId: { } candidateGroupId })
            {
                policy = policy.BindCandidate(byIdLookup.SchemaName);
                candidateBacklog = backlog.BindSourceSchemaNodeCandidate(
                    candidateGroupId,
                    byIdLookup.SchemaName);
            }

            var lookupWorkItem = workItem with
            {
                Lookup = byIdLookup,
                SourceSchemaNodePolicy = policy
            };
            var branchBacklog = candidateBacklog.Push(lookupWorkItem);
            var branchRemainingCost = EstimateRemainingCost(planNodeTemplate, branchBacklog);
            Enqueue(planNodeTemplate with
            {
                SchemaName = byIdLookup.SchemaName,
                Backlog = branchBacklog,
                RemainingCost = branchRemainingCost
            });
        }
    }

    // Selects the by-id lookup a per-type continuation branch uses. It must be
    // the source schema's public, non-internal by-id lookup: the composed `node`
    // field on Apollo schemas, or the native public by-id lookup elsewhere.
    // Synthetic internal key lookups are reserved for _entities entity resolution.
    private static Lookup? SelectNodeBranchLookup(
        FusionSchemaDefinition schema,
        ITypeDefinition type,
        string? schemaName)
        => schema
            .GetPossibleLookupsOrdered(type, schemaName)
            .FirstOrDefault(l => l.Fields is [PathNode { PathSegment.FieldName.Value: "id" }]
                && !l.IsInternal);

    private void EnqueueRequirePlanNodes(
        PlanNode planNodeTemplate,
        FieldRequirementWorkItem workItem)
    {
        var backlog = planNodeTemplate.Backlog.Pop(out _);
        var candidates = planNodeTemplate.Options.UseDependencyDepth
            ? planNodeTemplate.GetCandidateSteps(workItem.Selection.SelectionSetId).ToArray()
            : null;
        var allCandidateSchemas = candidates is null
            ? planNodeTemplate.GetCandidateSchemas(workItem.Selection.SelectionSetId)
            : candidates.Select(candidate => candidate.SchemaName).ToImmutableHashSet();
        var selectionSetType = workItem.Selection.Field.DeclaringType;

        // Requirement planning can fork into inline and lookup paths.
        // Both are scored from the same popped template by cloning and
        // mutating backlog state per candidate.
        var requirementSchemas =
            schema.TryGetFieldResolution(selectionSetType, workItem.Selection.Field.Name, out var fieldResolution)
                ? fieldResolution.Schemas
                : workItem.Selection.Field.Sources.Schemas.OrderBy(static t => t, StringComparer.Ordinal).ToImmutableArray();

        foreach (var schemaName in requirementSchemas)
        {
            var candidateSchemas = allCandidateSchemas.Remove(schemaName);

            if (schemaName == planNodeTemplate.SchemaName)
            {
                // A field that reads from a context is resolved in a later request through a
                // lookup, so it is never inlined into the step that produced its parent.
                var readsFromContext = ReadsFromContext(workItem.Selection.Field, schemaName);

                if (!readsFromContext)
                {
                    var inlineBacklog = backlog.Push(workItem);
                    var inlineRemainingCost = EstimateRemainingCost(planNodeTemplate, inlineBacklog);
                    Enqueue(planNodeTemplate with
                    {
                        Backlog = inlineBacklog,
                        RemainingCost = inlineRemainingCost,
                    });
                }

                var emptyConsumerLookup = !readsFromContext
                    && workItem.Dependents.IsEmpty
                    && workItem.Conditions.Length == 0
                    && workItem.SourceSchemaNodePolicy is null
                    && candidates is not null
                    && workItem.Consumer is StepConsumer stepConsumer
                    && planNodeTemplate.Steps.ById(stepConsumer.StepId) is OperationPlanStep
                    {
                        Lookup: { } existingLookup,
                        Definition.SelectionSet.Selections: [FieldNode { SelectionSet.Selections.Count: 0 }]
                    } consumerStep
                    && AreFieldRequirementsInlinable(
                        workItem.Selection,
                        schemaName,
                        consumerStep,
                        planNodeTemplate.Steps,
                        candidates)
                        ? existingLookup
                        : null;

                if (schema.TryGetBestDirectLookup(
                    selectionSetType,
                    candidateSchemas.Remove(schemaName),
                    schemaName,
                    out var bestLookup))
                {
                    if (!ReferenceEquals(bestLookup, emptyConsumerLookup))
                    {
                        EnqueueRequirementLookup(bestLookup);
                    }

                    continue;
                }

                foreach (var lookup in schema.GetPossibleLookupsOrdered(selectionSetType, schemaName))
                {
                    if (!ReferenceEquals(lookup, emptyConsumerLookup))
                    {
                        EnqueueRequirementLookup(lookup);
                    }
                }
            }
            else
            {
                if (schema.TryGetBestDirectLookup(
                    selectionSetType,
                    candidateSchemas,
                    schemaName,
                    out var bestLookup))
                {
                    EnqueueRequirementLookup(bestLookup);
                    continue;
                }

                foreach (var lookup in schema.GetPossibleLookupsOrdered(selectionSetType, schemaName))
                {
                    EnqueueRequirementLookup(lookup);
                }
            }
        }

        void EnqueueRequirementLookup(Lookup lookup)
        {
            var lookupWorkItem = workItem with { Lookup = lookup };
            if (candidates is not null
                && workItem.Consumer is StepConsumer consumer
                && planNodeTemplate.Steps.ById(consumer.StepId) is OperationPlanStep consumerStep)
            {
                lookupWorkItem = ProjectRequirementLookupDepth(planNodeTemplate, lookupWorkItem, lookup, consumerStep, candidates);
            }

            var branchBacklog = backlog.Push(lookupWorkItem);
            Enqueue(planNodeTemplate with
            {
                SchemaName = lookup.SchemaName,
                Backlog = branchBacklog,
                RemainingCost = EstimateRemainingCost(planNodeTemplate, branchBacklog)
            });
        }
    }

    private FieldRequirementWorkItem ProjectRequirementLookupDepth(
        PlanNode plan,
        FieldRequirementWorkItem item,
        Lookup lookup,
        OperationPlanStep consumerStep,
        (OperationPlanStep Step, int Index, string SchemaName)[] candidates)
    {
        var (id, _, field, path) = item.Selection;
        var allowReentry = ReadsFromContext(field, lookup.SchemaName);
        var processedSchemas = new HashSet<string>();
        var partitioner = new SelectionSetPartitioner(schema);
        var remainingKey = lookup.Requirements;
        SelectionSetIndexBuilder? index = null;
        int? providerId = null;
        var parentDepth = 0;

        foreach (var (step, _, _) in candidates)
        {
            if (!OperationPlanner.IsEligibleLookupKeyProvider(
                    step, path, lookup, allowReentry, consumerStep, plan.Steps, processedSchemas))
            {
                continue;
            }

            SelectionSetNode? leftover = null;
            if (!OperationPlanner.ContainsSelectionsAtPath(
                    step.Definition.SelectionSet, path.RelativeTo(step.Target), remainingKey))
            {
                if (index is null)
                {
                    index = plan.SelectionSetIndex.ToBuilder();
                    index.Register(id, remainingKey);
                    OperationPlanner.RegisterRequirementSelectionSets(remainingKey, index);
                }

                var selectionSet = new SelectionSet(id, remainingKey, field.DeclaringType, path);
                var input = OperationPlanner.CreateLookupKeyPartitionerInput(step, selectionSet, index, item.SourceSchemaNodePolicy);
                var result = partitioner.Partition(input);
                if (result.Resolvable is not { Selections.Count: > 0 })
                {
                    continue;
                }

                if (!result.Unresolvable.IsEmpty && result.Unresolvable.Peek().SelectionSet is { } spill && spill.Id == id)
                {
                    leftover = spill.Node;
                }
            }

            var stepDepth = plan.OperationStepDepths[step.Id];
            if (stepDepth > parentDepth)
            {
                providerId = step.Id;
                parentDepth = stepDepth;
            }

            if (leftover is null)
            {
                break;
            }

            remainingKey = leftover;
        }

        return providerId is null
            ? item with { KeyProviderStepId = null }
            : item with { KeyProviderStepId = providerId, ParentDepth = parentDepth };
    }

    private bool AreFieldRequirementsInlinable(
        FieldSelection selection,
        string schemaName,
        OperationPlanStep consumerStep,
        ImmutableList<PlanStep> allSteps,
        (OperationPlanStep Step, int Index, string SchemaName)[] candidates)
    {
        if (selection.Field.DeclaringType is not FusionObjectTypeDefinition declaringType
            || !selection.Field.Sources.TryGetMember(schemaName, out var source)
            || source.Requirements is not { ContextRequirements.IsEmpty: true, Requirements: { } requirements })
        {
            return false;
        }

        foreach (var node in requirements.Selections)
        {
            if (node is not FieldNode { SelectionSet: null, Directives.Count: 0 } reqField
                || schema.IsFieldProvided(declaringType, reqField.Name.Value)
                || !declaringType.Fields.TryGetField(
                    reqField.Name.Value,
                    allowInaccessibleFields: true,
                    out var reqFieldDef)
                || !schema.TryGetFieldResolution(declaringType, reqField.Name.Value, out var resolution))
            {
                return false;
            }

            var satisfied = false;

            foreach (var (step, _, candidateSchema) in candidates)
            {
                if (step.Id != consumerStep.Id
                    && step.Conditions.Length == 0
                    && candidateSchema != schemaName
                    && step.Target.IsParentOfOrSame(selection.Path)
                    && resolution.ContainsSchema(candidateSchema)
                    && !resolution.HasRequirements(candidateSchema)
                    && reqFieldDef.Sources.TryGetMember(candidateSchema, out var reqSource)
                    && !reqSource.IsExternal
                    && !reqSource.IsSourceExternal
                    && !step.DependsOn(consumerStep, allSteps))
                {
                    satisfied = true;
                    break;
                }
            }

            if (!satisfied)
            {
                return false;
            }
        }

        return true;
    }

    private static bool ReadsFromContext(FusionOutputFieldDefinition field, string schemaName)
        => field.Sources.TryGetMember(schemaName, out var source)
            && source.Requirements is { ContextRequirements.Count: > 0 };
}
