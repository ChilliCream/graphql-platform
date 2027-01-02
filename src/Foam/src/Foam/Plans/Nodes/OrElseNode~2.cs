using System.Diagnostics;

namespace Foam;

/// <summary>
/// Runs a handler with the failure of a failed source.
/// </summary>
public sealed class OrElseNode<TRoot, TResult> : PlanNode<TRoot, TResult>
{
    internal OrElseNode(
        PlanNode<TRoot, TResult> source,
        LambdaNode<TRoot, Failure, TResult> handler,
        SourceLocation? location) : base(location)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(handler);

        Source = source;
        Handler = handler;
    }

    /// <summary>
    /// The kind of this node.
    /// </summary>
    public override PlanNodeType NodeType => PlanNodeType.OrElse;

    internal override bool ComputeIsSynchronous() => Source.IsSynchronous && Handler.Body.IsSynchronous;

    /// <summary>
    /// The computation that runs first.
    /// </summary>
    public PlanNode<TRoot, TResult> Source { get; }

    /// <summary>
    /// The lambda that receives the failure of the source.
    /// </summary>
    public LambdaNode<TRoot, Failure, TResult> Handler { get; }

    /// <summary>
    /// Returns this instance if the supplied values are unchanged; otherwise returns a copy.
    /// </summary>
    public OrElseNode<TRoot, TResult> Update(
        PlanNode<TRoot, TResult> source,
        LambdaNode<TRoot, Failure, TResult> handler)
        => ReferenceEquals(source, Source) && ReferenceEquals(handler, Handler) ? this : new(source, handler, Location);

    internal override PlanNode Accept(PlanVisitor visitor) => visitor.VisitOrElse(this);

    [StackTraceHidden]
    internal override ValueTask<Result<TResult>> DispatchAsync(RootHolder<TRoot> root, Scope scope, StepContext context)
        => context.Runtime.ExecuteOrElseAsync(this, root, scope, context);
}
