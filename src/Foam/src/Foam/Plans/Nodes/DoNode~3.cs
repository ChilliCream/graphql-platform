using System.Diagnostics;

namespace Foam;

/// <summary>
/// Runs an action after success and retains the original value.
/// </summary>
public sealed class DoNode<TRoot, TSource, TAction> : PlanNode<TRoot, TSource>
{
    internal DoNode(
        PlanNode<TRoot, TSource> source,
        LambdaNode<TRoot, TSource, TAction> action,
        SourceLocation? location) : base(location)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(action);

        Source = source;
        Action = action;
    }

    /// <summary>
    /// The kind of this node.
    /// </summary>
    public override PlanNodeType NodeType => PlanNodeType.Do;

    internal override bool ComputeIsSynchronous() => Source.IsSynchronous && Action.IsSynchronous;

    /// <summary>
    /// The computation that runs first.
    /// </summary>
    public PlanNode<TRoot, TSource> Source { get; }

    /// <summary>
    /// The operation that runs after a successful source.
    /// </summary>
    public LambdaNode<TRoot, TSource, TAction> Action { get; }

    /// <summary>
    /// Returns this instance if the supplied values are unchanged; otherwise returns a copy.
    /// </summary>
    public DoNode<TRoot, TSource, TAction> Update(
        PlanNode<TRoot, TSource> source,
        LambdaNode<TRoot, TSource, TAction> action)
        => ReferenceEquals(source, Source) && ReferenceEquals(action, Action) ? this : new(source, action, Location);

    internal override PlanNode Accept(PlanVisitor visitor) => visitor.VisitDo(this);

    [StackTraceHidden]
    internal override ValueTask<Result<TSource>> DispatchAsync(RootHolder<TRoot> root, Scope scope, StepContext context)
        => context.Runtime.ExecuteDoAsync(this, root, scope, context);
}
