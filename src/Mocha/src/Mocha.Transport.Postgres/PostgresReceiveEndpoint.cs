using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
/// the signal is set to trigger an immediate read. Messages are read in batches and each
/// message is processed individually via <see cref="ReceiveEndpoint.ExecuteAsync"/>.
/// Successfully processed messages are deleted; faulted messages are released back to the queue.
/// </remarks>
public sealed class PostgresReceiveEndpoint(PostgresMessagingTransport transport)
    : ReceiveEndpoint<PostgresReceiveEndpointConfiguration>(transport)
{
    private MessageDeliveryObservers? _observers;
    private int _maxBatchSize;
    private int _maxConcurrency;
    private readonly Guid _consumerId = Guid.NewGuid();

    /// <summary>
    /// Gets the PostgreSQL queue this endpoint is consuming from.
    /// </summary>
    public PostgresQueue Queue { get; private set; } = null!;

    /// <summary>
    /// Held while this endpoint reads, runs or moves messages of its queue. Whoever holds it
    /// instead knows that the endpoint has none of them in memory.
    /// </summary>
    internal SemaphoreSlim QueueGate { get; } = new(1, 1);

    /// <inheritdoc />
    public override bool SupportsRedelivery => true;

    private CancellationTokenSource? _cts;
    private Task? _pollingTask;
    private IDisposable? _notificationSubscription;
    private AsyncAutoResetEvent? _signal;
    private PostgresDelayedTrigger? _scheduledTrigger;
    private PostgresDelayedTrigger? _backoffTrigger;
    private PostgresQueue? _errorQueue;

    protected override void OnInitialize(
        IMessagingConfigurationContext context,
        PostgresReceiveEndpointConfiguration configuration)
    {
        if (configuration.QueueName is null)
        {
            throw new InvalidOperationException("Queue name is required");
        }

        _maxBatchSize = configuration.MaxBatchSize ?? PostgresReceiveEndpointConfiguration.Defaults.MaxBatchSize;
        _maxConcurrency = configuration.MaxConcurrency ?? ReceiveEndpointConfiguration.Defaults.MaxConcurrency;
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

        transport.AddReceiver(Queue.Name);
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
                    await QueueGate.WaitAsync(cancellationToken).ConfigureAwait(false);

                    try
                    {
                        hasMore = await ProcessBatchAsync(logger, cancellationToken)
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
            }
        }
    }

    /// <summary>
    /// Reads and runs one batch, and returns whether the queue may hold more messages.
    /// </summary>
    private async Task<bool> ProcessBatchAsync(ILogger logger, CancellationToken cancellationToken)
    {
        using var batch = await transport.MessageStore
            .ReadMessagesAsync(
                _maxBatchSize,
                Queue.Name,
                _consumerId,
                cancellationToken)
            .ConfigureAwait(false);

        if (batch.Count == 0)
        {
            return false;
        }

        try
        {
            await Parallel
                .ForEachAsync(
                    batch.Messages,
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = _maxConcurrency,
                        CancellationToken = cancellationToken
                    },
                    (message, ct) => new ValueTask(ProcessMessageAsync(message, logger, ct)))
                .ConfigureAwait(false);
        }
        finally
        {
            if (cancellationToken.IsCancellationRequested)
            {
                await ReleaseLeasedMessagesAsync(batch, logger).ConfigureAwait(false);
            }
        }

        // If we got a full batch, there may be more messages
        return batch.Count >= _maxBatchSize;
    }

    private async Task ProcessMessageAsync(
        PostgresMessageItem message,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var settlement = _observers is null ? null : new StrongBox<MessageEnvelope?>();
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
            // together with the rest of the batch, which also undoes its delivery count bump.
            return;
        }
        catch (Exception ex)
        {
            await ReleaseFailedMessageAsync(message, ex, logger, settlement?.Value).ConfigureAwait(false);
            return;
        }

        try
        {
            // The message was handled, so it is deleted even when the endpoint is stopping.
            await transport.MessageStore
                .DeleteMessageAsync(message.TransportMessageId, CancellationToken.None)
                .ConfigureAwait(false);
            ReportSettlement(
                MessageDeliveryKind.Acknowledged,
                message.TransportMessageId,
                settlement?.Value);
        }
        catch (Exception ex)
        {
            ReportSettlement(
                MessageDeliveryKind.SettlementFailed,
                message.TransportMessageId,
                settlement?.Value,
                ex);
            await ReleaseFailedMessageAsync(message, ex, logger, settlement?.Value).ConfigureAwait(false);
        }
    }

    private async Task ReleaseFailedMessageAsync(
        PostgresMessageItem message,
        Exception exception,
        ILogger logger,
        MessageEnvelope? envelope)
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
                        DateTimeOffset.UtcNow,
                        CancellationToken.None)
                    .ConfigureAwait(false))
            {
                ReportMoved(message.TransportMessageId, envelope, exception, errorQueue);
                logger.MessageMovedToErrorQueue(message.TransportMessageId, Queue.Name, errorQueue.Name);
                return;
            }

            await transport.MessageStore
                .ReleaseMessageAsync(message.TransportMessageId, errorInfo, CancellationToken.None)
                .ConfigureAwait(false);
            ReportSettlement(
                MessageDeliveryKind.Released,
                message.TransportMessageId,
                envelope,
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
                envelope,
                releaseEx);
            logger.MessageReleaseFailed(releaseEx, message.TransportMessageId);
        }
    }

    private void ReportSettlement(
        MessageDeliveryKind kind,
        Guid transportMessageId,
        MessageEnvelope? envelope,
        Exception? exception = null)
        => _observers?.Report(
            new(kind, Envelope: envelope, Exception: exception, Address: Queue.Address)
            {
                DeliveryId = transportMessageId.ToString("D"),
                Broker = transport.Broker
            });

    private void ReportMoved(
        Guid transportMessageId,
        MessageEnvelope? envelope,
        Exception? exception,
        PostgresQueue errorQueue)
    {
        if (_observers is not { } observers)
        {
            return;
        }

        // The move updates the row in place, so the copy in the error queue has the same id.
        var deliveryId = transportMessageId.ToString("D");

        if (envelope is not null && transport.ReportsEnqueued(errorQueue.Name))
        {
            observers.Report(
                new(MessageDeliveryKind.Enqueued, Envelope: envelope, Address: errorQueue.Address)
                {
                    DeliveryId = deliveryId,
                    Broker = transport.Broker
                });
        }

        observers.Report(
            new(
                MessageDeliveryKind.DeadLettered,
                Envelope: envelope,
                Exception: exception,
                Address: errorQueue.Address)
            {
                DeliveryId = deliveryId,
                Broker = transport.Broker
            });
        ReportSettlement(MessageDeliveryKind.Acknowledged, transportMessageId, envelope);
    }

    private async Task ReleaseLeasedMessagesAsync(PostgresMessageBatch batch, ILogger logger)
    {
        var transportMessageIds = new Guid[batch.Count];
        for (var i = 0; i < transportMessageIds.Length; i++)
        {
            transportMessageIds[i] = batch.Messages[i].TransportMessageId;
        }

        try
        {
            var released = await transport.MessageStore
                .ReleaseLeasedMessagesAndReturnIdsAsync(
                    transportMessageIds,
                    _consumerId,
                    CancellationToken.None)
                .ConfigureAwait(false);

            foreach (var transportMessageId in released)
            {
                ReportSettlement(MessageDeliveryKind.Released, transportMessageId, envelope: null);
            }
        }
        catch (Exception ex)
        {
            logger.LeasedMessagesReleaseFailed(ex, Queue.Name);
        }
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
                DateTimeOffset.UtcNow,
                cancellationToken)
            .ConfigureAwait(false);

        foreach (var message in moved)
        {
            var envelope = message.MessageId is null
                ? null
                : new MessageEnvelope { MessageId = message.MessageId };
            ReportMoved(message.TransportMessageId, envelope, exception: null, errorQueue);
            logger.MessageMovedToErrorQueue(message.TransportMessageId, Queue.Name, errorQueue.Name);
        }

        if (moved.Count >= _maxBatchSize)
        {
            _signal!.Set();
        }
    }

    private async Task UpdateTriggersAsync(CancellationToken cancellationToken)
    {
        var next = await transport.MessageStore
            .GetNextWakeUpAsync(Queue.Name, cancellationToken)
            .ConfigureAwait(false);

        if (next.ScheduledTime is { } scheduledTime)
        {
            _scheduledTrigger = await ArmTriggerAsync(
                    _scheduledTrigger,
                    scheduledTime,
                    transport.TimeProvider)
                .ConfigureAwait(false);
        }

        if (next.Backoff is not { } backoff)
        {
            return;
        }

        if (backoff <= TimeSpan.Zero)
        {
            _signal!.Set();
            return;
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

        transport.RemoveReceiver(Queue.Name);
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

    [LoggerMessage(LogLevel.Error, "Error releasing the leased messages of queue {QueueName} while stopping.")]
    public static partial void LeasedMessagesReleaseFailed(this ILogger logger, Exception exception, string queueName);

    [LoggerMessage(LogLevel.Warning, "Database is unreachable for queue {QueueName}, waiting for connectivity to resume.")]
    public static partial void WaitingForDatabase(this ILogger logger, string queueName);
}
