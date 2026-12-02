namespace HotChocolate.Fusion.Subscriptions;

/// <summary>
/// Represents a subscription that an event stream broker has established.
/// </summary>
public interface IEventStreamSubscription : IAsyncDisposable
{
    /// <summary>
    /// Reads the messages of the subscription as they arrive. This method can be called once.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <remarks>
    /// The caller owns each yielded <see cref="EventMessage"/> and must dispose it after
    /// consuming it.
    /// </remarks>
    IAsyncEnumerable<EventMessage> ReadEventsAsync(CancellationToken cancellationToken);
}
