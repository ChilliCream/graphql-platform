using System.Diagnostics;

namespace Foam;

/// <summary>
/// Selects a branch by evaluating a Boolean test.
/// </summary>
public sealed class ConditionalNode<TRoot, TResult> : PlanNode<TRoot, TResult>
{
    internal ConditionalNode(
        PlanNode<TRoot, bool> test,
        PlanNode<TRoot, TResult> ifTrue,
        PlanNode<TRoot, TResult> ifFalse,
        SourceLocation? location) : base(location)
    {
        ArgumentNullException.ThrowIfNull(test);
        ArgumentNullException.ThrowIfNull(ifTrue);
        ArgumentNullException.ThrowIfNull(ifFalse);

        Test = test;
        IfTrue = ifTrue;
        IfFalse = ifFalse;
    }

    /// <summary>
    /// The kind of this node.
    /// </summary>
    public override PlanNodeType NodeType => PlanNodeType.Conditional;

    internal override bool ComputeIsSynchronous()
        => Test.IsSynchronous && IfTrue.IsSynchronous && IfFalse.IsSynchronous;

    /// <summary>
    /// The test that selects this branch or handler.
    /// </summary>
    public PlanNode<TRoot, bool> Test { get; }

    /// <summary>
    /// The branch selected when the test succeeds.
    /// </summary>
    public PlanNode<TRoot, TResult> IfTrue { get; }

    /// <summary>
    /// The branch selected when the test is false.
    /// </summary>
    public PlanNode<TRoot, TResult> IfFalse { get; }

    /// <summary>
    /// Returns this instance if the supplied values are unchanged; otherwise returns a copy.
    /// </summary>
    public ConditionalNode<TRoot, TResult> Update(
        PlanNode<TRoot, bool> test,
        PlanNode<TRoot, TResult> ifTrue,
        PlanNode<TRoot, TResult> ifFalse)
        => ReferenceEquals(test, Test) && ReferenceEquals(ifTrue, IfTrue) && ReferenceEquals(ifFalse, IfFalse)
            ? this
            : new(test, ifTrue, ifFalse, Location);

    internal override PlanNode Accept(PlanVisitor visitor) => visitor.VisitConditional(this);

    [StackTraceHidden]
    internal override ValueTask<Result<TResult>> DispatchAsync(RootHolder<TRoot> root, Scope scope, StepContext context)
        => context.Runtime.ExecuteConditionalAsync(this, root, scope, context);
}
