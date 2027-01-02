using System.Collections.Immutable;
using System.Diagnostics;

namespace Foam;

/// <summary>
/// Runs a body for each item in source order and collects the results.
/// </summary>
public sealed class ForEachNode<TRoot, TItem, TResult> : PlanNode<TRoot, ImmutableArray<TResult>>
{
    internal ForEachNode(
        PlanNode<TRoot, IEnumerable<TItem>> source,
        LambdaNode<TRoot, TItem, TResult> body,
        SourceLocation? location,
        bool collectResults = true) : base(location)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(body);

        Source = source;
        Body = body;
        CollectResults = collectResults;
    }

    internal bool CollectResults { get; }

    /// <summary>
    /// The kind of this node.
    /// </summary>
    public override PlanNodeType NodeType => PlanNodeType.ForEach;

    internal override bool ComputeIsSynchronous() => Source.IsSynchronous && Body.IsSynchronous;

    /// <summary>
    /// The operation that supplies the items.
    /// </summary>
    public PlanNode<TRoot, IEnumerable<TItem>> Source { get; }

    /// <summary>
    /// The plan fragment executed for each item.
    /// </summary>
    public LambdaNode<TRoot, TItem, TResult> Body { get; }

    /// <summary>
    /// Returns this instance if the supplied values are unchanged; otherwise returns a copy.
    /// </summary>
    public ForEachNode<TRoot, TItem, TResult> Update(
        PlanNode<TRoot, IEnumerable<TItem>> source,
        LambdaNode<TRoot, TItem, TResult> body)
        => ReferenceEquals(source, Source) && ReferenceEquals(body, Body)
            ? this
            : new(source, body, Location, CollectResults);

    internal override PlanNode Accept(PlanVisitor visitor) => visitor.VisitForEach(this);

    [StackTraceHidden]
    internal override ValueTask<Result<ImmutableArray<TResult>>> DispatchAsync(
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => context.Runtime.ExecuteForEachAsync(this, root, scope, context);
}
