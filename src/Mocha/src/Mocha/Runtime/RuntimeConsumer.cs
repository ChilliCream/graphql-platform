namespace Mocha;

/// <summary>
/// A consumer that was added to a running bus, with its receive endpoint. Disposing it stops the
/// endpoint and removes both from the bus.
/// </summary>
public sealed class RuntimeConsumer : IAsyncDisposable
{
    private readonly MessagingRuntime _runtime;
    private int _disposed;

    internal RuntimeConsumer(MessagingRuntime runtime, Consumer consumer, ReceiveEndpoint endpoint)
    {
        _runtime = runtime;
        Consumer = consumer;
        Endpoint = endpoint;
    }

    /// <summary>
    /// Gets the added consumer.
    /// </summary>
    public Consumer Consumer { get; }

    /// <summary>
    /// Gets the receive endpoint that was added for the consumer.
    /// </summary>
    public ReceiveEndpoint Endpoint { get; }

    /// <summary>
    /// Removes the consumer and its receive endpoint from the bus. A second call does nothing.
    /// </summary>
    /// <remarks>
    /// A handler of the bus must not await this, because a running
    /// <see cref="IMessagingRuntime.ClearMessagesAsync"/> waits for that handler.
    /// </remarks>
    public ValueTask DisposeAsync()
        => Interlocked.Exchange(ref _disposed, 1) == 0
            ? _runtime.RemoveConsumerAsync(this)
            : ValueTask.CompletedTask;
}
