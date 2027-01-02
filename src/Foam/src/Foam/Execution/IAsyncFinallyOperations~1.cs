using System.ComponentModel;

namespace Foam;

/// <summary>
/// The asynchronous operations of a Finally site in a plan.
/// </summary>
/// <typeparam name="TResult">The body result type.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IAsyncFinallyOperations<TResult>
{
    /// <summary>
    /// Gets the cleanup node and its owning node for diagnostics. A walk returns the plan's
    /// nodes. Callers without a corresponding node may return null for that node.
    /// </summary>
    (PlanNode? Cleanup, PlanNode? Owner) CleanupSite { get; }

    /// <summary>
    /// Runs the body with the supplied context.
    /// </summary>
    ValueTask<Result<TResult>> Body(StepContext context);

    /// <summary>
    /// Runs cleanup with cancellation deferred.
    /// </summary>
    ValueTask<Result<Unit>> Cleanup(StepContext context);
}
