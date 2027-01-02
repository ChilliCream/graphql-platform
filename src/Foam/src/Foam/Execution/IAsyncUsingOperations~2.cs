using System.ComponentModel;

namespace Foam;

/// <summary>
/// The asynchronous operations of a Using site in a plan.
/// </summary>
/// <typeparam name="TResource">The resource type.</typeparam>
/// <typeparam name="TResult">The body result type.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IAsyncUsingOperations<TResource, TResult>
{
    /// <summary>
    /// Gets the cleanup node and its owning node for diagnostics. A walk returns the plan's
    /// nodes. Callers without a corresponding node may return null for that node.
    /// </summary>
    (PlanNode? Cleanup, PlanNode? Owner) CleanupSite { get; }

    /// <summary>
    /// Produces the resource. If this fails, the body does not run.
    /// </summary>
    ValueTask<Result<TResource>> Acquire(StepContext context);

    /// <summary>
    /// Runs the body with the supplied context.
    /// </summary>
    ValueTask<Result<TResult>> Body(TResource resource, StepContext context);

    /// <summary>
    /// Runs release with cancellation deferred.
    /// </summary>
    ValueTask<Result<Unit>> Release(TResource resource, StepContext context);
}
