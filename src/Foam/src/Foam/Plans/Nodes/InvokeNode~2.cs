using System.Diagnostics;

namespace Foam;

/// <summary>
/// Supplies a wrapper with a deferred entry into a visible subtree.
/// </summary>
public sealed class InvokeNode<TRoot, TResult> : PlanNode<TRoot, IStep<TResult>>
{
    internal InvokeNode(PlanNode<TRoot, TResult> child, SourceLocation? location) : base(location)
    {
        ArgumentNullException.ThrowIfNull(child);

        Child = child;
    }

    /// <summary>
    /// The kind of this node.
    /// </summary>
    public override PlanNodeType NodeType => PlanNodeType.Invoke;

    // The opaque IStep boundary has no synchronous execution contract.
    internal override bool ComputeIsSynchronous() => false;

    /// <summary>
    /// The child plan presented to the wrapper.
    /// </summary>
    public PlanNode<TRoot, TResult> Child { get; }

    /// <summary>
    /// Returns this instance if the supplied values are unchanged; otherwise returns a copy.
    /// </summary>
    public InvokeNode<TRoot, TResult> Update(PlanNode<TRoot, TResult> child)
        => ReferenceEquals(child, Child) ? this : new(child, Location);

    internal override PlanNode Accept(PlanVisitor visitor) => visitor.VisitInvoke(this);

    [StackTraceHidden]
    internal override ValueTask<Result<IStep<TResult>>> DispatchAsync(
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => new(Flow.Ok<IStep<TResult>>(new InvokedChild<TRoot, TResult>(Child, root, scope)));
}
