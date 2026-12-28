using System.Collections.Frozen;
using System.Collections.Immutable;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Types.Directives;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Planning;

/// <summary>
/// A plan node represents one possible planning step to create a plan for an operation.
/// The <see cref="Backlog"/> represents the pieces of work that are still to be planned
/// to have a complete execution plan for the <see cref="OperationDefinition"/>.
/// </summary>
internal sealed record PlanNode
{
    /// <summary>
    /// Placeholder value for <see cref="SchemaName"/> when no schema has been resolved yet.
    /// </summary>
    public const string UnresolvedSchemaName = "None";
    /// <summary>
    /// The original operation definitions that is being planned.
    /// </summary>
    public required OperationDefinitionNode OperationDefinition { get; init; }

    /// <summary>
    /// Represents the internal operation definition that includes requirement data
    /// and is used to build requirements variables and the result tree.
    /// </summary>
    public required OperationDefinitionNode InternalOperationDefinition { get; init; }

    /// <summary>
    /// Gets the first 8 characters of the hash of the original operation document.
    /// </summary>
    public required string ShortHash { get; init; }

    /// <summary>
    /// The source schema against which the next <see cref="WorkItem"/> is planned.
    /// </summary>
    public required string SchemaName { get; init; }

    /// <summary>
    /// Planner cost options used by this node.
    /// </summary>
    public required OperationPlannerOptions Options { get; init; }

    /// <summary>
    /// The index of the selection set.
    /// </summary>
    public required ISelectionSetIndex SelectionSetIndex
    {
        get;
        init
        {
            if (value is SelectionSetIndexBuilder builder)
            {
                field = builder.Build();
            }
            else
            {
                field = value;
            }
        }
    }

    public required Backlog Backlog { get; init; }

    /// <summary>
    /// The steering estimate for all work currently in <see cref="Backlog"/>.
    /// This includes operation, remaining-depth, and projected excess-fanout components.
    /// It is updated incrementally by planner transitions.
    /// </summary>
    public double RemainingCost { get; init; }

    public ImmutableList<PlanStep> Steps { get; init; } = [];

    /// <summary>
    /// The number of <see cref="OperationPlanStep"/> instances in <see cref="Steps"/>.
    /// This is updated incrementally by planner transitions.
    /// </summary>
    public int OperationStepCount { get; init; }

    /// <summary>
    /// Maximum operation depth seen so far for this node.
    /// </summary>
    public int MaxDepth { get; init; }

    /// <summary>
    /// Cumulative excess fan-out across all depth levels.
    /// </summary>
    public int ExcessFanout { get; init; }

    /// <summary>
    /// Number of operation steps per depth level.
    /// </summary>
    public ImmutableDictionary<int, int> OpsPerLevel { get; init; } = [];

    /// <summary>
    /// Depth lookup for operation step IDs.
    /// </summary>
    public ImmutableDictionary<int, int> OperationStepDepths { get; init; } = [];

    public uint LastRequirementId { get; init; }

    /// <summary>
    /// The requirement IDs that the operation's variable names use.
    /// </summary>
    public required FrozenSet<uint> ReservedRequirementIds { get; init; }

    /// <summary>
    /// The operation-level registry that assigns a stable internal alias to each distinct
    /// requirement-field identity, so identical requirements from any requiring field share
    /// one alias while requirements differing by arguments receive distinct aliases.
    /// </summary>
    public OperationPlanner.RequirementAliasRegistry RequirementAliases { get; init; }
        = OperationPlanner.RequirementAliasRegistry.Empty;

    public EventStreamDirective? EventStreamDirective { get; init; }

    /// <summary>
    /// The path of the <c>@defer</c> anchor this node plans an incremental plan for, or null
    /// if the node plans a main operation.
    /// </summary>
    public SelectionPath? DeferAnchorPath { get; init; }

    /// <summary>
    /// Whether an incremental plan of the request starts below the operation root. The value is the
    /// same for the main operation and for each of its incremental plans.
    /// </summary>
    public bool HasDeferredFragments { get; init; }

    /// <summary>
    /// <c>true</c> if this node belongs to an incremental plan of an operation that has more than one incremental plan.
    /// </summary>
    public bool HasMultipleIncrementalPlans { get; init; }

    public double PathCost
        => (MaxDepth * Options.DepthWeight)
            + (OperationStepCount * Options.OperationWeight)
            + (ExcessFanout * Options.ExcessFanoutWeight);

    public double ResolutionCost { get; init; }

    public double TotalCost => PathCost + RemainingCost + ResolutionCost;

    /// <summary>
    /// The cost estimate compared with the best complete plan during pruning.
    /// </summary>
    public double BestCaseCost
        => Options.PruneOnPathCostOnly
            ? PathCost
            : Options.UseExactPruneBound
                ? PlannerCostEstimator.EstimatePruneCost(this)
                : PathCost + RemainingCost;

    public string CreateOperationName(int stepId)
    {
        var shortHash = OperationShortHash.ToNameSafe(ShortHash);

        if (OperationDefinition.Name is null)
        {
            return $"Op_{shortHash}_{stepId}";
        }

        return $"{OperationDefinition.Name.Value}_{shortHash}_{stepId}";
    }

    /// <summary>
    /// Gets the operation steps that cover the selection set and have a source schema,
    /// together with their index in <see cref="Steps"/> and their schema name.
    /// </summary>
    public IEnumerable<(OperationPlanStep Step, int Index, string SchemaName)> GetCandidateSteps(
        uint selectionSetId)
    {
        for (var i = 0; i < Steps.Count; i++)
        {
            if (Steps[i] is OperationPlanStep step
                && step.SelectionSets.Contains(selectionSetId)
                && !string.IsNullOrEmpty(step.SchemaName))
            {
                yield return (step, i, step.SchemaName);
            }
        }
    }

    /// <summary>
    /// Gets the names of the source schemas of the candidate steps for the selection set.
    /// </summary>
    internal ImmutableHashSet<string> GetCandidateSchemas(uint selectionSetId)
    {
        var schemaNames = ImmutableHashSet.CreateBuilder<string>();

        foreach (var (_, _, schema) in GetCandidateSteps(selectionSetId))
        {
            schemaNames.Add(schema);
        }

        return schemaNames.ToImmutable();
    }

    /// <summary>
    /// Gets the first requirement ID after <paramref name="requirementId"/> that is not in
    /// <see cref="ReservedRequirementIds"/>.
    /// </summary>
    public uint GetNextRequirementId(uint requirementId)
    {
        do
        {
            requirementId++;
        }
        while (ReservedRequirementIds.Contains(requirementId));

        return requirementId;
    }
}
