using System.Collections.Immutable;
using System.Diagnostics;

namespace Foam;

/// <summary>
/// Selects a case by comparing its test value.
/// </summary>
public sealed class SwitchNode<TRoot, TTest, TResult> : PlanNode<TRoot, TResult>
{
    internal SwitchNode(
        PlanNode<TRoot, TTest> value,
        ImmutableArray<SwitchCase<TRoot, TTest, TResult>> cases,
        PlanNode<TRoot, TResult> defaultBody,
        Func<TTest, TTest, bool> comparison,
        SourceLocation? location) : base(location)
    {
        ArgumentNullException.ThrowIfNull(value);
        ThrowHelper.ValidateItems(cases, nameof(cases), this);
        ArgumentNullException.ThrowIfNull(defaultBody);

        Value = value;
        Cases = cases;
        ArgumentNullException.ThrowIfNull(comparison);

        DefaultBody = defaultBody;
        Comparison = comparison;
    }

    /// <summary>
    /// The kind of this node.
    /// </summary>
    public override PlanNodeType NodeType => PlanNodeType.Switch;

    internal override bool ComputeIsSynchronous()
        => Value.IsSynchronous && DefaultBody.IsSynchronous && Cases.All(static @case => @case.Body.IsSynchronous);

    /// <summary>
    /// The value represented by this member.
    /// </summary>
    public PlanNode<TRoot, TTest> Value { get; }

    /// <summary>
    /// The ordered cases examined by the switch.
    /// </summary>
    public ImmutableArray<SwitchCase<TRoot, TTest, TResult>> Cases { get; }

    /// <summary>
    /// The branch selected when none of the cases match.
    /// </summary>
    public PlanNode<TRoot, TResult> DefaultBody { get; }

    /// <summary>
    /// The equality test used when selecting a case.
    /// </summary>
    public Func<TTest, TTest, bool> Comparison { get; }

    /// <summary>
    /// Returns this instance if the supplied values are unchanged; otherwise returns a copy.
    /// </summary>
    public SwitchNode<TRoot, TTest, TResult> Update(
        PlanNode<TRoot, TTest> value,
        ImmutableArray<SwitchCase<TRoot, TTest, TResult>> cases,
        PlanNode<TRoot, TResult> defaultBody)
        => ReferenceEquals(value, Value)
        && (cases == Cases || !cases.IsDefault && cases.AsSpan().SequenceEqual(Cases.AsSpan()))
        && ReferenceEquals(defaultBody, DefaultBody)
            ? this
            : new(value, cases, defaultBody, Comparison, Location);

    internal override PlanNode Accept(PlanVisitor visitor) => visitor.VisitSwitch(this);

    [StackTraceHidden]
    internal override ValueTask<Result<TResult>> DispatchAsync(RootHolder<TRoot> root, Scope scope, StepContext context)
        => context.Runtime.ExecuteSwitchAsync(this, root, scope, context);
}
