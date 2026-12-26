using System.Diagnostics;

namespace Foam;

/// <summary>
/// Runs 4 branches concurrently and returns their values in written order.
/// </summary>
public sealed class WhenAllNode<TRoot, TFirst, TSecond, TThird, TFourth>
    : PlanNode<TRoot, (TFirst, TSecond, TThird, TFourth)>
{
    internal WhenAllNode(
        PlanNode<TRoot, TFirst> first,
        PlanNode<TRoot, TSecond> second,
        PlanNode<TRoot, TThird> third,
        PlanNode<TRoot, TFourth> fourth,
        SourceLocation? location) : base(location)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        ArgumentNullException.ThrowIfNull(third);
        ArgumentNullException.ThrowIfNull(fourth);

        First = first;
        Second = second;
        Third = third;
        Fourth = fourth;
    }

    /// <inheritdoc />
    public override PlanNodeType NodeType => PlanNodeType.WhenAll;

    /// <summary>Gets the first branch.</summary>
    public PlanNode<TRoot, TFirst> First { get; }

    /// <summary>Gets the second branch.</summary>
    public PlanNode<TRoot, TSecond> Second { get; }

    /// <summary>Gets the third branch.</summary>
    public PlanNode<TRoot, TThird> Third { get; }

    /// <summary>Gets the fourth branch.</summary>
    public PlanNode<TRoot, TFourth> Fourth { get; }

    /// <summary>Returns this node if all branches are unchanged; otherwise returns a copy.</summary>
    public WhenAllNode<TRoot, TFirst, TSecond, TThird, TFourth> Update(
        PlanNode<TRoot, TFirst> first,
        PlanNode<TRoot, TSecond> second,
        PlanNode<TRoot, TThird> third,
        PlanNode<TRoot, TFourth> fourth)
        => ReferenceEquals(first, First)
        && ReferenceEquals(second, Second)
        && ReferenceEquals(third, Third)
        && ReferenceEquals(fourth, Fourth)
            ? this
            : new(first, second, third, fourth, Location);

    internal override bool ComputeIsSynchronous() => false;

    internal override PlanNode Accept(PlanVisitor visitor) => visitor.VisitWhenAll(this);

    [StackTraceHidden]
    internal override ValueTask<Result<(TFirst, TSecond, TThird, TFourth)>> DispatchAsync(
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => context.Runtime.ExecuteWhenAllAsync(this, root.Value, scope, context);
}
