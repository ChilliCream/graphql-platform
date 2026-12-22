using System.Diagnostics.CodeAnalysis;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.Logging;

namespace Mocha.Transport.Kafka;

/// <summary>
/// A producer and the admin client that shares its connections. Both are native code, so they are freed
/// only when no thread is inside a call to them, and no call starts afterwards.
/// </summary>
internal sealed class KafkaClient
{
    /// <summary>
    /// How long one flush call waits, so that a flush notices its cancellation.
    /// </summary>
    public static readonly TimeSpan FlushStep = TimeSpan.FromMilliseconds(100);

    private static readonly TimeSpan s_fatalFlushTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan s_provingTime = TimeSpan.FromSeconds(30);

    private readonly IProducer<byte[]?, byte[]> _producer;
    private readonly IAdminClient _admin;
    private readonly Error? _replacedError;
    private readonly TimeProvider _timeProvider;
    private readonly long _createdAt;
    private readonly CancellationTokenSource _closing = new();
    private readonly CancellationTokenSource _abandoning = new();
    private readonly TaskCompletionSource<Error> _fatalError =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // The number of calls in progress. Closing adds 'int.MinValue', which turns every later call away.
    private int _calls;
    private volatile bool _isConfirmed;

    /// <summary>
    /// Creates the clients. The producer connects to the broker in the background right away.
    /// </summary>
    /// <param name="config">The configuration of the producer.</param>
    /// <param name="logger">The logger of the transport.</param>
    /// <param name="timeProvider">The clock that measures the age of the producer.</param>
    /// <param name="replacedError">
    /// The fatal error of the producer that this one replaces, or <c>null</c> for the first producer.
    /// </param>
    public KafkaClient(
        ProducerConfig config,
        ILogger logger,
        TimeProvider timeProvider,
        Error? replacedError)
    {
        _replacedError = replacedError;
        _timeProvider = timeProvider;
        _createdAt = timeProvider.GetTimestamp();
        Closed = _closing.Token;
        Abandoned = _abandoning.Token;
        _producer = new ProducerBuilder<byte[]?, byte[]>(config)
            .SetLogHandler((_, message) => logger.ClientLog(message))
            .SetErrorHandler(
                (_, error) =>
                {
                    logger.ClientError(error);

                    if (error.IsFatal)
                    {
                        _fatalError.TrySetResult(error);
                    }
                })
            .Build();
        _admin = new DependentAdminClientBuilder(_producer.Handle).Build();
    }

    /// <summary>
    /// Cancelled when the client closes, which ends the waits for answers to admin requests.
    /// </summary>
    public CancellationToken Closed { get; }

    /// <summary>
    /// Cancelled when the client closes while the broker has not answered for every record.
    /// </summary>
    public CancellationToken Abandoned { get; }

    /// <summary>
    /// Completes when a fatal error stops the producer.
    /// </summary>
    public Task<Error> FatalError => _fatalError.Task;

    /// <summary>
    /// Whether the producer has proven to work: the broker has confirmed one of its records, or it
    /// was created 30 seconds ago or earlier.
    /// </summary>
    public bool IsProven
        => _isConfirmed || _timeProvider.GetElapsedTime(_createdAt) >= s_provingTime;

    /// <summary>
    /// The fatal error that makes publishing unhealthy: the one of this producer, or the one it replaced
    /// until this producer is proven.
    /// </summary>
    public Error? UnhealthyError
        => FatalError.IsCompletedSuccessfully ? FatalError.Result
            : IsProven ? null
            : _replacedError;

    public void Confirm() => _isConfirmed = true;

    /// <summary>
    /// Hands a record to the producer, unless the client closes.
    /// </summary>
    public bool TryProduce(
        string topic,
        Message<byte[]?, byte[]> message,
        CancellationToken cancellationToken,
        [NotNullWhen(true)] out Task<DeliveryResult<byte[]?, byte[]>>? delivery)
    {
        if (!TryEnter())
        {
            delivery = null;
            return false;
        }

        try
        {
            delivery = _producer.ProduceAsync(topic, message, cancellationToken);
            return true;
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>
    /// Asks the broker to create topics, unless the client closes.
    /// </summary>
    public bool TryCreateTopics(
        IReadOnlyList<TopicSpecification> specifications,
        [NotNullWhen(true)] out Task? creation)
    {
        if (!TryEnter())
        {
            creation = null;
            return false;
        }

        try
        {
            creation = _admin.CreateTopicsAsync(specifications);
            return true;
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>
    /// Sends the records that the producer holds and waits for the broker, unless the client closes.
    /// </summary>
    /// <param name="timeout">The time to wait for the broker.</param>
    /// <param name="pending">The number of records that are not answered yet.</param>
    public bool TryFlush(TimeSpan timeout, out int pending)
    {
        if (!TryEnter())
        {
            pending = 0;
            return false;
        }

        try
        {
            pending = _producer.Flush(timeout);
            return true;
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>
    /// Turns later calls away, waits for the calls in progress, and frees the native client. Must be
    /// called once.
    /// </summary>
    /// <param name="flushToken">
    /// Until it is cancelled, the client first waits for the broker to answer for the records it holds.
    /// </param>
    public async Task CloseAsync(CancellationToken flushToken)
    {
        if (Interlocked.Add(ref _calls, int.MinValue) == int.MinValue)
        {
            _idle.TrySetResult();
        }

        await _idle.Task.ConfigureAwait(false);

        using var flush = CancellationTokenSource.CreateLinkedTokenSource(flushToken);

        // A producer with a fatal error sends nothing more. A record that got into its queue while the
        // error was raised stays there, so the wait for an empty queue needs an end.
        if (FatalError.IsCompleted)
        {
            flush.CancelAfter(s_fatalFlushTimeout);
        }

        var unanswered = await Task
            .Run(
                () =>
                {
                    while (!flush.IsCancellationRequested && _producer.Flush(FlushStep) > 0)
                    {
                    }

                    return _producer.Flush(TimeSpan.Zero);
                },
                CancellationToken.None)
            .ConfigureAwait(false);

        // A publish of an answered record completes a moment later, so only unanswered records may end
        // the waits for publishes.
        if (unanswered > 0)
        {
            await _abandoning.CancelAsync().ConfigureAwait(false);
        }

        await _closing.CancelAsync().ConfigureAwait(false);

        _admin.Dispose();
        _producer.Dispose();
    }

    private bool TryEnter()
    {
        if (Interlocked.Increment(ref _calls) > 0)
        {
            return true;
        }

        Exit();
        return false;
    }

    private void Exit()
    {
        if (Interlocked.Decrement(ref _calls) == int.MinValue)
        {
            _idle.TrySetResult();
        }
    }
}
