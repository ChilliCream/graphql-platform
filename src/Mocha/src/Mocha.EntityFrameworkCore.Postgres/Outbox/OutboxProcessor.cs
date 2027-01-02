using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.ObjectPool;
using Mocha.Middlewares;
using Mocha.Scheduling;
using Npgsql;

namespace Mocha.Outbox;

/// <summary>
/// Continuously polls the Postgres outbox table and dispatches pending messages through the messaging
/// runtime, sending up to <see cref="PostgresOutboxOptions.MaxConcurrency"/> transactions at the same time and
/// the messages of one transaction one at a time in the order they were written. Messages with the same ordering
/// key are dispatched one at a time across transactions. A message that fails is dispatched again after a fixed
/// delay and holds back the later messages of its transaction and of its ordering key.
/// The polls and the retry delay run on the <see cref="TimeProvider"/> of the host.
/// </summary>
public sealed class PostgresOutboxProcessor
{
    private static readonly BoundedChannelOptions s_signalChannelOptions =
        new(1) { FullMode = BoundedChannelFullMode.DropWrite };

    private readonly ILogger<PostgresOutboxProcessor> _logger;
    private readonly IServiceProvider _services;
    private readonly IMessagingRuntime _runtime;
    private readonly IOutboxSignal _signal;
    private readonly ObjectPool<DispatchContext> _contextPool;
    private readonly PostgresMessageOutboxOptions _options;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="PostgresOutboxProcessor"/> class.
    /// </summary>
    /// <param name="logger">
    /// The logger used to record outbox processing diagnostics and errors.
    /// </param>
    /// <param name="services">
    /// The service provider used to create scoped services for each dispatched message.
    /// </param>
    /// <param name="runtime">
    /// The messaging runtime used to resolve message types and dispatch endpoints.
    /// </param>
    /// <param name="pools">
    /// The pool provider supplying reusable <see cref="DispatchContext"/> instances to reduce allocations.
    /// </param>
    /// <param name="signal">
    /// The signal used to wake the processor when new outbox messages are enqueued.
    /// </param>
    /// <param name="options">
    /// The outbox options containing the SQL queries and connection factory.
    /// </param>
    internal PostgresOutboxProcessor(
        ILogger<PostgresOutboxProcessor> logger,
        IServiceProvider services,
        IMessagingRuntime runtime,
        IMessagingPools pools,
        IOutboxSignal signal,
        PostgresMessageOutboxOptions options)
    {
        _logger = logger;
        _services = services;
        _runtime = runtime;
        _signal = signal;
        _contextPool = pools.DispatchContext;
        _options = options;
        _timeProvider = services.GetService<TimeProvider>() ?? TimeProvider.System;
    }

    /// <summary>
    /// Runs the outbox processing loop, dispatching pending messages and waiting
    /// until the next message is due or a signal is received.
    /// </summary>
    /// <param name="cancellationToken">A token that signals when the processor should stop.</param>
    public async Task ProcessAsync(CancellationToken cancellationToken)
    {
        using var stoppingCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var signals = Channel.CreateBounded<Signal>(s_signalChannelOptions);
        var poll = new PollSchedule(signals.Writer, _options.PollingInterval, _timeProvider);
        await using var pollDisposal = poll.ConfigureAwait(false);

        var tasks = new Task[_options.MaxConcurrency + 1];
        tasks[0] = ForwardSignalsAsync(signals.Writer, stoppingCts.Token);

        for (var i = 1; i < tasks.Length; i++)
        {
            tasks[i] = WorkAsync(signals, poll, stoppingCts.Token);
        }

        // One worker looks for messages that were pending before the first signal.
        signals.Writer.TryWrite(default);

        try
        {
            // A task ends only when the processor stops or the task fails, and either stops every task.
            await Task.WhenAny(tasks).ConfigureAwait(false);
            stoppingCts.TryCancel();
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task ForwardSignalsAsync(ChannelWriter<Signal> signals, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await _signal.WaitAsync(cancellationToken).ConfigureAwait(false);
            signals.TryWrite(default);
        }
    }

    private async Task WorkAsync(Channel<Signal> signals, PollSchedule poll, CancellationToken cancellationToken)
    {
        await foreach (var _ in signals.Reader
            .ReadAllAsync(cancellationToken)
            .ConfigureAwait(false))
        {
            var nextPollTime = await ProcessPendingAsync(signals.Writer, cancellationToken)
                .ConfigureAwait(false);

            // The next poll comes when the next message is due.
            if (nextPollTime is { } time)
            {
                poll.At(time);
            }
        }
    }

    private async ValueTask<DateTimeOffset?> ProcessPendingAsync(
        ChannelWriter<Signal> signals,
        CancellationToken cancellationToken)
    {
        var scope = _services.CreateAsyncScope();

        try
        {
            var connection = _options.CreateConnection(scope.ServiceProvider);
            await using var connectionDisposal = connection.ConfigureAwait(false);

            try
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // The worker skips this check and the next signal or poll looks again.
                _logger.OutboxWorkerSkipped(ex);

                return null;
            }

            while (true)
            {
                using var activity = OpenTelemetry.Source.StartActivity(
                    "Process Message Outbox",
                    ActivityKind.Consumer,
                    new ActivityContext());

                var result = await ProcessEventAsync(
                        connection,
                        null,
                        signals,
                        cancellationToken)
                    .ConfigureAwait(false);

                if (!result.WasProcessed)
                {
                    return result.NextPollTime;
                }

                cancellationToken.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            await scope.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<DateTimeOffset?> GetNextPollTimeAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        DateTimeOffset claimedAt,
        CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);
        command.Transaction = transaction;
        command.CommandText = _options.Queries.NextDueTime;
        await command.PrepareAsync(cancellationToken).ConfigureAwait(false);

        if (await command
            .ExecuteScalarAsync(cancellationToken)
            .ConfigureAwait(false) is not DateTime dueTime)
        {
            return null;
        }

        // The claim did not return the transaction that is due, so another instance holds it.
        return dueTime <= claimedAt
            ? _timeProvider.GetUtcNow() + _options.HeldMessagePollingInterval
            : new DateTimeOffset(dueTime);
    }

    /// <summary>
    /// Sends the pending messages of one transaction in the order they were written, up to the first message that
    /// waits for its ordering key. Returns <c>false</c> when the processor has to look for messages: a send failed,
    /// the call was cancelled, a message waits for its ordering key, or a message with an ordering key was sent
    /// that another transaction can wait for. Returns <c>true</c> otherwise.
    /// </summary>
    internal async Task<bool> DispatchTransactionAsync(
        NpgsqlConnection connection,
        Guid transactionId,
        CancellationToken cancellationToken)
    {
        var handledOrderedMessage = false;

        try
        {
            while (true)
            {
                var result = await ProcessEventAsync(
                        connection,
                        transactionId,
                        null,
                        cancellationToken)
                    .ConfigureAwait(false);

                handledOrderedMessage |= result.HandledOrderedMessage;

                if (result.SendFailed || result.IsWaiting || cancellationToken.IsCancellationRequested)
                {
                    return false;
                }

                if (result.Rows == 0 && !handledOrderedMessage)
                {
                    // The claim skips a first message that waits for its ordering key.
                    return !await HasOrderedEventsAsync(connection, transactionId, cancellationToken)
                        .ConfigureAwait(false);
                }

                if (result.Rows < PostgresMessageOutboxQueries.BatchSize)
                {
                    return !handledOrderedMessage;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private async Task<bool> HasOrderedEventsAsync(
        NpgsqlConnection connection,
        Guid transactionId,
        CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);
        command.CommandText = _options.Queries.HasOrderedTransactionEvents;
        command.Parameters.AddWithValue("@TransactionId", transactionId);
        await command.PrepareAsync(cancellationToken).ConfigureAwait(false);

        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
    }

    private async Task<EventResult> ProcessEventAsync(
        NpgsqlConnection connection,
        Guid? claimTransactionId,
        ChannelWriter<Signal>? signals,
        CancellationToken cancellationToken)
    {
        using var activity = OpenTelemetry.Source.StartActivity(
            "Process Message Outbox Event",
            ActivityKind.Producer,
            new ActivityContext());

        var transaction = await connection
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var transactionDisposal = transaction.ConfigureAwait(false);

        try
        {
            // The claim and the query for the next poll judge the rows by the same time.
            var now = _timeProvider.GetUtcNow();
            Guid? transactionId = null;
            var lastHandledId = Guid.Empty;
            var failedId = Guid.Empty;
            var failedAttempt = 0;
            var handled = 0;
            var rows = 0;
            DateTimeOffset? retryAt = null;
            var isWaiting = false;
            var handledOrderedMessage = false;

            // Lock the first message of a transaction, count an attempt for it and load the batch
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.Transaction = transaction;

                if (claimTransactionId is { } claimedTransactionId)
                {
                    command.CommandText = _options.Queries.ProcessTransactionEvent;
                    command.Parameters.AddWithValue("@TransactionId", claimedTransactionId);
                }
                else
                {
                    command.CommandText = _options.Queries.ProcessEvent;
                }

                command.Parameters.AddTimestamp("@now", now);

                await command.PrepareAsync(cancellationToken).ConfigureAwait(false);

                var reader = await command
                    .ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                await using var readerDisposal = reader.ConfigureAwait(false);

                try
                {
                    while (!cancellationToken.IsCancellationRequested
                        && await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        rows++;

                        var id = reader.GetGuid(0);

                        if (rows == 1)
                        {
                            transactionId = reader.IsDBNull(2) ? null : reader.GetGuid(2);

                            // Another worker looks for the next transaction.
                            signals?.TryWrite(default);
                        }

                        if (reader.GetBoolean(5))
                        {
                            // The message is sent after the older message with its ordering key.
                            isWaiting = true;
                            break;
                        }

                        var attempt = reader.GetInt32(3);
                        var envelope = Serializer.ReadMessageEnvelopeSafe(reader, 1, _logger);

                        retryAt = await TryDispatchAsync(
                                id,
                                envelope,
                                transactionId,
                                attempt,
                                cancellationToken)
                            .ConfigureAwait(false);

                        if (retryAt is not null)
                        {
                            failedId = id;
                            failedAttempt = attempt;
                            break;
                        }

                        lastHandledId = id;
                        handledOrderedMessage |= reader.GetBoolean(4);
                        handled++;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // Shutdown stops the batch, the completion below keeps the progress.
                }
            }

            if (retryAt is null && handled == 0 && cancellationToken.IsCancellationRequested)
            {
                // The attempt counted for the first message is released.
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);

                return new EventResult(true, null, rows, false, false, false);
            }

            if (rows == 0)
            {
                // The claim of one transaction has no next poll.
                DateTimeOffset? nextPollTime = null;

                if (claimTransactionId is null)
                {
                    nextPollTime = await GetNextPollTimeAsync(
                            connection,
                            transaction,
                            now,
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                await CommitAsync(transaction).ConfigureAwait(false);

                return new EventResult(false, nextPollTime, 0, false, false, false);
            }

            // Progress is kept on shutdown, so the completion statements ignore the cancellation token.
            if (handled > 0)
            {
                if (transactionId is { } handledTransactionId)
                {
                    await DeleteTransactionEventsAsync(
                            connection,
                            handledTransactionId,
                            lastHandledId,
                            transaction,
                            CancellationToken.None)
                        .ConfigureAwait(false);
                }
                else
                {
                    await DeleteEventAsync(
                            connection,
                            lastHandledId,
                            transaction,
                            CancellationToken.None)
                        .ConfigureAwait(false);
                }
            }

            if (retryAt is { } dueTime)
            {
                await RescheduleEventAsync(
                        connection,
                        failedId,
                        failedAttempt,
                        dueTime,
                        transaction,
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }

            // The transaction is committed after a failure too, so that the incremented attempt count and the
            // new due time are stored and the loop continues with the next transaction.
            await CommitAsync(transaction).ConfigureAwait(false);

            return new EventResult(
                true,
                null,
                rows,
                retryAt is not null,
                isWaiting,
                handledOrderedMessage);
        }
        catch (Exception ex)
        {
            // Log only - the transaction is rolled back when it is disposed
            _logger.UnexpectedErrorWhileProcessingOutboxEvent(ex);
            throw;
        }
    }

    private static async Task CommitAsync(NpgsqlTransaction transaction)
    {
        try
        {
            await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Commit failed (e.g., connection lost). Attempt rollback.
            // If commit actually succeeded server-side, the sent messages are deleted and the
            // rest stays with times_sent incremented - safe, just causes a retry.
            try
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                /* swallow */
            }
        }
    }

    /// <summary>
    /// Dispatches the message and reports what became of its row. Returns <c>null</c> when the
    /// message can be deleted because it was sent, handed to the scheduled message store or has
    /// expired, and otherwise the time at which the message that stays in the outbox is retried.
    /// </summary>
    private async ValueTask<DateTimeOffset?> TryDispatchAsync(
        Guid id,
        MessageEnvelope? envelope,
        Guid? transactionId,
        int attempt,
        CancellationToken cancellationToken)
    {
        if (envelope is null)
        {
            _logger.CouldNotDeserializeMessageBody(id);
            LogIfRepeatedlyFailed(id, null, attempt);

            return ReportRelayFailed(
                id,
                null,
                transactionId,
                ThrowHelper.OutboxEnvelopeUnreadable(id));
        }

        if (envelope.DeliverBy is { } deadline && deadline <= _timeProvider.GetUtcNow())
        {
            _runtime.GetDeliveryObservers()?.Report(
                new(MessageDeliveryKind.Expired, Envelope: envelope) { OutboxRowId = id });
            _logger.OutboxMessageExpired(id);
            ReportRelayed(id, envelope, transactionId);

            return null;
        }

        var endpoint = ResolveDispatchEndpoint(envelope);

        if (endpoint is null)
        {
            _logger.CouldNotDetermineDestination(id, envelope.DestinationAddress);
            LogIfRepeatedlyFailed(id, envelope, attempt);

            return ReportRelayFailed(
                id,
                envelope,
                transactionId,
                ThrowHelper.OutboxDestinationUnresolved(id, envelope.DestinationAddress));
        }

        try
        {
            await SendAsync(id, envelope, endpoint, cancellationToken).ConfigureAwait(false);
            ReportRelayed(id, envelope, transactionId);

            return null;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.OutboxDispatchFailed(
                ex,
                id,
                envelope.MessageId,
                envelope.MessageType,
                envelope.DestinationAddress,
                attempt);
            LogIfRepeatedlyFailed(id, envelope, attempt);

            return ReportRelayFailed(id, envelope, transactionId, ex);
        }
    }

    private void ReportRelayed(Guid id, MessageEnvelope envelope, Guid? transactionId)
        => _runtime.GetDeliveryObservers()?.Report(
            new(MessageDeliveryKind.OutboxRelayed, Envelope: envelope, TransactionId: transactionId)
            {
                OutboxRowId = id
            });

    // Reports the failure and returns the time at which the message is retried.
    private DateTimeOffset ReportRelayFailed(
        Guid id,
        MessageEnvelope? envelope,
        Guid? transactionId,
        Exception exception)
    {
        var delay = TimeSpan.FromSeconds(PostgresMessageOutboxQueries.RetryDelaySeconds);
        var dueTime = _timeProvider.GetUtcNow() + delay;

        _runtime.GetDeliveryObservers()?.Report(
            new(
                MessageDeliveryKind.OutboxRelayFailed,
                Envelope: envelope,
                Exception: exception,
                TransactionId: transactionId,
                Delay: delay)
            {
                OutboxRowId = id,
                Parked = ParkedDeliveryKind.OutboxRelay,
                DueTime = dueTime
            });

        return dueTime;
    }

    private void LogIfRepeatedlyFailed(Guid id, MessageEnvelope? envelope, int timesSent)
    {
        if (timesSent % _options.CriticalAttemptInterval == 0)
        {
            _logger.OutboxMessageFailedRepeatedly(
                id,
                envelope?.MessageId,
                envelope?.MessageType,
                envelope?.DestinationAddress,
                timesSent);
        }
    }

    /// <summary>
    /// A request for one worker to look for pending messages.
    /// </summary>
    private readonly struct Signal;

    /// <summary>
    /// Signals a worker each polling interval, and once earlier when the next message is due sooner.
    /// </summary>
    private sealed class PollSchedule : IAsyncDisposable
    {
        private readonly object _lock = new();
        private readonly ChannelWriter<Signal> _signals;
        private readonly TimeSpan _pollingInterval;
        private readonly TimeProvider _timeProvider;
        private readonly ITimer _timer;

        // The time of the early poll that the timer is armed for, or the maximum when there is none.
        private DateTimeOffset _pendingTime = DateTimeOffset.MaxValue;

        public PollSchedule(
            ChannelWriter<Signal> signals,
            TimeSpan pollingInterval,
            TimeProvider timeProvider)
        {
            _signals = signals;
            _pollingInterval = pollingInterval;
            _timeProvider = timeProvider;
            _timer = timeProvider.CreateTimer(
                static state => ((PollSchedule)state!).OnElapsed(),
                this,
                pollingInterval,
                pollingInterval);
        }

        /// <summary>
        /// Signals a worker at <paramref name="time"/>, and at once when that time has come.
        /// An earlier pending poll is kept, and a time that is not sooner than a polling interval
        /// is left to the periodic poll.
        /// </summary>
        public void At(DateTimeOffset time)
        {
            lock (_lock)
            {
                var delay = time - _timeProvider.GetUtcNow();

                if (delay > TimeSpan.Zero)
                {
                    // Another worker can come with a later time from an older look at the table.
                    if (delay >= _pollingInterval || time >= _pendingTime)
                    {
                        return;
                    }

                    _pendingTime = time;
                    _timer.Change(delay, _pollingInterval);

                    // The clock can have moved before the timer was armed, which then fires late.
                    var remaining = time - _timeProvider.GetUtcNow();

                    if (remaining > TimeSpan.Zero)
                    {
                        // The second arming counts from the moved clock.
                        if (remaining < delay)
                        {
                            _timer.Change(remaining, _pollingInterval);
                        }

                        return;
                    }

                    _pendingTime = DateTimeOffset.MaxValue;
                }

                _signals.TryWrite(default);
            }
        }

        public ValueTask DisposeAsync() => _timer.DisposeAsync();

        private void OnElapsed()
        {
            lock (_lock)
            {
                // A timer can fire shortly before its time. The poll that follows arms it again.
                _pendingTime = DateTimeOffset.MaxValue;
            }

            _signals.TryWrite(default);
        }
    }

    private readonly record struct EventResult(
        bool WasProcessed,
        DateTimeOffset? NextPollTime,
        int Rows,
        bool SendFailed,
        bool IsWaiting,
        bool HandledOrderedMessage);

    private DispatchEndpoint? ResolveDispatchEndpoint(MessageEnvelope envelope)
    {
        return envelope.Headers?.IsReplyOrFault() ?? false
            ? GetReplyDispatchEndpoint(envelope.DestinationAddress)
            : GetDispatchEndpoint(envelope.DestinationAddress);
    }

    private DispatchEndpoint? GetReplyDispatchEndpoint(string? destinationAddress)
    {
        try
        {
            if (!Uri.TryCreate(destinationAddress, UriKind.Absolute, out var uri))
            {
                return null;
            }

            return _runtime.GetTransport(uri)?.ReplyDispatchEndpoint;
        }
        catch
        {
            return null;
        }
    }

    private DispatchEndpoint? GetDispatchEndpoint(string? destinationAddress)
    {
        try
        {
            if (destinationAddress is null
                || !Uri.TryCreate(destinationAddress, UriKind.Absolute, out var uri))
            {
                return null;
            }

            return _runtime.GetDispatchEndpoint(uri);
        }
        catch
        {
            return null;
        }
    }

    private async ValueTask SendAsync(
        Guid id,
        MessageEnvelope envelope,
        DispatchEndpoint endpoint,
        CancellationToken cancellationToken)
    {
        Activity? activity = null;
        var traceparent = envelope.Headers?.Get(MessageHeaders.Traceparent);

        if (!string.IsNullOrEmpty(traceparent))
        {
            var tracestate = envelope.Headers?.Get(MessageHeaders.Tracestate);
            if (ActivityContext.TryParse(traceparent, tracestate, out var parentContext))
            {
                activity = OpenTelemetry.Source.CreateActivity(
                    "outbox send",
                    ActivityKind.Client,
                    parentContext);

                activity?.SetMessageId(envelope.MessageId);

                activity?.Start();
            }
        }

        var context = _contextPool.Get();
        try
        {
            var scope = _services.CreateAsyncScope();

            try
            {
                var messageType = _runtime.GetMessageType(envelope.MessageType);
                context.Initialize(
                    scope.ServiceProvider,
                    endpoint,
                    _runtime,
                    messageType,
                    cancellationToken);

                context.Envelope = envelope;

                if (envelope.ScheduledTime is { } scheduledTime
                    && scheduledTime > _timeProvider.GetUtcNow())
                {
                    context.ScheduledTime = scheduledTime;
                    var token = await context
                        .GetScheduledMessageStore()
                        .PersistAsync(context, cancellationToken)
                        .ConfigureAwait(false);
                    _runtime.ReportDelivery(
                        new(MessageDeliveryKind.Scheduled, context, context.Envelope, Token: token)
                        {
                            OutboxRowId = id
                        });
                }
                else
                {
                    await endpoint.DispatchInternalAsync(context).ConfigureAwait(false);
                }
            }
            finally
            {
                await scope.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            activity?.AddException(ex);
            activity?.SetStatus(ActivityStatusCode.Error);
            throw;
        }
        finally
        {
            _contextPool.Return(context);
            activity?.Dispose();
        }
    }

    private async Task DeleteEventAsync(
        NpgsqlConnection connection,
        Guid eventId,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);
        command.CommandText = _options.Queries.DeleteEvent;
        command.Connection = connection;
        command.Transaction = transaction;
        command.Parameters.AddWithValue("@EventId", eventId);

        await command.PrepareAsync(cancellationToken).ConfigureAwait(false);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task DeleteTransactionEventsAsync(
        NpgsqlConnection connection,
        Guid transactionId,
        Guid lastEventId,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);
        command.CommandText = _options.Queries.DeleteTransactionEvents;
        command.Connection = connection;
        command.Transaction = transaction;
        command.Parameters.AddWithValue("@TransactionId", transactionId);
        command.Parameters.AddWithValue("@LastEventId", lastEventId);

        await command.PrepareAsync(cancellationToken).ConfigureAwait(false);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task RescheduleEventAsync(
        NpgsqlConnection connection,
        Guid eventId,
        int attempt,
        DateTimeOffset dueTime,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);
        command.CommandText = _options.Queries.RescheduleEvent;
        command.Connection = connection;
        command.Transaction = transaction;
        command.Parameters.AddWithValue("@EventId", eventId);
        command.Parameters.AddWithValue("@TimesSent", attempt);
        command.Parameters.AddTimestamp("@DueTime", dueTime);

        await command.PrepareAsync(cancellationToken).ConfigureAwait(false);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

internal static partial class Logs
{
    [LoggerMessage(
        1,
        LogLevel.Warning,
        "Could not deserialize message body for message with ID {Id}. The message will be retried.")]
    public static partial void CouldNotDeserializeMessageBody(this ILogger logger, Guid id);

    [LoggerMessage(2, LogLevel.Error, "Message with ID {Id} was not an event request.")]
    public static partial void SendMessageWasNotAnEventRequest(this ILogger logger, Guid id);

    [LoggerMessage(
        3,
        LogLevel.Warning,
        "Could not resolve a dispatch endpoint for the destination {DestinationAddress} of message with ID {Id}. The message will be retried.")]
    public static partial void CouldNotDetermineDestination(this ILogger logger, Guid id, string? destinationAddress);

    [LoggerMessage(5, LogLevel.Error, "An unexpected error occurred while processing outbox event")]
    public static partial void UnexpectedErrorWhileProcessingOutboxEvent(this ILogger logger, Exception exception);

    [LoggerMessage(
        7,
        LogLevel.Critical,
        "Outbox message {Id} (message ID {MessageId}, type {MessageType}) to {DestinationAddress} failed on attempt {Attempt}. The message is retried.")]
    public static partial void OutboxMessageFailedRepeatedly(
        this ILogger logger,
        Guid id,
        string? messageId,
        string? messageType,
        string? destinationAddress,
        int attempt);

    [LoggerMessage(8, LogLevel.Information, "Expired outbox message with ID {Id} was discarded.")]
    public static partial void OutboxMessageExpired(this ILogger logger, Guid id);

    [LoggerMessage(
        9,
        LogLevel.Error,
        "The dispatch of outbox message {Id} (message ID {MessageId}, type {MessageType}) to {DestinationAddress} failed on attempt {Attempt}. The message is retried.")]
    public static partial void OutboxDispatchFailed(
        this ILogger logger,
        Exception exception,
        Guid id,
        string? messageId,
        string? messageType,
        string? destinationAddress,
        int attempt);

    [LoggerMessage(
        10,
        LogLevel.Warning,
        "Outbox worker could not open a database connection and skipped this check.")]
    public static partial void OutboxWorkerSkipped(this ILogger logger, Exception exception);
}

file static class Serializer
{
    public static MessageEnvelope? ReadMessageEnvelopeSafe(NpgsqlDataReader reader, int ordinal, ILogger logger)
    {
        try
        {
            return MessageEnvelopeReader.Parse(reader.GetFieldValue<ReadOnlyMemory<byte>>(ordinal));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error reading message envelope");
            return null;
        }
    }

    public static void TryCancel(this CancellationTokenSource cts)
    {
        try
        {
            cts.Cancel();
        }
        catch
        {
            // ignore
        }
    }
}
