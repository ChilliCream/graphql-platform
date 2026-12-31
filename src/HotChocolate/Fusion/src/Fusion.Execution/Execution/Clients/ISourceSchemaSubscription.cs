namespace HotChocolate.Fusion.Execution.Clients;

/// <summary>
/// Represents a subscription that a source schema client has established.
/// </summary>
public interface ISourceSchemaSubscription : IAsyncDisposable
{
    /// <summary>
    /// Reads the events of the subscription as they arrive. This method can be called once.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the reading.</param>
    /// <returns>
    /// An async stream of <see cref="SourceSchemaResult"/> items produced by the subscription.
    /// </returns>
    IAsyncEnumerable<SourceSchemaResult> ReadEventsAsync(CancellationToken cancellationToken);
}
