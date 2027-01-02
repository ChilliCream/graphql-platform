namespace Mocha;

/// <summary>
/// Holds messages that wait outside a transport. <see cref="IMessagingRuntime.ClearMessagesAsync"/>
/// clears every registered store.
/// </summary>
public interface IPendingMessageStore
{
    /// <summary>
    /// Stores with a lower value are cleared first. A store that hands messages on to another store
    /// comes before it.
    /// </summary>
    int Order { get; }

    /// <summary>
    /// Removes the messages that this store holds.
    /// </summary>
    /// <param name="cancellationToken">
    /// A token to stop waiting. What was not yet removed stays.
    /// </param>
    ValueTask ClearAsync(CancellationToken cancellationToken);
}
