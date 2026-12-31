namespace Mocha.Testing;

/// <summary>
/// The consumers that the harness added to the bus, one for each message type.
/// </summary>
internal sealed class PlayedConsumers
{
    // One call at a time, so that a message type gets one consumer only.
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly Dictionary<Type, RuntimeConsumer> _added = [];

    /// <summary>
    /// Adds a consumer for the message type, or changes the answer of the one that exists.
    /// </summary>
    public async Task PlayAsync(
        IMessagingRuntime runtime,
        Type messageType,
        Func<IConsumeContext, ValueTask> answer)
    {
        await _lock.WaitAsync().ConfigureAwait(false);

        try
        {
            if (_added.TryGetValue(messageType, out var existing))
            {
                ((PlayedConsumer)existing.Consumer).Answer = answer;
                return;
            }

            _added[messageType] = await runtime
                .AddConsumerAsync(
                    new PlayedConsumer(messageType, answer),
                    PlayedConsumer.Configure,
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }
}
