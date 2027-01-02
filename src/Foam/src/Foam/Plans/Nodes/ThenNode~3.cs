using System.Diagnostics;

namespace Foam;

/// <summary>
/// Runs a continuation with the preceding successful result.
/// </summary>
public sealed class ThenNode<TRoot, TSource, TResult> : PlanNode<TRoot, TResult>
{
    internal ThenNode(
        PlanNode<TRoot, TSource> source,
        LambdaNode<TRoot, TSource, TResult> continuation,
        SourceLocation? location) : base(location)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(continuation);

        Source = source;
        Continuation = continuation;
    }

    /// <summary>
    /// The kind of this node.
    /// </summary>
    public override PlanNodeType NodeType => PlanNodeType.Then;

    internal override bool ComputeIsSynchronous() => Source.IsSynchronous && Continuation.IsSynchronous;

    /// <summary>
    /// The computation that runs first.
    /// </summary>
    public PlanNode<TRoot, TSource> Source { get; }

    /// <summary>
    /// The computation that receives the source result.
    /// </summary>
    public LambdaNode<TRoot, TSource, TResult> Continuation { get; }

    /// <summary>
    /// Returns this instance if the supplied values are unchanged; otherwise returns a copy.
    /// </summary>
    public ThenNode<TRoot, TSource, TResult> Update(
        PlanNode<TRoot, TSource> source,
        LambdaNode<TRoot, TSource, TResult> continuation)
        => ReferenceEquals(source, Source) && ReferenceEquals(continuation, Continuation)
            ? this
            : new(source, continuation, Location);

    internal override PlanNode Accept(PlanVisitor visitor) => visitor.VisitThen(this);

    [StackTraceHidden]
    internal override ValueTask<Result<TResult>> DispatchAsync(RootHolder<TRoot> root, Scope scope, StepContext context)
        => context.Runtime.ExecuteThenAsync(this, root, scope, context);
}
