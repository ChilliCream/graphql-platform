namespace Foam;

/// <summary>
/// One branch of a <see cref="ValidateNode{TRoot, TValues}"/>.
/// </summary>
public abstract class ValidateBranch<TRoot, TValues>
{
    private protected ValidateBranch() { }

    /// <summary>
    /// The plan fragment executed by this branch.
    /// </summary>
    public abstract PlanNode Body { get; }

    // Executes the body, then stores its value or adds its failure.
    internal abstract ValueTask RunAsync(
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context,
        StepRuntime.ValidationState<TValues> state);

    internal abstract ValidateBranch<TRoot, TValues> Accept(PlanVisitor visitor);
}
