namespace Foam.Testing;

/// <summary>
/// Rewrites and inspects plans for tests without changing their shared definitions.
/// </summary>
public static class PlanExtensions
{
    /// <summary>
    /// Returns a plan that always walks its nodes without changing the original plan.
    /// </summary>
    public static Plan<TRoot, TResult> WithoutCompiledMethods<TRoot, TResult>(this Plan<TRoot, TResult> plan)
        where TRoot : IStep<TResult>
    {
        ArgumentNullException.ThrowIfNull(plan);

        return plan.RewriteWithoutCompiledMethods();
    }

    /// <summary>
    /// Prints the tree without running it. Source paths are omitted so the text can be used in snapshots.
    /// </summary>
    public static string ToText<TRoot, TResult>(this Plan<TRoot, TResult> plan) where TRoot : IStep<TResult>
    {
        ArgumentNullException.ThrowIfNull(plan);

        return new PlanTextVisitor().ToText(plan.Root);
    }
}
