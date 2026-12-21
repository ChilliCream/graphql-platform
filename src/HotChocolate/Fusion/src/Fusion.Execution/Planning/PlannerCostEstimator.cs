using System.Collections.Immutable;
using HotChocolate.Fusion.Planning.Partitioners;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Planning;

/// <summary>
/// The main purpose of the PlannerCostEstimator is to create a score for the OperationPlanner
/// that indicates how promising a plan branch is. It also tracks the estimated cost of
/// remaining work items and adjusts scores for field spillover across schemas and for
/// requirements that can be inlined into existing steps.
/// </summary>
internal static class PlannerCostEstimator
{
    private const double OperationStepCost = 10.0;
    private const double RequirementLookupCost = 12.0;
    private const double InlineLikelyCost = 1.0;

    /// <summary>
    /// Fake schema name added to the spillover set when a field can be served by the target
    /// schema but has requirements — counts as one extra operation in the spillover estimate.
    /// </summary>
    private const string RequirementSpilloverMarker = "__requirement__";

    /// <summary>
    /// Computes the priority score for a plan node that indicates how promising this plan branch is.
    /// Lower scores are explored first. The score adds up the path cost, remaining cost, resolution cost,
    /// and a small adjustment for the next backlog item (spillover or inline likelihood).
    /// </summary>
    public static double ScoreNode(
        PlanNode node,
        FusionSchemaDefinition schema)
    {
        var score = node.TotalCost;

        if (!node.Backlog.IsEmpty)
        {
            // To improve ranking without re-scoring the entire backlog on every enqueue,
            // we only apply a context-aware tweak (spillover / inline likelihood) to the
            // next item about to be processed.
            score += node.Backlog.Peek() switch
            {
                // Spillover: how many fields in this selection set can't be served by
                // the target schema and will need additional operations on other schemas.
                OperationWorkItem wi
                    => EstimateSpillover(wi.SelectionSet, node.SchemaName, schema),

                // Inline likelihood: if a requirement can likely be folded into an
                // existing step we lower its cost; otherwise we charge the cost of a full operation.
                FieldRequirementWorkItem { Lookup: null } wi
                    => EstimateInlineCost(wi, node),

                _ => 0.0
            };
        }

        return score;
    }

    private static double EstimateSpillover(
        SelectionSet selectionSet,
        string targetSchema,
        FusionSchemaDefinition schema)
    {
        if (string.IsNullOrEmpty(targetSchema)
            || targetSchema.Equals(PlanNode.UnresolvedSchemaName, StringComparison.Ordinal))
        {
            return 0.0;
        }

        var spilloverSchemas = new HashSet<string>(StringComparer.Ordinal);

        // We walks the selection set and collect the distinct set of schemas that the target
        // schema cannot serve, plus a marker if any field has requirements on the target schema.
        CollectSpilloverSchemas(
            schema,
            selectionSet.Type,
            selectionSet.Selections,
            targetSchema,
            spilloverSchemas);

        // The count of the spilloverSchemas set drives the spillover cost estimate.
        return spilloverSchemas.Count * OperationStepCost;
    }

    private static void CollectSpilloverSchemas(
        FusionSchemaDefinition schema,
        ITypeDefinition type,
        IReadOnlyList<ISelectionNode> selections,
        string targetSchema,
        HashSet<string> spilloverSchemas)
    {
        if (type is not FusionComplexTypeDefinition complexType)
        {
            return;
        }

        foreach (var selection in selections)
        {
            switch (selection)
            {
                case FieldNode fieldNode:
                    if (fieldNode.Name.Value.Equals(IntrospectionFieldNames.TypeName, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var field = complexType.Fields.GetField(fieldNode.Name.Value, allowInaccessibleFields: true);

                    if (!schema.TryGetFieldResolution(complexType, field.Name, out var fieldResolution))
                    {
                        continue;
                    }

                    // Field can't be served by the target schema — collect all alternative schemas.
                    if (!fieldResolution.ContainsSchema(targetSchema))
                    {
                        foreach (var schemaName in fieldResolution.Schemas)
                        {
                            spilloverSchemas.Add(schemaName);
                        }
                    }
                    // Field is on the target schema but has requirements — count that as
                    // one extra operation since a requirement lookup will be needed.
                    else if (fieldResolution.HasRequirements(targetSchema))
                    {
                        spilloverSchemas.Add(RequirementSpilloverMarker);
                    }

                    if (fieldNode.SelectionSet is not null)
                    {
                        CollectSpilloverSchemas(
                            schema,
                            field.Type.AsTypeDefinition(),
                            fieldNode.SelectionSet.Selections,
                            targetSchema,
                            spilloverSchemas);
                    }

                    break;

                case InlineFragmentNode inlineFragmentNode:
                    var typeCondition = type;

                    if (inlineFragmentNode.TypeCondition is not null)
                    {
                        typeCondition = schema.Types.GetType(
                            inlineFragmentNode.TypeCondition.Name.Value,
                            allowInaccessibleFields: true);
                    }

                    CollectSpilloverSchemas(
                        schema,
                        typeCondition,
                        inlineFragmentNode.SelectionSet.Selections,
                        targetSchema,
                        spilloverSchemas);

                    break;
            }
        }
    }

    private static double EstimateInlineCost(
        FieldRequirementWorkItem workItem,
        PlanNode current)
    {
        var selectionSetId = workItem.Selection.SelectionSetId;
        var consumerStepId = workItem.Consumer is StepConsumer stepConsumer ? stepConsumer.StepId : -1;

        for (var i = 0; i < current.Steps.Count; i++)
        {
            if (current.Steps[i] is OperationPlanStep step
                && step.SelectionSets.Contains(selectionSetId)
                && step.Id != consumerStepId)
            {
                return 0.0;
            }
        }

        return OperationStepCost - InlineLikelyCost;
    }

    /// <summary>
    /// Adds a work item's estimated cost and projected depth to the backlog cost tracking.
    /// </summary>
    public static BacklogCost AddWorkItemCost(
        BacklogCost backlogCost,
        WorkItem workItem,
        LookupOperationBoundCache? lookupBounds)
    {
        var minimumCost = backlogCost.MinimumCost + EstimateMinimumCost(workItem);
        var minimumOperationCount = backlogCost.MinimumOperationCount
            + CountRequiredOperations(workItem, lookupBounds);
        var isBoundLookup = IsBoundLookup(workItem);
        var boundLookupCount = backlogCost.BoundLookupCount + (isBoundLookup ? 1 : 0);
        var dependentBoundLookupCount = backlogCost.DependentBoundLookupCount
            + (isBoundLookup && !workItem.Dependents.IsEmpty ? 1 : 0);
        var maxProjectedDepth = backlogCost.MaxProjectedDepth;
        var projectedOpsPerLevel = backlogCost.ProjectedOpsPerLevel;

        if (TryGetProjectedOperationDepth(workItem, out var projectedDepth))
        {
            var current = projectedOpsPerLevel.GetValueOrDefault(projectedDepth, 0);
            projectedOpsPerLevel = projectedOpsPerLevel.SetItem(projectedDepth, current + 1);

            if (projectedDepth > maxProjectedDepth)
            {
                maxProjectedDepth = projectedDepth;
            }
        }

        return new BacklogCost(
            minimumCost,
            minimumOperationCount,
            maxProjectedDepth,
            projectedOpsPerLevel,
            boundLookupCount,
            dependentBoundLookupCount);
    }

    /// <summary>
    /// Subtracts a work item's estimated cost and projected depth from the backlog cost tracking.
    /// </summary>
    public static BacklogCost RemoveWorkItemCost(
        BacklogCost backlogCost,
        WorkItem workItem,
        LookupOperationBoundCache? lookupBounds)
    {
        var minimumCost = Math.Max(0.0, backlogCost.MinimumCost - EstimateMinimumCost(workItem));
        var minimumOperationCount = backlogCost.MinimumOperationCount
            - CountRequiredOperations(workItem, lookupBounds);
        var isBoundLookup = IsBoundLookup(workItem);
        var boundLookupCount = backlogCost.BoundLookupCount - (isBoundLookup ? 1 : 0);
        var dependentBoundLookupCount = backlogCost.DependentBoundLookupCount
            - (isBoundLookup && !workItem.Dependents.IsEmpty ? 1 : 0);
        var maxProjectedDepth = backlogCost.MaxProjectedDepth;
        var projectedOpsPerLevel = backlogCost.ProjectedOpsPerLevel;

        if (TryGetProjectedOperationDepth(workItem, out var projectedDepth)
            && projectedOpsPerLevel.TryGetValue(projectedDepth, out var current))
        {
            if (current <= 1)
            {
                projectedOpsPerLevel = projectedOpsPerLevel.Remove(projectedDepth);

                if (projectedDepth == maxProjectedDepth)
                {
                    maxProjectedDepth = RecomputeMaxProjectedDepth(projectedOpsPerLevel);
                }
            }
            else
            {
                projectedOpsPerLevel = projectedOpsPerLevel.SetItem(projectedDepth, current - 1);
            }
        }

        return new BacklogCost(
            minimumCost,
            minimumOperationCount,
            maxProjectedDepth,
            projectedOpsPerLevel,
            boundLookupCount,
            dependentBoundLookupCount);
    }

    private static bool IsBoundLookup(WorkItem workItem)
        => workItem is OperationWorkItem { Kind: OperationWorkItemKind.Lookup, Lookup: not null }
            or FieldRequirementWorkItem { Lookup: not null };

    private static int CountRequiredOperations(WorkItem workItem, LookupOperationBoundCache? lookupBounds)
        => workItem switch
        {
            OperationWorkItem { Kind: OperationWorkItemKind.Lookup } wi when !wi.Dependents.IsEmpty
                => 0,
            OperationWorkItem { Kind: OperationWorkItemKind.Lookup or OperationWorkItemKind.Root } wi
                => lookupBounds?.GetMinimumOperationCount(wi.SelectionSet, includeNested: wi.Dependents.IsEmpty) ?? 1,
            NodeFieldWorkItem or NodeLookupWorkItem => 1,
            _ => 0
        };

    public static double EstimatePruneCost(PlanNode node)
    {
        if (node.Backlog.IsEmpty)
        {
            return node.PathCost;
        }

        var options = node.Options;
        if (options.DepthWeight < 0 || options.OperationWeight < 0 || options.ExcessFanoutWeight < 0)
        {
            return double.NegativeInfinity;
        }

        var backlogCost = node.Backlog.Cost;
        var pendingOperations = backlogCost.MinimumOperationCount;
        var depth = node.MaxDepth;

        if (pendingOperations > 0)
        {
            depth = Math.Max(depth, 1);
        }

        if (backlogCost.BoundLookupCount > 0)
        {
            depth = Math.Max(depth, 2);
        }

        if (backlogCost.DependentBoundLookupCount > 0)
        {
            depth = Math.Max(depth, 3);
        }

        var totalOperations = node.OperationStepCount + pendingOperations;
        var operationCost = totalOperations * options.OperationWeight;

        if (!options.UseDependencyDepth)
        {
            return (depth * options.DepthWeight)
                + operationCost
                + (node.ExcessFanout * options.ExcessFanoutWeight);
        }

        var threshold = options.FanoutPenaltyThreshold;
        var bestDepthAndFanoutCost = ComputeDepthAndFanoutCost(depth, totalOperations, threshold, options);

        if (threshold > 0 && totalOperations > depth * threshold)
        {
            var extraDepth = depth + 1;

            while (true)
            {
                var candidateCost = ComputeDepthAndFanoutCost(extraDepth, totalOperations, threshold, options);

                if (candidateCost < bestDepthAndFanoutCost)
                {
                    bestDepthAndFanoutCost = candidateCost;
                }

                if (totalOperations <= extraDepth * threshold)
                {
                    break;
                }

                extraDepth++;
            }
        }

        return bestDepthAndFanoutCost + operationCost;
    }

    private static double ComputeDepthAndFanoutCost(
        int depth,
        int totalOperations,
        int threshold,
        OperationPlannerOptions options)
    {
        var excessFanout = threshold > 0
            ? Math.Max(0, totalOperations - (depth * threshold))
            : totalOperations;

        return (depth * options.DepthWeight) + (excessFanout * options.ExcessFanoutWeight);
    }

    private static double EstimateMinimumCost(WorkItem workItem)
    {
        return workItem switch
        {
            OperationWorkItem => OperationStepCost,

            FieldRequirementWorkItem { Lookup: not null }
                => RequirementLookupCost,

            FieldRequirementWorkItem
                => InlineLikelyCost,

            NodeFieldWorkItem wi
                => OperationStepCost + (EstimateNodeBranches(wi.NodeField) * OperationStepCost),

            NodeLookupWorkItem
                => OperationStepCost,

            _ => 1.0
        };
    }

    // Counts the distinct type conditions (inline fragment branches)
    // in a node field's selection set.
    // Each branch typically needs its own operation for a different concrete type.
    private static int EstimateNodeBranches(NodeField nodeField)
    {
        if (nodeField.Field.SelectionSet is null)
        {
            return 0;
        }

        var typeConditions = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<SelectionSetNode>();
        stack.Push(nodeField.Field.SelectionSet);

        while (stack.TryPop(out var selectionSet))
        {
            foreach (var selection in selectionSet.Selections)
            {
                switch (selection)
                {
                    case InlineFragmentNode inlineFragmentNode:
                        if (inlineFragmentNode.TypeCondition is not null)
                        {
                            typeConditions.Add(inlineFragmentNode.TypeCondition.Name.Value);
                        }

                        stack.Push(inlineFragmentNode.SelectionSet);
                        break;

                    case FieldNode { SelectionSet: { } nestedSelectionSet }:
                        stack.Push(nestedSelectionSet);
                        break;
                }
            }
        }

        return typeConditions.Count;
    }

    private static bool TryGetProjectedOperationDepth(
        WorkItem workItem,
        out int projectedDepth)
    {
        switch (workItem)
        {
            case OperationWorkItem:
            case FieldRequirementWorkItem { Lookup: not null }:
            case NodeFieldWorkItem:
            case NodeLookupWorkItem:
                // These kinds all guarantee that at least one future operation step will exist.
                projectedDepth = workItem.EstimatedDepth;
                return true;

            default:
                // Inline field requirements can resolve without creating a new operation step.
                projectedDepth = 0;
                return false;
        }
    }

    private static int RecomputeMaxProjectedDepth(ImmutableDictionary<int, int> projectedOpsPerLevel)
    {
        var maxProjectedDepth = 0;

        foreach (var (depth, _) in projectedOpsPerLevel)
        {
            if (depth > maxProjectedDepth)
            {
                maxProjectedDepth = depth;
            }
        }

        return maxProjectedDepth;
    }

    /// <summary>
    /// Estimates the cost of completing all remaining backlog work by combining the minimum cost
    /// with penalties for additional depth and excess fan-out.
    /// </summary>
    public static double EstimateRemainingCost(
        OperationPlannerOptions options,
        int currentMaxDepth,
        ImmutableDictionary<int, int> currentOpsPerLevel,
        BacklogCost backlogCost)
    {
        // h(n) = minimum cost
        //      + additional depth penalty
        //      + additional excess fan-out penalty.
        //
        // We compare projected backlog fan-out against already materialized ops at each depth
        // so we only charge the additional excess this backlog can still force.
        var total = backlogCost.MinimumCost;

        if (backlogCost.MaxProjectedDepth > currentMaxDepth)
        {
            total += (backlogCost.MaxProjectedDepth - currentMaxDepth) * options.DepthWeight;
        }

        if (!backlogCost.ProjectedOpsPerLevel.IsEmpty)
        {
            var threshold = options.FanoutPenaltyThreshold;
            var projectedAdditionalExcessFanout = 0;

            foreach (var (depth, projectedOps) in backlogCost.ProjectedOpsPerLevel)
            {
                var currentOpsAtDepth = currentOpsPerLevel.GetValueOrDefault(depth, 0);
                var currentExcess = Math.Max(0, currentOpsAtDepth - threshold);
                var projectedExcess = Math.Max(0, currentOpsAtDepth + projectedOps - threshold);
                projectedAdditionalExcessFanout += projectedExcess - currentExcess;
            }

            if (projectedAdditionalExcessFanout > 0)
            {
                total += projectedAdditionalExcessFanout * options.ExcessFanoutWeight;
            }
        }

        return total;
    }
}
