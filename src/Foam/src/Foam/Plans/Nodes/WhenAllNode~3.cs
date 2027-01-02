using System.Diagnostics;

namespace Foam;

/// <summary>
/// Runs 2 branches concurrently and returns their values in written order.
/// </summary>
public sealed class WhenAllNode<TRoot, TFirst, TSecond> : PlanNode<TRoot, (TFirst, TSecond)>
{
    internal WhenAllNode(PlanNode<TRoot, TFirst> first, PlanNode<TRoot, TSecond> second, SourceLocation? location)
        : base(location)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);

        First = first;
        Second = second;
    }

    /// <inheritdoc />
    public override PlanNodeType NodeType => PlanNodeType.WhenAll;

    /// <summary>Gets the first branch.</summary>
    public PlanNode<TRoot, TFirst> First { get; }

    /// <summary>Gets the second branch.</summary>
    public PlanNode<TRoot, TSecond> Second { get; }

    /// <summary>Returns this node if all branches are unchanged; otherwise returns a copy.</summary>
    public WhenAllNode<TRoot, TFirst, TSecond> Update(PlanNode<TRoot, TFirst> first, PlanNode<TRoot, TSecond> second)
        => ReferenceEquals(first, First) && ReferenceEquals(second, Second) ? this : new(first, second, Location);

    internal override bool ComputeIsSynchronous() => false;

    internal override PlanNode Accept(PlanVisitor visitor) => visitor.VisitWhenAll(this);

    [StackTraceHidden]
    internal override ValueTask<Result<(TFirst, TSecond)>> DispatchAsync(
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => context.Runtime.ExecuteWhenAllAsync(this, root.Value, scope, context);
}
