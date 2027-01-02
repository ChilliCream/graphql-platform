using System.Collections.Immutable;
using System.Diagnostics;

namespace Foam;

/// <summary>
/// Runs a body for each item with overlapping execution and collects the results in source order.
/// </summary>
public sealed class ParallelForEachNode<TRoot, TItem, TResult> : PlanNode<TRoot, ImmutableArray<TResult>>
{
    internal ParallelForEachNode(
        PlanNode<TRoot, IEnumerable<TItem>> source,
        LambdaNode<TRoot, TItem, TResult> body,
        PlanNode<TRoot, int> maxDegreeOfParallelism,
        bool collectResults,
        SourceLocation? location) : base(location)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(maxDegreeOfParallelism);

        Source = source;
        Body = body;
        MaxDegreeOfParallelism = maxDegreeOfParallelism;
        CollectResults = collectResults;
    }

    /// <summary>
    /// The kind of this node.
    /// </summary>
    public override PlanNodeType NodeType => PlanNodeType.ParallelForEach;

    /// <summary>
    /// The operation that supplies the items.
    /// </summary>
    public PlanNode<TRoot, IEnumerable<TItem>> Source { get; }

    /// <summary>
    /// The plan fragment executed for each item.
    /// </summary>
    public LambdaNode<TRoot, TItem, TResult> Body { get; }

    /// <summary>
    /// The operation that supplies the most items that run at once; -1 means
    /// <see cref="Environment.ProcessorCount"/>.
    /// </summary>
    public PlanNode<TRoot, int> MaxDegreeOfParallelism { get; }

    /// <summary>
    /// Whether the node keeps the results of the items. If not, its value is an empty array.
    /// </summary>
    public bool CollectResults { get; }

    /// <summary>
    /// Returns this instance if the supplied values are unchanged; otherwise returns a copy.
    /// </summary>
    public ParallelForEachNode<TRoot, TItem, TResult> Update(
        PlanNode<TRoot, IEnumerable<TItem>> source,
        LambdaNode<TRoot, TItem, TResult> body,
        PlanNode<TRoot, int> maxDegreeOfParallelism)
        => ReferenceEquals(source, Source)
        && ReferenceEquals(body, Body)
        && ReferenceEquals(maxDegreeOfParallelism, MaxDegreeOfParallelism)
            ? this
            : new(source, body, maxDegreeOfParallelism, CollectResults, Location);

    internal override bool ComputeIsSynchronous() => false;

    internal override PlanNode Accept(PlanVisitor visitor) => visitor.VisitParallelForEach(this);

    [StackTraceHidden]
    internal override ValueTask<Result<ImmutableArray<TResult>>> DispatchAsync(
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => context.Runtime.ExecuteParallelForEachAsync(this, root, scope, context);
}
