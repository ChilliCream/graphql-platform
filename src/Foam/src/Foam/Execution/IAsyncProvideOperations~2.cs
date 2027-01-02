using System.ComponentModel;

namespace Foam;

/// <summary>
/// The asynchronous operations of a Provide site in a plan.
/// </summary>
/// <typeparam name="TResource">The resource type.</typeparam>
/// <typeparam name="TResult">The body result type.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IAsyncProvideOperations<TResource, TResult> where TResource : notnull
{
    /// <summary>
    /// Gets the Provide node used for diagnostics. A walk returns the plan's node.
    /// Callers without a corresponding node may return null.
    /// </summary>
    PlanNode? ResourceSite { get; }

    /// <summary>
    /// Produces the resource. If this fails, the body does not run.
    /// </summary>
    ValueTask<Result<TResource>> Acquire(StepContext context);

    /// <summary>
    /// Runs the body with the supplied context.
    /// </summary>
    ValueTask<Result<TResult>> Body(StepContext context);
}
