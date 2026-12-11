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
/// the messages of one transaction one at a time in the order they were written. A message that fails is
/// dispatched again after a fixed delay and holds back the later messages of its transaction.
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
        await using var poll = new PollSchedule(signals.Writer, _options.PollingInterval);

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
            await Task.WhenAny(tasks);
            stoppingCts.TryCancel();
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task ForwardSignalsAsync(ChannelWriter<Signal> signals, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await _signal.WaitAsync(cancellationToken);
            signals.TryWrite(default);
        }
    }

    private async Task WorkAsync(Channel<Signal> signals, PollSchedule poll, CancellationToken cancellationToken)
    {
        await foreach (var _ in signals.Reader.ReadAllAsync(cancellationToken))
        {
            var nextPollingInterval = await ProcessPendingAsync(signals.Writer, cancellationToken);

            // The next poll comes when the next message is due.
            if (nextPollingInterval is { } interval && interval < _options.PollingInterval)
            {
                poll.NextIn(interval);
            }
        }
    }

    private async ValueTask<TimeSpan?> ProcessPendingAsync(
        ChannelWriter<Signal> signals,
        CancellationToken cancellationToken)
    {
        await using var scope = _services.CreateAsyncScope();
        await using var connection = _options.CreateConnection(scope.ServiceProvider);

        try
        {
            await connection.OpenAsync(cancellationToken);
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
                cancellationToken);

            if (!result.WasProcessed)
            {
                return result.NextPollingInterval;
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private async Task<TimeSpan?> GetNextPollingIntervalAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = _options.Queries.NextPollingInterval;
        await command.PrepareAsync(cancellationToken);

        if (await command.ExecuteScalarAsync(cancellationToken) is not double secondsUntilDue)
        {
            return null;
        }

        // The claim did not return the transaction that is due, so another instance holds it.
        return secondsUntilDue <= 0 ? _options.HeldMessagePollingInterval : TimeSpan.FromSeconds(secondsUntilDue);
    }

    /// <summary>
    /// Sends the pending messages of one transaction in the order they were written. Returns <c>false</c> when
    /// a send failed or the call was cancelled, and <c>true</c> otherwise.
    /// </summary>
    internal async Task<bool> DispatchTransactionAsync(
        NpgsqlConnection connection,
        Guid transactionId,
        CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                var result = await ProcessEventAsync(
                    connection,
                    transactionId,
                    null,
                    cancellationToken);

                if (result.SendFailed || cancellationToken.IsCancellationRequested)
                {
                    return false;
                }

                if (result.Rows < PostgresMessageOutboxQueries.BatchSize)
                {
                    return true;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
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

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        try
        {
            Guid? transactionId = null;
            var lastHandledId = Guid.Empty;
            var failedId = Guid.Empty;
            var failedAttempt = 0;
            var handled = 0;
            var rows = 0;
            var failed = false;

            // Lock the first message of a transaction, count an attempt for it and load the batch
            await using (var command = connection.CreateCommand())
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

                await command.PrepareAsync(cancellationToken);

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                try
                {
                    while (!cancellationToken.IsCancellationRequested && await reader.ReadAsync(cancellationToken))
                    {
                        rows++;

                        var id = reader.GetGuid(0);

                        if (rows == 1)
                        {
                            transactionId = reader.IsDBNull(2) ? null : reader.GetGuid(2);

                            // Another worker looks for the next transaction.
                            signals?.TryWrite(default);
                        }

                        var attempt = reader.GetInt32(3);
                        var envelope = Serializer.ReadMessageEnvelopeSafe(reader, 1, _logger);

                        if (!await TryDispatchAsync(id, envelope, attempt, cancellationToken))
                        {
                            failed = true;
                            failedId = id;
                            failedAttempt = attempt;
                            break;
                        }

                        lastHandledId = id;
                        handled++;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // Shutdown stops the batch, the completion below keeps the progress.
                }
            }

            if (!failed && handled == 0 && cancellationToken.IsCancellationRequested)
            {
                // The attempt counted for the first message is released.
                await transaction.RollbackAsync(CancellationToken.None);

                return EventResult.Processed(rows, failed);
            }

            if (rows == 0)
            {
                // The claim of one transaction has no polling interval.
                TimeSpan? nextPollingInterval = null;

                if (claimTransactionId is null)
                {
                    // The interval is read in the transaction of the claim, so that both see the same time.
                    nextPollingInterval = await GetNextPollingIntervalAsync(connection, transaction, cancellationToken);
                }

                await CommitAsync(transaction);

                return new EventResult(false, nextPollingInterval, 0, false);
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
                        CancellationToken.None);
                }
                else
                {
                    await DeleteEventAsync(connection, lastHandledId, transaction, CancellationToken.None);
                }
            }

            if (failed)
            {
                await RescheduleEventAsync(connection, failedId, failedAttempt, transaction, CancellationToken.None);
            }

            // The transaction is committed after a failure too, so that the incremented attempt count and the
            // new due time are stored and the loop continues with the next transaction.
            await CommitAsync(transaction);

            return EventResult.Processed(rows, failed);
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
            await transaction.CommitAsync(CancellationToken.None);
        }
        catch
        {
            // Commit failed (e.g., connection lost). Attempt rollback.
            // If commit actually succeeded server-side, the sent messages are deleted and the
            // rest stays with times_sent incremented - safe, just causes a retry.
            try
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
            catch
            {
                /* swallow */
            }
        }
    }

    /// <summary>
    /// Dispatches the message. Returns <c>true</c> when the message can be deleted because it was sent or has
    /// expired, and <c>false</c> when it stays in the outbox and is retried after the retry delay.
    /// </summary>
    private async ValueTask<bool> TryDispatchAsync(
        Guid id,
        MessageEnvelope? envelope,
        int attempt,
        CancellationToken cancellationToken)
    {
        if (envelope is null)
        {
            _logger.CouldNotDeserializeMessageBody(id);
            LogIfRepeatedlyFailed(id, null, attempt);

            return false;
        }

        if (envelope.DeliverBy is { } deadline && deadline <= _timeProvider.GetUtcNow())
        {
            _logger.OutboxMessageExpired(id);

            return true;
        }

        var endpoint = ResolveDispatchEndpoint(envelope);

        if (endpoint is null)
        {
            _logger.CouldNotDetermineDestination(id, envelope.DestinationAddress);
            LogIfRepeatedlyFailed(id, envelope, attempt);

            return false;
        }

        try
        {
            await SendAsync(envelope, endpoint, cancellationToken);

            return true;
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

            return false;
        }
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
        private readonly Timer _timer;
        private readonly TimeSpan _pollingInterval;

        public PollSchedule(ChannelWriter<Signal> signals, TimeSpan pollingInterval)
        {
            _pollingInterval = pollingInterval;
            _timer = new Timer(
                static state => ((ChannelWriter<Signal>)state!).TryWrite(default),
                signals,
                pollingInterval,
                pollingInterval);
        }

        /// <summary>
        /// Replaces the pending poll with one after <paramref name="delay"/>.
        /// </summary>
        public void NextIn(TimeSpan delay) => _timer.Change(delay, _pollingInterval);

        public ValueTask DisposeAsync() => _timer.DisposeAsync();
    }

    private readonly record struct EventResult(bool WasProcessed, TimeSpan? NextPollingInterval, int Rows, bool SendFailed)
    {
        public static EventResult Processed(int rows, bool sendFailed) => new(true, null, rows, sendFailed);
    }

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
            await using var scope = _services.CreateAsyncScope();

            var messageType = _runtime.GetMessageType(envelope.MessageType);
            context.Initialize(scope.ServiceProvider, endpoint, _runtime, messageType, cancellationToken);

            context.Envelope = envelope;

            if (envelope.ScheduledTime is { } scheduledTime && scheduledTime > _timeProvider.GetUtcNow())
            {
                context.ScheduledTime = scheduledTime;
                await context.GetScheduledMessageStore().PersistAsync(context, cancellationToken);
            }
            else
            {
                await endpoint.DispatchInternalAsync(context);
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
        await using var command = connection.CreateCommand();
        command.CommandText = _options.Queries.DeleteEvent;
        command.Connection = connection;
        command.Transaction = transaction;
        command.Parameters.AddWithValue("@EventId", eventId);

        await command.PrepareAsync(cancellationToken);

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task DeleteTransactionEventsAsync(
        NpgsqlConnection connection,
        Guid transactionId,
        Guid lastEventId,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = _options.Queries.DeleteTransactionEvents;
        command.Connection = connection;
        command.Transaction = transaction;
        command.Parameters.AddWithValue("@TransactionId", transactionId);
        command.Parameters.AddWithValue("@LastEventId", lastEventId);

        await command.PrepareAsync(cancellationToken);

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task RescheduleEventAsync(
        NpgsqlConnection connection,
        Guid eventId,
        int attempt,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = _options.Queries.RescheduleEvent;
        command.Connection = connection;
        command.Transaction = transaction;
        command.Parameters.AddWithValue("@EventId", eventId);
        command.Parameters.AddWithValue("@TimesSent", attempt);

        await command.PrepareAsync(cancellationToken);

        await command.ExecuteNonQueryAsync(cancellationToken);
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
            var envelope = reader.GetFieldValue<ReadOnlyMemory<byte>>(ordinal);
            return MessageEnvelopeReader.Parse(envelope);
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
