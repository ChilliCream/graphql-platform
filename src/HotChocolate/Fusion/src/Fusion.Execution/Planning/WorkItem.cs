using System.Collections.Immutable;

namespace HotChocolate.Fusion.Planning;

internal abstract record WorkItem
{
    public SourceSchemaNodePlanningPolicy? SourceSchemaNodePolicy { get; init; }

    public ImmutableHashSet<int> Dependents { get; init; } = [];

    /// <summary>
    /// The projected depth of the operation step supplying the lookup key.
    /// </summary>
    public int ParentDepth { get; init; }

    public int? KeyProviderStepId { get; init; }

    /// <summary>
    /// Estimated depth of the operation step this work item will create.
    /// </summary>
    public virtual int EstimatedDepth => ParentDepth + 1;

    public virtual double Cost => 1;
}
