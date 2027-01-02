using System.Diagnostics;

namespace Foam;

/// <summary>
/// Projects a successful result.
/// </summary>
public sealed class MapNode<TRoot, TSource, TResult> : PlanNode<TRoot, TResult>
{
    internal MapNode(
        PlanNode<TRoot, TSource> source,
        LambdaNode<TRoot, TSource, TResult> selector,
        SourceLocation? location) : base(location)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(selector);

        Source = source;
        Selector = selector;
    }

    /// <summary>
    /// The kind of this node.
    /// </summary>
    public override PlanNodeType NodeType => PlanNodeType.Map;

    internal override bool ComputeIsSynchronous() => Source.IsSynchronous && Selector.IsSynchronous;

    /// <summary>
    /// The computation that runs first.
    /// </summary>
    public PlanNode<TRoot, TSource> Source { get; }

    /// <summary>
    /// The projection applied to a successful result.
    /// </summary>
    public LambdaNode<TRoot, TSource, TResult> Selector { get; }

    /// <summary>
    /// Returns this instance if the supplied values are unchanged; otherwise returns a copy.
    /// </summary>
    public MapNode<TRoot, TSource, TResult> Update(
        PlanNode<TRoot, TSource> source,
        LambdaNode<TRoot, TSource, TResult> selector)
        => ReferenceEquals(source, Source) && ReferenceEquals(selector, Selector)
            ? this
            : new(source, selector, Location);

    internal override PlanNode Accept(PlanVisitor visitor) => visitor.VisitMap(this);

    [StackTraceHidden]
    internal override ValueTask<Result<TResult>> DispatchAsync(RootHolder<TRoot> root, Scope scope, StepContext context)
        => context.Runtime.ExecuteMapAsync(this, root, scope, context);
}
