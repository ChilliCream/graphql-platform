using Confluent.Kafka;

namespace Mocha.Transport.Kafka;

/// <summary>
/// A consumer. The thread that reads the stream uses <see cref="Consumer"/> directly, and is the only
/// one that frees it. Every other thread goes through <see cref="RunAsync{T}"/>.
/// </summary>
internal sealed class KafkaStreamClient(IConsumer<byte[]?, byte[]> consumer)
{
    private readonly NativeCallGuard _calls = new();

    public IConsumer<byte[]?, byte[]> Consumer => consumer;

    /// <summary>
    /// Runs a blocking call of the consumer on the thread pool. The call is not ended by the token, but
    /// the wait for it is.
    /// </summary>
    public Task<T> RunAsync<T>(
        Func<IConsumer<byte[]?, byte[]>, T> call,
        CancellationToken cancellationToken)
    {
        if (!_calls.TryEnter())
        {
            return Task.FromException<T>(ThrowHelper.ConsumerClosed());
        }

        return Task
            .Run(
                () =>
                {
                    try
                    {
                        return call(consumer);
                    }
                    finally
                    {
                        _calls.Exit();
                    }
                },
                CancellationToken.None)
            .WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Waits for the calls in progress, leaves the group and frees the native client. Called once, by
    /// the thread that reads the stream.
    /// </summary>
    public void Close()
    {
        _calls.CloseAsync().GetAwaiter().GetResult();

        try
        {
            consumer.Close();
        }
        finally
        {
            consumer.Dispose();
        }
    }
}
