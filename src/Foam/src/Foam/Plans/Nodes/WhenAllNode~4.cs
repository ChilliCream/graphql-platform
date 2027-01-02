using System.Diagnostics;

namespace Foam;

/// <summary>
/// Runs 3 branches concurrently and returns their values in written order.
/// </summary>
public sealed class WhenAllNode<TRoot, TFirst, TSecond, TThird> : PlanNode<TRoot, (TFirst, TSecond, TThird)>
{
    internal WhenAllNode(
        PlanNode<TRoot, TFirst> first,
        PlanNode<TRoot, TSecond> second,
        PlanNode<TRoot, TThird> third,
        SourceLocation? location) : base(location)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        ArgumentNullException.ThrowIfNull(third);

        First = first;
        Second = second;
        Third = third;
    }

    /// <inheritdoc />
    public override PlanNodeType NodeType => PlanNodeType.WhenAll;

    /// <summary>Gets the first branch.</summary>
    public PlanNode<TRoot, TFirst> First { get; }

    /// <summary>Gets the second branch.</summary>
    public PlanNode<TRoot, TSecond> Second { get; }

    /// <summary>Gets the third branch.</summary>
    public PlanNode<TRoot, TThird> Third { get; }

    /// <summary>Returns this node if all branches are unchanged; otherwise returns a copy.</summary>
    public WhenAllNode<TRoot, TFirst, TSecond, TThird> Update(
        PlanNode<TRoot, TFirst> first,
        PlanNode<TRoot, TSecond> second,
        PlanNode<TRoot, TThird> third)
        => ReferenceEquals(first, First) && ReferenceEquals(second, Second) && ReferenceEquals(third, Third)
            ? this
            : new(first, second, third, Location);

    internal override bool ComputeIsSynchronous() => false;

    internal override PlanNode Accept(PlanVisitor visitor) => visitor.VisitWhenAll(this);

    [StackTraceHidden]
    internal override ValueTask<Result<(TFirst, TSecond, TThird)>> DispatchAsync(
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => context.Runtime.ExecuteWhenAllAsync(this, root.Value, scope, context);
}
