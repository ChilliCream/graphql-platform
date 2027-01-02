using System.Diagnostics;

namespace Foam;

/// <summary>
/// Runs a cleanup operation after the body.
/// </summary>
public sealed class FinallyNode<TRoot, TResult> : PlanNode<TRoot, TResult>
{
    internal FinallyNode(PlanNode<TRoot, TResult> body, PlanNode<TRoot, Unit> cleanup, SourceLocation? location)
        : base(location)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(cleanup);

        Body = body;
        Cleanup = cleanup;
    }

    /// <summary>
    /// The kind of this node.
    /// </summary>
    public override PlanNodeType NodeType => PlanNodeType.Finally;

    internal override bool ComputeIsSynchronous() => Body.IsSynchronous && Cleanup.IsSynchronous;

    /// <summary>
    /// The plan fragment executed by this node.
    /// </summary>
    public PlanNode<TRoot, TResult> Body { get; }

    /// <summary>
    /// The operation executed when the body exits.
    /// </summary>
    public PlanNode<TRoot, Unit> Cleanup { get; }

    /// <summary>
    /// Returns this instance if the supplied values are unchanged; otherwise returns a copy.
    /// </summary>
    public FinallyNode<TRoot, TResult> Update(PlanNode<TRoot, TResult> body, PlanNode<TRoot, Unit> cleanup)
        => ReferenceEquals(body, Body) && ReferenceEquals(cleanup, Cleanup) ? this : new(body, cleanup, Location);

    internal override PlanNode Accept(PlanVisitor visitor) => visitor.VisitFinally(this);

    [StackTraceHidden]
    internal override ValueTask<Result<TResult>> DispatchAsync(RootHolder<TRoot> root, Scope scope, StepContext context)
        => context.Runtime.ExecuteFinallyAsync(this, root, scope, context);
}
