using System.Diagnostics;

namespace Foam;

/// <summary>
/// Acquires a resource and releases it after the body.
/// </summary>
public sealed class UsingNode<TRoot, TResource, TResult> : PlanNode<TRoot, TResult>
{
    internal UsingNode(
        PlanNode<TRoot, TResource> acquire,
        LambdaNode<TRoot, TResource, TResult> body,
        LambdaNode<TRoot, TResource, Unit> release,
        SourceLocation? location) : base(location)
    {
        ArgumentNullException.ThrowIfNull(acquire);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(release);

        Acquire = acquire;
        Body = body;
        Release = release;
    }

    /// <summary>
    /// The kind of this node.
    /// </summary>
    public override PlanNodeType NodeType => PlanNodeType.Using;

    internal override bool ComputeIsSynchronous()
        => Acquire.IsSynchronous && Body.IsSynchronous && Release.IsSynchronous;

    /// <summary>
    /// The operation that acquires the resource.
    /// </summary>
    public PlanNode<TRoot, TResource> Acquire { get; }

    /// <summary>
    /// The plan fragment executed by this node.
    /// </summary>
    public LambdaNode<TRoot, TResource, TResult> Body { get; }

    /// <summary>
    /// The operation that releases the resource.
    /// </summary>
    public LambdaNode<TRoot, TResource, Unit> Release { get; }

    /// <summary>
    /// Returns this instance if the supplied values are unchanged; otherwise returns a copy.
    /// </summary>
    public UsingNode<TRoot, TResource, TResult> Update(
        PlanNode<TRoot, TResource> acquire,
        LambdaNode<TRoot, TResource, TResult> body,
        LambdaNode<TRoot, TResource, Unit> release)
        => ReferenceEquals(acquire, Acquire) && ReferenceEquals(body, Body) && ReferenceEquals(release, Release)
            ? this
            : new(acquire, body, release, Location);

    internal override PlanNode Accept(PlanVisitor visitor) => visitor.VisitUsing(this);

    [StackTraceHidden]
    internal override ValueTask<Result<TResult>> DispatchAsync(RootHolder<TRoot> root, Scope scope, StepContext context)
        => context.Runtime.ExecuteUsingAsync(this, root, scope, context);
}
