using System.Diagnostics;

namespace Foam;

/// <summary>
/// Pairs the body of a <c>Validate</c> branch with the store of its value.
/// </summary>
public sealed class ValidateBranch<TRoot, TValues, T> : ValidateBranch<TRoot, TValues>
{
    internal ValidateBranch(PlanNode<TRoot, T> body, SetValue<TValues, T> set)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(set);

        Body = body;
        Set = set;
    }

    /// <summary>
    /// The plan fragment executed by this branch.
    /// </summary>
    public override PlanNode<TRoot, T> Body { get; }

    // The walk stores the successful value of the body with it.
    internal SetValue<TValues, T> Set { get; }

    /// <summary>
    /// Returns this instance if the supplied values are unchanged; otherwise returns a copy.
    /// </summary>
    public ValidateBranch<TRoot, TValues, T> Update(PlanNode<TRoot, T> body)
        => ReferenceEquals(body, Body) ? this : new(body, Set);

    [StackTraceHidden]
    internal override ValueTask RunAsync(
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context,
        StepRuntime.ValidationState<TValues> state)
        => context.Runtime.ExecuteValidateBranchAsync(this, root, scope, context, state);

    internal override ValidateBranch<TRoot, TValues> Accept(PlanVisitor visitor) => visitor.VisitValidateBranch(this);
}
