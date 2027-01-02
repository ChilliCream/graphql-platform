using Confluent.Kafka;
using Confluent.Kafka.Admin;

namespace Mocha.Transport.Kafka;

/// <summary>
/// A consumer. The thread that reads the stream uses <see cref="Consumer"/> directly, and is the only
/// one that frees it. Every other thread goes through <see cref="RunAsync{T}"/>.
/// </summary>
internal sealed class KafkaStreamClient(IConsumer<byte[]?, byte[]> consumer)
{
    private readonly NativeCallGuard _calls = new();

    // Shares the connections and the permissions of the consumer. Its requests block no thread.
    private readonly IAdminClient _admin = new DependentAdminClientBuilder(consumer.Handle).Build();

    public IConsumer<byte[]?, byte[]> Consumer => consumer;

    /// <summary>
    /// Asks the broker for the offset that the next record of a partition gets, as far as a reader with
    /// the isolation level can read it. Closing does not wait for the answer, so the token must be
    /// cancelled for the wait to end after a close.
    /// </summary>
    public Task<long> GetEndAsync(
        TopicPartition partition,
        IsolationLevel isolationLevel,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (!_calls.TryEnter())
        {
            return Task.FromException<long>(ThrowHelper.ConsumerClosed());
        }

        Task<ListOffsetsResult> lookup;

        try
        {
            lookup = _admin.ListOffsetsAsync(
                [new TopicPartitionOffsetSpec { TopicPartition = partition, OffsetSpec = OffsetSpec.Latest() }],
                new ListOffsetsOptions { IsolationLevel = isolationLevel, RequestTimeout = timeout });
        }
        finally
        {
            _calls.Exit();
        }

        return ReadOffsetAsync(lookup.ObserveFailure().WaitAsync(cancellationToken));

        static async Task<long> ReadOffsetAsync(Task<ListOffsetsResult> lookup)
        {
            var result = await lookup.ConfigureAwait(false);

            return result.ResultInfos[0].TopicPartitionOffsetError.Offset.Value;
        }
    }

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
            .ObserveFailure()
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
            _admin.Dispose();
            consumer.Close();
        }
        finally
        {
            consumer.Dispose();
        }
    }
}
