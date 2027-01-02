using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mocha.Events;
using Mocha.Features;
using Mocha.Middlewares;
using Mocha.Threading;
using Mocha.Transport.Postgres.Features;

namespace Mocha.Transport.Postgres;

/// <summary>
/// A receive endpoint that consumes messages from a PostgreSQL queue by polling the database
/// and processing each message through the receive middleware pipeline.
/// </summary>
/// <remarks>
/// Message processing uses an <see cref="AsyncAutoResetEvent"/> to coordinate between
/// LISTEN/NOTIFY signals and a polling loop. When a notification arrives for the queue name,
/// the signal is set to trigger an immediate read. The endpoint reads no more messages than it
/// has free places, and processes each one via <see cref="ReceiveEndpoint.ExecuteAsync"/> on its
/// own, so that it reads on while others wait.
/// Successfully processed messages are deleted; faulted messages are released back to the queue.
/// </remarks>
public sealed class PostgresReceiveEndpoint(PostgresMessagingTransport transport)
    : ReceiveEndpoint<PostgresReceiveEndpointConfiguration>(transport)
{
    private static readonly TimeSpan s_lockedRowDelay = TimeSpan.FromSeconds(1);

    private MessageDeliveryObservers? _observers;
    private int _maxBatchSize;
    private int _maxConcurrency;
    private readonly Guid _consumerId = Guid.NewGuid();

    /// <summary>
    /// Gets the PostgreSQL queue this endpoint is consuming from.
    /// </summary>
    public PostgresQueue Queue { get; private set; } = null!;

    /// <summary>
    /// Held while this endpoint reads, starts or moves messages of its queue. Whoever holds it
    /// instead and has waited for the running messages knows that the endpoint has none in memory.
    /// </summary>
    internal SemaphoreSlim QueueGate { get; } = new(1, 1);

    // Only the polling loop changes the list, and only while it holds the queue gate.
    private readonly List<Task> _running = [];

    // The messages whose pipeline or settlement has not ended. The endpoint neither reads nor moves
    // them again, even when they lose their lease. The ones that a stop interrupted stay until the
    // stop has released them.
    private readonly ConcurrentDictionary<Guid, bool> _inPipeline = new();

    /// <inheritdoc />
    public override bool SupportsRedelivery => true;

    private CancellationTokenSource? _cts;
    private Task? _pollingTask;
    private IDisposable? _notificationSubscription;
    private AsyncAutoResetEvent? _signal;
    private PostgresDelayedTrigger? _scheduledTrigger;
    private PostgresDelayedTrigger? _backoffTrigger;
    private PostgresQueue? _errorQueue;

    // Whether the last look for the next wake-up found a message that was due at once.
    private bool _wasDue;

    protected override void OnInitialize(
        IMessagingConfigurationContext context,
        PostgresReceiveEndpointConfiguration configuration)
    {
        if (configuration.QueueName is null)
        {
            throw new InvalidOperationException("Queue name is required");
        }

        _maxBatchSize = configuration.MaxBatchSize ?? PostgresReceiveEndpointConfiguration.Defaults.MaxBatchSize;
        var maxConcurrency =
            configuration.MaxConcurrency ?? ReceiveEndpointConfiguration.Defaults.MaxConcurrency;

        // -1 stands for the number of processors, as in ParallelOptions.
        _maxConcurrency = maxConcurrency == -1 ? Environment.ProcessorCount : maxConcurrency;
    }

    protected override void OnComplete(
        IMessagingConfigurationContext context,
        PostgresReceiveEndpointConfiguration configuration)
    {
        _observers = context.Services.GetService<MessageDeliveryObservers>();
        if (configuration.QueueName is null)
        {
            throw new InvalidOperationException("Queue name is required");
        }

        var topology = (PostgresMessagingTopology)Transport.Topology;

        Queue =
            topology.Queues.FirstOrDefault(q => q.Name == configuration.QueueName)
            ?? throw new InvalidOperationException("Queue not found");

        Source = Queue;
    }

    protected override ValueTask OnStartAsync(IMessagingRuntimeContext context, CancellationToken cancellationToken)
    {
        var logger = context.Services.GetRequiredService<ILogger<PostgresReceiveEndpoint>>();

        var errorEndpoint = Features.Get<ReceiveFaultEndpointFeature>()?.Endpoint as PostgresDispatchEndpoint;
        _errorQueue = ReferenceEquals(errorEndpoint?.Transport, transport) ? errorEndpoint?.Queue : null;

        _signal = new AsyncAutoResetEvent();
        _cts = new CancellationTokenSource();

        // Subscribe to LISTEN/NOTIFY for this queue name
        _notificationSubscription = transport.NotificationListener.Subscribe(queueName =>
        {
            // Match on queue name, or empty payload from reconnection recovery
            if (string.IsNullOrEmpty(queueName)
                || string.Equals(queueName, Queue.Name, StringComparison.Ordinal))
            {
                _signal.Set();
            }
        });

        _observers?.Report(
            new(MessageDeliveryKind.ReceiverStarted, Address: Queue.Address)
            {
                Broker = transport.Broker
            });

        _pollingTask = PollMessagesAsync(logger, _cts.Token);

        return ValueTask.CompletedTask;
    }

    private async Task PollMessagesAsync(ILogger logger, CancellationToken cancellationToken)
    {
        // Initial signal to process any pending messages
        _signal!.Set();

        var consecutiveFailures = 0;
        const int maxBackoffSeconds = 30;

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await _signal.WaitAsync(cancellationToken).ConfigureAwait(false);

                var hasMore = true;
                while (hasMore && !cancellationToken.IsCancellationRequested)
                {
                    // A full endpoint reads again as soon as one of its messages ends.
                    if (_running.Count >= _maxConcurrency)
                    {
                        await Task
                            .WhenAny(_running)
                            .WaitAsync(cancellationToken)
                            .ConfigureAwait(false);
                    }

                    await QueueGate.WaitAsync(cancellationToken).ConfigureAwait(false);

                    try
                    {
                        hasMore = await StartMessagesAsync(logger, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    finally
                    {
                        QueueGate.Release();
                    }
                }

                consecutiveFailures = 0;

                await QueueGate.WaitAsync(cancellationToken).ConfigureAwait(false);

                try
                {
                    await MoveExhaustedMessagesAsync(logger, cancellationToken)
                        .ConfigureAwait(false);
                }
                finally
                {
                    QueueGate.Release();
                }

                // After draining all messages, check for messages that become due later
                await UpdateTriggersAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Graceful shutdown
                break;
            }
            catch (Exception ex)
            {
                consecutiveFailures++;
                var backoffSeconds = Math.Min((int)Math.Pow(2, Math.Min(consecutiveFailures, 5)), maxBackoffSeconds);

                if (consecutiveFailures >= 10)
                {
                    logger.PersistentPollingError(ex, Queue.Name, consecutiveFailures);
                }
                else
                {
                    logger.PollingError(ex, Queue.Name, backoffSeconds);
                }

                try
                {
                    await Task
                        .Delay(TimeSpan.FromSeconds(backoffSeconds), cancellationToken)
                        .ConfigureAwait(false);

                    // Wait for the database to become reachable before resuming the polling loop.
                    while (!await transport.ConnectionManager
                        .IsHealthyAsync()
                        .ConfigureAwait(false))
                    {
                        logger.WaitingForDatabase(Queue.Name);
                        await Task
                            .Delay(TimeSpan.FromSeconds(maxBackoffSeconds), cancellationToken)
                            .ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                // No notification may come for the messages that the failed pass left behind.
                _signal.Set();
            }
        }

        // The stop waits for the running messages and then releases the ones that it interrupted.
        await Task.WhenAll(_running).ConfigureAwait(false);
        await ReleaseInterruptedMessagesAsync(logger).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads and starts at most as many messages as there are free places, and returns whether the
    /// queue may hold more messages.
    /// </summary>
    private async Task<bool> StartMessagesAsync(ILogger logger, CancellationToken cancellationToken)
    {
        _running.RemoveAll(static task => task.IsCompleted);

        var count = Math.Min(_maxBatchSize, _maxConcurrency - _running.Count);
        var batch = await transport.MessageStore
            .ReadMessagesAsync(
                count,
                Queue.Name,
                _consumerId,
                RunningIds(),
                cancellationToken)
            .ConfigureAwait(false);

        if (batch.Count == 0)
        {
            batch.Dispose();
            return false;
        }

        _wasDue = false;

        var started = new List<Task>(batch.Count);

        foreach (var message in batch.Messages)
        {
            _inPipeline[message.TransportMessageId] = true;
            started.Add(ProcessMessageAsync(message, logger, cancellationToken));
        }

        _running.AddRange(started);
        _ = DisposeWhenProcessedAsync(batch, started);

        // If we got as many as we asked for, there may be more messages
        return batch.Count >= count;
    }

    // The messages of a read share its buffers.
    private static async Task DisposeWhenProcessedAsync(
        PostgresMessageBatch batch,
        List<Task> messages)
    {
        using (batch)
        {
            await Task.WhenAll(messages).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Waits until the running messages are settled. The caller holds <see cref="QueueGate"/>.
    /// </summary>
    internal Task WaitForRunningMessagesAsync(CancellationToken cancellationToken)
        => Task.WhenAll(_running).WaitAsync(cancellationToken);

    private Guid[] RunningIds() => [.. _inPipeline.Keys];

    private async Task ProcessMessageAsync(
        PostgresMessageItem message,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // Leaves the polling loop. The messages are started in the order they were read.
        await Task.Yield();

        var settlement = _observers is null ? null : new PostgresSettlement();
        try
        {
            await ExecuteAsync(
                    static (context, state) =>
                    {
                        var feature = context.Features.GetOrSet<PostgresReceiveFeature>();
                        feature.MessageItem = state.message;
                        feature.TransportMessageId = state.message.TransportMessageId;
                        feature.Settlement = state.settlement;
                        context.Features.GetOrSet<ReceiveDeliveryFeature>().DeliveryId =
                            state.message.TransportMessageId.ToString("D");
                    },
                    (message, settlement),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // The stop interrupted the handler. The message keeps its lease here and is released
            // by the stop, which also undoes its delivery count bump.
            return;
        }
        catch (Exception ex)
        {
            await ReleaseFailedMessageAsync(message, ex, logger, settlement).ConfigureAwait(false);
            ForgetReleasedMessage(message.TransportMessageId, cancellationToken);
            return;
        }

        try
        {
            // The message was handled, so it is deleted even when the endpoint is stopping.
            if (await transport.MessageStore
                    .TryDeleteMessageAsync(message.TransportMessageId, CancellationToken.None)
                    .ConfigureAwait(false))
            {
                ReportSettlement(
                    MessageDeliveryKind.Acknowledged,
                    message.TransportMessageId,
                    settlement);
            }

            // The row is gone, so no read has to follow.
            _inPipeline.TryRemove(message.TransportMessageId, out _);
        }
        catch (Exception ex)
        {
            ReportSettlement(
                MessageDeliveryKind.SettlementFailed,
                message.TransportMessageId,
                settlement,
                ex);
            await ReleaseFailedMessageAsync(message, ex, logger, settlement).ConfigureAwait(false);
            ForgetReleasedMessage(message.TransportMessageId, cancellationToken);
        }
    }

    // Called after the release, so that no read takes the message while it is being settled. A read
    // or a query for the next wake-up may have left it out since then, and a failed release sends no
    // notification, so the endpoint reads again.
    private void ForgetReleasedMessage(Guid transportMessageId, CancellationToken cancellationToken)
    {
        _inPipeline.TryRemove(transportMessageId, out _);

        // A stopping endpoint reads no more, and its signal may be disposed.
        if (!cancellationToken.IsCancellationRequested)
        {
            _signal!.Set();
        }
    }

    private async Task ReleaseFailedMessageAsync(
        PostgresMessageItem message,
        Exception exception,
        ILogger logger,
        PostgresSettlement? settlement)
    {
        logger.MessageProcessingFailed(exception, message.TransportMessageId);

        try
        {
            var errorInfo = ErrorInfo.From(exception);

            if (message.ExceededMaxDelivery
                && _errorQueue is { } errorQueue
                && await transport.MessageStore
                    .MoveToErrorQueueAsync(
                        message.TransportMessageId,
                        _consumerId,
                        errorQueue.Name,
                        errorInfo,
                        exception.GetType().FullName ?? exception.GetType().Name,
                        transport.TimeProvider.GetUtcNow(),
                        CancellationToken.None)
                    .ConfigureAwait(false))
            {
                ReportMoved(message.TransportMessageId, settlement, exception, errorQueue);
                logger.MessageMovedToErrorQueue(message.TransportMessageId, Queue.Name, errorQueue.Name);
                return;
            }

            // The release changes nothing when this consumer has lost its lease.
            if (!await transport.MessageStore
                    .TryReleaseMessageAsync(
                        message.TransportMessageId,
                        _consumerId,
                        errorInfo,
                        CancellationToken.None)
                    .ConfigureAwait(false))
            {
                return;
            }

            ReportSettlement(
                message.ExceededMaxDelivery
                    ? MessageDeliveryKind.DeliveryLimitReached
                    : MessageDeliveryKind.Released,
                message.TransportMessageId,
                settlement,
                exception);

            if (message.ExceededMaxDelivery)
            {
                logger.MessageKeptAfterMaxDelivery(message.TransportMessageId, Queue.Name);
            }
        }
        catch (Exception releaseEx)
        {
            ReportSettlement(
                MessageDeliveryKind.SettlementFailed,
                message.TransportMessageId,
                settlement,
                releaseEx);
            logger.MessageReleaseFailed(releaseEx, message.TransportMessageId);
        }
    }

    private void ReportSettlement(
        MessageDeliveryKind kind,
        Guid transportMessageId,
        PostgresSettlement? settlement,
        Exception? exception = null)
        => _observers?.Report(
            new(kind, Envelope: settlement?.Envelope, Exception: exception, Address: Queue.Address)
            {
                Consumer = settlement?.Consumer,
                Attempt = settlement?.Attempt,
                DeliveryId = transportMessageId.ToString("D"),
                Broker = transport.Broker
            });

    private void ReportMoved(
        Guid transportMessageId,
        PostgresSettlement? settlement,
        Exception? exception,
        PostgresQueue errorQueue)
    {
        if (_observers is not { } observers)
        {
            return;
        }

        // The move updates the row in place, so the copy in the error queue has the same id.
        var deliveryId = transportMessageId.ToString("D");
        var envelope = settlement?.Envelope;

        observers.Report(
            new(MessageDeliveryKind.Enqueued, Envelope: envelope, Address: errorQueue.Address)
            {
                DeliveryId = deliveryId,
                Broker = transport.Broker
            });

        observers.Report(
            new(
                MessageDeliveryKind.DeadLettered,
                Envelope: envelope,
                Exception: exception,
                Address: errorQueue.Address)
            {
                Consumer = settlement?.Consumer,
                Attempt = settlement?.Attempt,
                DeliveryId = deliveryId,
                Broker = transport.Broker
            });
        ReportSettlement(MessageDeliveryKind.Acknowledged, transportMessageId, settlement);
    }

    private async Task ReleaseInterruptedMessagesAsync(ILogger logger)
    {
        if (_inPipeline.IsEmpty)
        {
            return;
        }

        try
        {
            var released = await transport.MessageStore
                .ReleaseLeasedMessagesAndReturnIdsAsync(
                    [.. _inPipeline.Keys],
                    _consumerId,
                    CancellationToken.None)
                .ConfigureAwait(false);

            foreach (var transportMessageId in released)
            {
                ReportSettlement(MessageDeliveryKind.Released, transportMessageId, settlement: null);
            }
        }
        catch (Exception ex)
        {
            logger.LeasedMessagesReleaseFailed(ex, Queue.Name);
        }

        _inPipeline.Clear();
    }

    private async Task MoveExhaustedMessagesAsync(ILogger logger, CancellationToken cancellationToken)
    {
        if (_errorQueue is not { } errorQueue)
        {
            return;
        }

        var moved = await transport.MessageStore
            .MoveExhaustedMessagesAsync(
                _maxBatchSize,
                Queue.Name,
                errorQueue.Name,
                transport.TimeProvider.GetUtcNow(),
                RunningIds(),
                cancellationToken)
            .ConfigureAwait(false);

        foreach (var message in moved)
        {
            var transportMessageId = message.Item.TransportMessageId;

            // The row is only parsed for the reports.
            if (_observers is not null)
            {
                var envelope = ReadMovedEnvelope(message, logger);
                var error = ReadMovedError(message, envelope, logger);
                var settlement = new PostgresSettlement { Envelope = envelope };
                ReportMoved(transportMessageId, settlement, error, errorQueue);
            }

            logger.MessageMovedToErrorQueue(transportMessageId, Queue.Name, errorQueue.Name);
        }

        if (moved.Count >= _maxBatchSize)
        {
            _signal!.Set();
        }
    }

    // A row that cannot be read is reported with what is known of it.
    private static MessageEnvelope? ReadMovedEnvelope(PostgresMovedMessage message, ILogger logger)
    {
        try
        {
            return PostgresMessageEnvelopeParser.Instance.Parse(message.Item);
        }
        catch (Exception ex)
        {
            logger.MovedMessageUnreadable(ex, message.Item.TransportMessageId);

            return message.MessageId is null
                ? null
                : new MessageEnvelope { MessageId = message.MessageId };
        }
    }

    private static RemoteErrorException? ReadMovedError(
        PostgresMovedMessage message,
        MessageEnvelope? envelope,
        ILogger logger)
    {
        if (message.LastError is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ErrorInfo>(message.LastError)
                is { ExceptionType: { } type } error
                    ? new RemoteErrorException(
                        type,
                        error.Message,
                        envelope?.MessageId,
                        envelope?.CorrelationId)
                    : null;
        }
        catch (JsonException ex)
        {
            logger.MovedMessageUnreadable(ex, message.Item.TransportMessageId);
            return null;
        }
    }

    private async Task UpdateTriggersAsync(CancellationToken cancellationToken)
    {
        var next = await transport.MessageStore
            .GetNextWakeUpAsync(Queue.Name, RunningIds(), cancellationToken)
            .ConfigureAwait(false);

        if (next.ScheduledTime is { } scheduledTime)
        {
            _scheduledTrigger = await ArmTriggerAsync(
                    _scheduledTrigger,
                    scheduledTime,
                    transport.TimeProvider)
                .ConfigureAwait(false);
        }

        var wasDue = _wasDue;
        _wasDue = next.Backoff <= TimeSpan.Zero;

        if (next.Backoff is not { } backoff)
        {
            return;
        }

        if (backoff <= TimeSpan.Zero)
        {
            if (!wasDue)
            {
                _signal!.Set();
                return;
            }

            // The read for it returned nothing: another consumer has the row locked, and the read
            // skips a locked row.
            backoff = s_lockedRowDelay;
        }

        // The database judges a backoff by its own clock, so the wait for it runs in real time.
        _backoffTrigger = await ArmTriggerAsync(
                _backoffTrigger,
                TimeProvider.System.GetUtcNow() + backoff,
                TimeProvider.System)
            .ConfigureAwait(false);
    }

    // Keeps a pending trigger that fires no later than the time, and replaces any other.
    private async ValueTask<PostgresDelayedTrigger> ArmTriggerAsync(
        PostgresDelayedTrigger? trigger,
        DateTimeOffset scheduledAt,
        TimeProvider timeProvider)
    {
        if (trigger is not null)
        {
            if (trigger.ScheduledAt <= scheduledAt && !trigger.IsSet)
            {
                return trigger;
            }

            await trigger.DisposeAsync().ConfigureAwait(false);
        }

        return new PostgresDelayedTrigger(scheduledAt, _signal!, timeProvider);
    }

    protected override async ValueTask OnStopAsync(
        IMessagingRuntimeContext context,
        CancellationToken cancellationToken)
    {
        _notificationSubscription?.Dispose();
        _notificationSubscription = null;

        if (_cts is not null)
        {
            await _cts.CancelAsync().ConfigureAwait(false);
        }

        if (_pollingTask is not null)
        {
            try
            {
                // The loop is already cancelled. The wait covers its unwinding and the release of its
                // leased messages, so it does not observe the stop token.
                await _pollingTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Proceed with cleanup
            }
            catch (OperationCanceledException)
            {
                // Expected during shutdown
            }

            _pollingTask = null;
        }

        _observers?.Report(
            new(MessageDeliveryKind.ReceiverStopped, Address: Queue.Address)
            {
                Broker = transport.Broker
            });

        if (_scheduledTrigger is not null)
        {
            await _scheduledTrigger.DisposeAsync().ConfigureAwait(false);
            _scheduledTrigger = null;
        }

        if (_backoffTrigger is not null)
        {
            await _backoffTrigger.DisposeAsync().ConfigureAwait(false);
            _backoffTrigger = null;
        }

        _cts?.Dispose();
        _cts = null;

        _signal?.Dispose();
        _signal = null;
    }
}

internal static partial class Logs
{
    [LoggerMessage(LogLevel.Error, "Persistent error in polling loop for queue {QueueName} ({Failures} consecutive failures).")]
    public static partial void PersistentPollingError(this ILogger logger, Exception exception, string queueName, int failures);

    [LoggerMessage(LogLevel.Warning, "Error in polling loop for queue {QueueName}, retrying in {Backoff}s.")]
    public static partial void PollingError(this ILogger logger, Exception exception, string queueName, int backoff);

    [LoggerMessage(LogLevel.Error, "Error processing message {TransportMessageId}.")]
    public static partial void MessageProcessingFailed(this ILogger logger, Exception exception, Guid transportMessageId);

    [LoggerMessage(LogLevel.Error, "Error releasing message {TransportMessageId}.")]
    public static partial void MessageReleaseFailed(this ILogger logger, Exception exception, Guid transportMessageId);

    [LoggerMessage(
        LogLevel.Error,
        "Message {TransportMessageId} reached its maximum delivery count in queue {QueueName} and was moved to "
            + "error queue {ErrorQueueName}.")]
    public static partial void MessageMovedToErrorQueue(
        this ILogger logger,
        Guid transportMessageId,
        string queueName,
        string errorQueueName);

    [LoggerMessage(
        LogLevel.Error,
        "Message {TransportMessageId} reached its maximum delivery count and stays in queue {QueueName} "
            + "without further deliveries, because the message could not be moved to an error queue.")]
    public static partial void MessageKeptAfterMaxDelivery(
        this ILogger logger,
        Guid transportMessageId,
        string queueName);

    [LoggerMessage(
        LogLevel.Warning,
        "Message {TransportMessageId} was moved to an error queue, but its row could not be read "
            + "completely.")]
    public static partial void MovedMessageUnreadable(
        this ILogger logger,
        Exception exception,
        Guid transportMessageId);

    [LoggerMessage(LogLevel.Error, "Error releasing the leased messages of queue {QueueName} while stopping.")]
    public static partial void LeasedMessagesReleaseFailed(this ILogger logger, Exception exception, string queueName);

    [LoggerMessage(LogLevel.Warning, "Database is unreachable for queue {QueueName}, waiting for connectivity to resume.")]
    public static partial void WaitingForDatabase(this ILogger logger, string queueName);
}
