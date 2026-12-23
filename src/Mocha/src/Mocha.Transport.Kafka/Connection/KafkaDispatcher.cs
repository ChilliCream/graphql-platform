using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.Logging;

namespace Mocha.Transport.Kafka;

/// <summary>
/// Publishes records and creates topics with the current client of the transport, and replaces the client
/// when a fatal error stops its producer.
/// </summary>
internal sealed class KafkaDispatcher : IAsyncDisposable
{
    private static readonly TimeSpan s_firstPause = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan s_longestPause = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan s_firstRequestTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan s_topicExistsTimeout = TimeSpan.FromSeconds(10);

    private readonly ProducerConfig _config;
    private readonly TimeSpan _createTopicsTimeout;
    private readonly ILogger _logger;
    private readonly TimeProvider _timeProvider;
    private readonly CancellationTokenSource _disposal = new();
    private readonly CancellationToken _disposed;
    private readonly Lazy<Task> _shutdown;
    private readonly Task _supervision;
    private volatile KafkaClient _client;
    private volatile Task _retirement = Task.CompletedTask;

    public KafkaDispatcher(ProducerConfig config, ILogger logger, TimeProvider timeProvider)
    {
        _config = config;
        // The time that the client gives a creation by default: 'socket.timeout.ms'.
        _createTopicsTimeout = TimeSpan.FromMilliseconds(config.SocketTimeoutMs ?? 60_000);
        _logger = logger;
        _timeProvider = timeProvider;
        _disposed = _disposal.Token;
        _client = new KafkaClient(config, logger, timeProvider, replacedError: null);
        _shutdown = new Lazy<Task>(ShutdownAsync);
        _supervision = SuperviseAsync();
    }

    /// <summary>
    /// The fatal error that stopped publishing, or <c>null</c> when the producer works.
    /// </summary>
    public Error? UnhealthyError => _client.UnhealthyError;

    /// <summary>
    /// Produces a record and completes when the broker has confirmed it.
    /// </summary>
    public async ValueTask ProduceAsync(
        string topic,
        Message<byte[]?, byte[]> message,
        CancellationToken cancellationToken)
    {
        KafkaClient client;
        Task<DeliveryResult<byte[]?, byte[]>>? delivery;

        do
        {
            // The client writes a record even when the token is already cancelled.
            cancellationToken.ThrowIfCancellationRequested();
            client = GetClient();
        }
        while (!client.TryProduce(topic, message, cancellationToken, out delivery));

        // The client never completes a produce that is pending when it is disposed.
        await ((Task)delivery.WaitAsync(client.Abandoned))
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        if (client.Abandoned.IsCancellationRequested)
        {
            // Cancellation resumes on the thread that closes the client, which the publisher must not
            // keep, also when the broker answers at the same moment.
            await Task.Yield();
        }

        if (!delivery.IsCompleted)
        {
            if (_disposed.IsCancellationRequested)
            {
                throw ThrowHelper.DispatcherDisposed();
            }

            // Only a client with a fatal error closes while the dispatcher is in use.
            throw ThrowHelper.RecordNotConfirmed(client.FatalError.Result, topic, message);
        }

        await delivery.ConfigureAwait(false);
        client.Confirm();
    }

    /// <summary>
    /// Asks the broker to create topics and completes when it has answered.
    /// </summary>
    public Task CreateTopicsAsync(
        IReadOnlyList<TopicSpecification> specifications,
        CancellationToken cancellationToken)
        => RequestAsync(
            (admin, timeout) => admin.CreateTopicsAsync(
                specifications,
                new CreateTopicsOptions { RequestTimeout = timeout }),
            _createTopicsTimeout,
            cancellationToken);

    /// <summary>
    /// Asks the broker whether a topic exists, which does not create it.
    /// </summary>
    /// <exception cref="DescribeTopicsException">The broker does not tell whether it exists.</exception>
    /// <exception cref="KafkaException">The broker did not answer.</exception>
    public async Task<bool> TopicExistsAsync(string topic, CancellationToken cancellationToken)
    {
        try
        {
            await RequestAsync(
                    (admin, timeout) => admin.DescribeTopicsAsync(
                        TopicCollection.OfTopicNames([topic]),
                        new DescribeTopicsOptions { RequestTimeout = timeout }),
                    s_topicExistsTimeout,
                    cancellationToken)
                .ConfigureAwait(false);
            return true;
        }
        catch (DescribeTopicsException ex)
            when (ex.Results.TopicDescriptions[0].Error.Code == ErrorCode.UnknownTopicOrPart)
        {
            return false;
        }
    }

    // The client asks for the controller and then waits for a change, so a request can use up its
    // time although the brokers name a controller by then. A new request asks again.
    private async Task RequestAsync(
        Func<IAdminClient, TimeSpan, Task> send,
        TimeSpan totalTimeout,
        CancellationToken cancellationToken)
    {
        var remaining = totalTimeout;
        var nextTimeout = s_firstRequestTimeout;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var client = GetClient();
            var timeout = nextTimeout < remaining ? nextTimeout : remaining;

            if (!client.TryRequest(admin => send(admin, timeout), out var answer))
            {
                continue;
            }

            try
            {
                // The client never completes a request that is pending when it is disposed.
                await answer
                    .WaitAsync(client.Closed)
                    .ObserveFailure()
                    .WaitAsync(cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            catch (KafkaException ex)
                when (ex.Error.Code == ErrorCode.Local_TimedOut && timeout < remaining)
            {
                remaining -= timeout;
                // Twice as long, for a broker that needs long to answer.
                nextTimeout *= 2;
            }
            catch (OperationCanceledException) when (client.Closed.IsCancellationRequested)
            {
                // The client was replaced or disposed, so the next attempt asks the current one. The thread
                // that closes the client resumes here, and the publisher must not keep it.
                await Task.Yield();
            }
        }
    }

    /// <summary>
    /// Waits until the broker has answered for every pending record, or until the token is cancelled.
    /// </summary>
    public async Task FlushAsync(CancellationToken cancellationToken)
    {
        var client = _client;

        await Task
            .Run(
                () =>
                {
                    while (!cancellationToken.IsCancellationRequested
                        && client.TryFlush(KafkaClient.FlushStep, out var pending)
                        && pending > 0)
                    {
                    }
                },
                CancellationToken.None)
            .ConfigureAwait(false);
        await _retirement
            .WaitAsync(cancellationToken)
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    public ValueTask DisposeAsync() => new(_shutdown.Value);

    private KafkaClient GetClient()
    {
        if (_disposed.IsCancellationRequested)
        {
            throw ThrowHelper.DispatcherDisposed();
        }

        return _client;
    }

    /// <summary>
    /// Replaces a client whose producer has failed, with pauses that grow while the replacements fail
    /// before they are proven to work.
    /// </summary>
    private async Task SuperviseAsync()
    {
        var pause = s_firstPause;

        try
        {
            while (true)
            {
                var client = _client;
                var error = await client.FatalError.WaitAsync(_disposed).ConfigureAwait(false);

                if (client.IsProven)
                {
                    pause = s_firstPause;
                }

                KafkaClient? next = null;

                while (next is null)
                {
                    _logger.ProducerCreationScheduled(pause);
                    await Task.Delay(pause, _timeProvider, _disposed).ConfigureAwait(false);
                    pause = TimeSpan.FromTicks(Math.Min(pause.Ticks * 2, s_longestPause.Ticks));
                    next = TryCreateClient(error);
                }

                _client = next;
                // Closing waits for the answers to the records the old client holds, which ends their
                // publishes.
                _retirement = Task.WhenAll(_retirement, client.CloseAsync(_disposed));
            }
        }
        catch (OperationCanceledException) when (_disposed.IsCancellationRequested)
        {
            // The dispatcher is disposed.
        }
    }

    private KafkaClient? TryCreateClient(Error replacedError)
    {
        try
        {
            return new KafkaClient(_config, _logger, _timeProvider, replacedError);
        }
        catch (Exception ex)
        {
            _logger.ProducerCreationFailed(ex);
            return null;
        }
    }

    private async Task ShutdownAsync()
    {
        await _disposal.CancelAsync().ConfigureAwait(false);
        await _supervision.ConfigureAwait(false);
        await _retirement.ConfigureAwait(false);
        await _client.CloseAsync(_disposed).ConfigureAwait(false);
    }
}
