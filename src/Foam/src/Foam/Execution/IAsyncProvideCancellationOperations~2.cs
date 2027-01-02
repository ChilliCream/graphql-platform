using System.ComponentModel;

namespace Foam;

/// <summary>
/// The asynchronous operations of a Provide site that translates cancellation from its resource token.
/// </summary>
/// <typeparam name="TResource">The resource type.</typeparam>
/// <typeparam name="TResult">The body result type.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IAsyncProvideCancellationOperations<TResource, TResult> : IAsyncProvideOperations<TResource, TResult>
    where TResource : notnull
{
    /// <summary>
    /// Returns the failure for cancellation of the supplied token.
    /// </summary>
    Failure OnCancellation();
}
