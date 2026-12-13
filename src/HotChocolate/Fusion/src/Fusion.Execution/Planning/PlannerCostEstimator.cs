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

        return new BacklogCost(minimumCost, minimumOperationCount, maxProjectedDepth, projectedOpsPerLevel);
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

        return new BacklogCost(minimumCost, minimumOperationCount, maxProjectedDepth, projectedOpsPerLevel);
    }

    private static int CountRequiredOperations(WorkItem workItem, LookupOperationBoundCache? lookupBounds)
        => workItem switch
        {
            OperationWorkItem { Kind: OperationWorkItemKind.Lookup } wi
                => lookupBounds?.GetMinimumOperationCount(wi.SelectionSet) ?? 1,
            OperationWorkItem or NodeFieldWorkItem or NodeLookupWorkItem => 1,
            _ => 0
        };

    public static double EstimateKeptStepPruneCost(PlanNode node)
    {
        var options = node.Options;
        if (options.DepthWeight < 0 || options.OperationWeight < 0 || options.ExcessFanoutWeight < 0)
        {
            return double.NegativeInfinity;
        }

        // A root fetch with a data selection cannot become empty or key-only.
        // The build can merge operations on one schema, but never across schemas.
        var firstSchema = (string?)null;
        HashSet<string>? additionalSchemas = null;
        foreach (var step in node.Steps)
        {
            if (step is not OperationPlanStep { Lookup: null, SchemaName: { } schema, Target.IsRoot: true } root
                || !HasDataField(root.Definition.SelectionSet))
            {
                continue;
            }

            firstSchema ??= schema;
            if (!string.Equals(schema, firstSchema, StringComparison.Ordinal))
            {
                (additionalSchemas ??= new HashSet<string>(StringComparer.Ordinal)).Add(schema);
            }
        }

        // Pending lookups and the existing dependency chain may shrink during the build.
        return firstSchema is null
            ? 0
            : options.DepthWeight + (1 + (additionalSchemas?.Count ?? 0)) * options.OperationWeight;

        static bool HasDataField(SelectionSetNode selectionSet)
        {
            foreach (var selection in selectionSet.Selections)
            {
                if (selection switch
                    {
                        FieldNode { SelectionSet: { } nested } => HasDataField(nested),
                        FieldNode field => field.Name.Value != IntrospectionFieldNames.TypeName,
                        InlineFragmentNode fragment => HasDataField(fragment.SelectionSet),
                        _ => false
                    })
                {
                    return true;
                }
            }

            return false;
        }
    }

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

        var pendingOperations = node.Backlog.Cost.MinimumOperationCount;
        // A lookup can become a root fetch, so only the first level is guaranteed.
        var depth = pendingOperations > 0 ? Math.Max(node.MaxDepth, 1) : node.MaxDepth;
        // Existing operations can move to deeper levels and relieve excess fan-out.
        var excessFanout = options.UseDependencyDepth ? 0 : node.ExcessFanout;

        // Use the same arithmetic as PathCost to preserve equal-cost ties.
        return (depth * options.DepthWeight)
            + ((node.OperationStepCount + pendingOperations) * options.OperationWeight)
            + (excessFanout * options.ExcessFanoutWeight);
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
