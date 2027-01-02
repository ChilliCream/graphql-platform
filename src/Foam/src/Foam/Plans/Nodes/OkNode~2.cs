using System.Collections.Immutable;
using System.Diagnostics;

namespace Foam;

/// <summary>
/// Produces a successful result.
/// </summary>
public sealed class OkNode<TRoot, TResult> : PlanNode<TRoot, TResult>
{
    internal OkNode(TResult value, SourceLocation? location) : base(location) => Value = value;

    internal OkNode(PlanNode<TRoot, TResult> expression, SourceLocation? location) : base(location)
    {
        ArgumentNullException.ThrowIfNull(expression);

        Expression = expression;
    }

    internal OkNode(
        ScopeFunction<TRoot, TResult> compute,
        ImmutableArray<ParameterNode> parametersRead,
        SourceLocation? location) : base(location)
    {
        ArgumentNullException.ThrowIfNull(compute);
        ThrowHelper.ValidateItems(parametersRead, nameof(parametersRead), this);

        Compute = compute;
        ParametersRead = parametersRead;
    }

    /// <summary>
    /// The function that computes the successful value, when present.
    /// </summary>
    public ScopeFunction<TRoot, TResult>? Compute { get; }

    /// <summary>
    /// The kind of this node.
    /// </summary>
    public override PlanNodeType NodeType => PlanNodeType.Ok;

    /// <summary>
    /// The variables read directly by the compute function, if there is one.
    /// </summary>
    public ImmutableArray<ParameterNode> ParametersRead { get; } = [];

    internal override bool ComputeIsSynchronous() => Expression?.IsSynchronous ?? true;

    /// <summary>
    /// The value represented by this member.
    /// </summary>
    public TResult? Value { get; }

    /// <summary>
    /// The child expression supplying the value, when present.
    /// </summary>
    public PlanNode<TRoot, TResult>? Expression { get; }

    /// <summary>
    /// Returns this instance if the supplied values are unchanged; otherwise returns a copy.
    /// </summary>
    public OkNode<TRoot, TResult> Update(PlanNode<TRoot, TResult>? expression)
        => ReferenceEquals(expression, Expression) ? this
        : expression is null ? throw ThrowHelper.MissingExpression(this) : new(expression, Location);

    internal override PlanNode Accept(PlanVisitor visitor) => visitor.VisitOk(this);

    [StackTraceHidden]
    internal override ValueTask<Result<TResult>> DispatchAsync(RootHolder<TRoot> root, Scope scope, StepContext context)
        => Compute is { } compute
            ? new(Flow.Ok(compute(ref root.Value, scope)))
            : context.Runtime.ExecuteOkAsync(this, root, scope, context);
}
