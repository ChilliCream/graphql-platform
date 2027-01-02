using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.ObjectPool;
using Mocha.Middlewares;
using Npgsql;
using NpgsqlTypes;

namespace Mocha.Scheduling;

/// <summary>
/// Continuously polls the Postgres scheduled messages table for messages that are due and dispatches them
/// through the messaging runtime, using the scheduler signal to sleep efficiently between polls.
/// </summary>
public sealed class ScheduledMessageDispatcher
{
    private readonly ILogger<ScheduledMessageDispatcher> _logger;
    private readonly IServiceProvider _services;
    private readonly IMessagingRuntime _runtime;
    private readonly ISchedulerSignal _signal;
    private readonly ObjectPool<DispatchContext> _contextPool;
    private readonly PostgresScheduledMessageOptions _options;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScheduledMessageDispatcher"/> class.
    /// </summary>
    /// <param name="logger">
    /// The logger used to record scheduled message processing diagnostics and errors.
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
    /// The scheduler signal used to sleep efficiently and wake when new messages are scheduled.
    /// </param>
    /// <param name="options">
    /// The scheduled message options containing the SQL queries and connection factory.
    /// </param>
    internal ScheduledMessageDispatcher(
        ILogger<ScheduledMessageDispatcher> logger,
        IServiceProvider services,
        IMessagingRuntime runtime,
        IMessagingPools pools,
        ISchedulerSignal signal,
        PostgresScheduledMessageOptions options)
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
    /// Runs the scheduled message processing loop, dispatching due messages and sleeping until
    /// the next message is due, a lease of a due message ends, or a signal is received.
    /// </summary>
    /// <param name="cancellationToken">A token that signals when the dispatcher should stop.</param>
    public async Task ProcessAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var result = await ProcessPendingAsync(cancellationToken).ConfigureAwait(false);

                if (result.Status is MessageStatus.DispatchFailed)
                {
                    // A signal does not end the pause, so that a transport that is down is not called
                    // for every message that is scheduled meanwhile.
                    await Task
                        .Delay(_options.FailurePause, TimeProvider.System, cancellationToken)
                        .ConfigureAwait(false);
                }
                else
                {
                    await WaitAsync(result.NextWakeUp, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Normal shutdown.
            }
        }
    }

    private async ValueTask<MessageResult> ProcessPendingAsync(CancellationToken cancellationToken)
    {
        var scope = _services.CreateAsyncScope();

        try
        {
            var connection = _options.CreateConnection(scope.ServiceProvider);
            await using var connectionDisposal = connection.ConfigureAwait(false);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            while (true)
            {
                var result = await ProcessMessageAsync(connection, cancellationToken)
                    .ConfigureAwait(false);

                if (result.Status is not MessageStatus.Processed)
                {
                    return result;
                }

                cancellationToken.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            await scope.DisposeAsync().ConfigureAwait(false);
        }
    }

    // The signal waits for the next due time on the clock of the host. The database judges a lease
    // by its own clock, so a wait in real time runs beside the signal for it.
    private async Task WaitAsync(NextWakeUp next, CancellationToken cancellationToken)
    {
        if (next.DueTime is { } nextDueTime)
        {
            _logger.SchedulerSleepingUntil(nextDueTime);
        }

        var dueTime = next.DueTime ?? DateTimeOffset.MaxValue;

        if (next.LeaseWait is not { } leaseWait)
        {
            await _signal.WaitUntilAsync(dueTime, cancellationToken).ConfigureAwait(false);
            return;
        }

        // A message is due without a running lease and the claim did not return it,
        // so another dispatcher holds it.
        if (leaseWait <= TimeSpan.Zero)
        {
            leaseWait = _options.HeldMessagePollingInterval;
        }

        using var waits = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var signaled = _signal.WaitUntilAsync(dueTime, waits.Token);
        var leaseEnded = Task.Delay(leaseWait, TimeProvider.System, waits.Token);

        await Task.WhenAny(signaled, leaseEnded).ConfigureAwait(false);
        await waits.CancelAsync().ConfigureAwait(false);

        try
        {
            await Task.WhenAll(signaled, leaseEnded).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The wait that did not end first.
        }
    }

    private async Task<NextWakeUp> GetNextWakeUpAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);
        command.Transaction = transaction;
        command.CommandText = _options.Queries.NextWakeUp;
        command.Parameters.AddWithValue("@now", now.UtcDateTime);
        await command.PrepareAsync(cancellationToken).ConfigureAwait(false);

        var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await using var readerDisposal = reader.ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);

        return new NextWakeUp(
            reader.IsDBNull(0) ? null : new DateTimeOffset(reader.GetDateTime(0), TimeSpan.Zero),
            reader.IsDBNull(1) ? null : TimeSpan.FromSeconds(reader.GetDouble(1)));
    }

    private async Task<MessageResult> ProcessMessageAsync(
        NpgsqlConnection connection,
        CancellationToken cancellationToken)
    {
        using var activity = OpenTelemetry.Source.StartActivity(
            "Process Scheduled Message Event",
            ActivityKind.Producer,
            new ActivityContext());

        var transaction = await connection
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var transactionDisposal = transaction.ConfigureAwait(false);

        try
        {
            var command = connection.CreateCommand();
            await using var commandDisposal = command.ConfigureAwait(false);
            command.Transaction = transaction;
            command.CommandText = _options.Queries.ProcessMessage;

            // The claim and the read of the next wake-up judge what is due by the same time.
            var now = _timeProvider.GetUtcNow();
            command.Parameters.AddWithValue("@now", now.UtcDateTime);

            await command.PrepareAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                var reader = await command
                    .ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                await using var readerDisposal = reader.ConfigureAwait(false);

                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var id = reader.GetGuid(0);
                    var envelope = Serializer.ReadMessageEnvelopeSafe(reader, 1, _logger);
                    var timesSent = reader.GetInt32(2);
                    var endpointAddress = reader.IsDBNull(3) ? null : reader.GetString(3);

                    // A message this instance cannot read or route stays in the table and is
                    // retried when its lease ends.
                    if (envelope is null)
                    {
                        _logger.CouldNotDeserializeScheduledMessageBody(id);
                        LogIfRepeatedlyFailed(id, null, null, timesSent);
                        _runtime.GetDeliveryObservers()?.Report(
                            RelayFailed(id, null, ThrowHelper.ScheduledEnvelopeUnreadable(id)));

                        return MessageResult.Processed;
                    }

                    var (endpoint, destinationAddress) =
                        ResolveDispatchEndpoint(envelope, endpointAddress);

                    if (endpoint is null)
                    {
                        _logger.CouldNotDetermineScheduledMessageDestination(
                            id,
                            destinationAddress);
                        LogIfRepeatedlyFailed(id, envelope, destinationAddress, timesSent);
                        _runtime.GetDeliveryObservers()?.Report(
                            RelayFailed(
                                id,
                                envelope,
                                ThrowHelper.ScheduledDestinationUnresolved(
                                    id,
                                    destinationAddress)));

                        return MessageResult.Processed;
                    }

                    try
                    {
                        await SendAsync(id, envelope, endpoint, cancellationToken)
                            .ConfigureAwait(false);

                        _runtime.GetDeliveryObservers()?.Report(new(
                            MessageDeliveryKind.ScheduleRelayed,
                            Envelope: envelope,
                            Token: ToToken(id)));

                        await reader.CloseAsync().ConfigureAwait(false);

                        await DeleteMessageAsync(connection, id, transaction, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                    {
                        _logger.ScheduledMessageDispatchFailed(id, ex);
                        _runtime.GetDeliveryObservers()?.Report(RelayFailed(id, envelope, ex));

                        await reader.CloseAsync().ConfigureAwait(false);

                        await UpdateLastErrorAsync(
                                connection,
                                id,
                                ex,
                                transaction,
                                cancellationToken)
                            .ConfigureAwait(false);

                        LogIfRepeatedlyFailed(id, envelope, destinationAddress, timesSent);

                        return MessageResult.DispatchFailed;
                    }

                    return MessageResult.Processed;
                }
                else
                {
                    // The wake-up is read in the transaction of the claim,
                    // so that both see the same time.
                    await reader.CloseAsync().ConfigureAwait(false);

                    return new MessageResult(
                        MessageStatus.NoneDue,
                        await GetNextWakeUpAsync(connection, transaction, now, cancellationToken)
                            .ConfigureAwait(false));
                }
            }
            finally
            {
                try
                {
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    // Commit failed (e.g., connection lost). Attempt rollback.
                    // If commit actually succeeded server-side, the message stays
                    // with times_sent incremented - safe, just causes a retry.
                    try
                    {
                        await transaction
                            .RollbackAsync(CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                    catch
                    {
                        /* swallow */
                    }
                }
            }
        }
        catch (Exception ex)
        {
            // Log only - no RollbackAsync here (commit already handled in finally)
            _logger.UnexpectedErrorWhileProcessingScheduledMessage(ex);
            throw;
        }
    }

    private static string ToToken(Guid id)
        => EfCoreScheduledMessageStore.ProviderPrefix + id.ToString("D");

    // The delay is the lease of the claim, which runs on the clock of the database.
    private static MessageDeliveryEvent RelayFailed(
        Guid id,
        MessageEnvelope? envelope,
        Exception exception)
        => new(
            MessageDeliveryKind.ScheduleRelayFailed,
            Envelope: envelope,
            Exception: exception,
            Token: ToToken(id),
            Delay: TimeSpan.FromSeconds(ScheduledMessageQueries.RetryDelaySeconds));

    private void LogIfRepeatedlyFailed(
        Guid id,
        MessageEnvelope? envelope,
        string? destinationAddress,
        int timesSent)
    {
        if (timesSent % _options.CriticalAttemptInterval == 0)
        {
            _logger.ScheduledMessageFailedRepeatedly(
                id,
                envelope?.MessageId,
                envelope?.MessageType,
                destinationAddress,
                timesSent);
        }
    }

    private readonly record struct MessageResult(MessageStatus Status, NextWakeUp NextWakeUp)
    {
        public static MessageResult Processed { get; } = new(MessageStatus.Processed, default);

        public static MessageResult DispatchFailed { get; } =
            new(MessageStatus.DispatchFailed, default);
    }

    // DueTime is a time on the clock of the host. LeaseWait is a wait in real time, where zero
    // means that another dispatcher holds a message. Each is null when no message waits for it.
    private readonly record struct NextWakeUp(DateTimeOffset? DueTime, TimeSpan? LeaseWait);

    private enum MessageStatus
    {
        // A message was claimed and the dispatcher continues with the next one.
        Processed,

        // The transport did not accept a claimed message and the dispatcher pauses.
        DispatchFailed,

        // No message was due.
        NoneDue
    }

    // Returns the endpoint and the address that log entries and reports name. A stored address
    // comes first, because a redelivered reply keeps the headers of a reply. It names the broker,
    // so it does not resolve on a host that knows the broker under another name.
    private (DispatchEndpoint? Endpoint, string? Address) ResolveDispatchEndpoint(
        MessageEnvelope envelope,
        string? endpointAddress)
    {
        if (endpointAddress is not null)
        {
            var stored = GetDispatchEndpoint(endpointAddress);

            // The envelope of a redelivery would reach every subscriber again.
            if (stored is not null || RedeliveryExecutor.IsRedelivery(envelope))
            {
                return (stored, endpointAddress);
            }
        }

        var endpoint = envelope.Headers?.IsReplyOrFault() ?? false
            ? GetReplyDispatchEndpoint(envelope.DestinationAddress)
            : GetDispatchEndpoint(envelope.DestinationAddress);

        return endpoint is null
            ? (null, endpointAddress ?? envelope.DestinationAddress)
            : (endpoint, envelope.DestinationAddress);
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
            if (destinationAddress is null || !Uri.TryCreate(destinationAddress, UriKind.Absolute, out var uri))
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
                    "scheduler send",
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

                _runtime.GetDeliveryObservers()?.Report(new(
                    MessageDeliveryKind.ScheduleReleased,
                    context,
                    envelope,
                    Token: ToToken(id)));
                await endpoint.DispatchInternalAsync(context).ConfigureAwait(false);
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

    private async Task DeleteMessageAsync(
        NpgsqlConnection connection,
        Guid eventId,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);
        command.CommandText = _options.Queries.DeleteMessage;
        command.Connection = connection;
        command.Transaction = transaction;
        command.Parameters.AddWithValue("@id", eventId);

        await command.PrepareAsync(cancellationToken).ConfigureAwait(false);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task UpdateLastErrorAsync(
        NpgsqlConnection connection,
        Guid id,
        Exception exception,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        using var errorJson = JsonSerializer.SerializeToDocument(
            new
            {
                message = exception.Message,
                exceptionType = exception.GetType().FullName
            });

        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);
        command.CommandText = _options.Queries.UpdateLastError;
        command.Connection = connection;
        command.Transaction = transaction;
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@last_error", NpgsqlDbType.Jsonb, errorJson);

        await command.PrepareAsync(cancellationToken).ConfigureAwait(false);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

internal static partial class SchedulerLogs
{
    [LoggerMessage(
        1,
        LogLevel.Warning,
        "Could not deserialize message body for scheduled message with ID {Id}. The message will be retried.")]
    public static partial void CouldNotDeserializeScheduledMessageBody(this ILogger logger, Guid id);

    [LoggerMessage(2, LogLevel.Information, "Scheduler sleeping until {WakeTime}.")]
    public static partial void SchedulerSleepingUntil(this ILogger logger, DateTimeOffset wakeTime);

    [LoggerMessage(3, LogLevel.Error, "An unexpected error occurred while processing scheduled message")]
    public static partial void UnexpectedErrorWhileProcessingScheduledMessage(this ILogger logger, Exception exception);

    [LoggerMessage(4, LogLevel.Warning, "Failed to dispatch scheduled message {Id}. Error recorded for retry.")]
    public static partial void ScheduledMessageDispatchFailed(this ILogger logger, Guid id, Exception exception);

    [LoggerMessage(
        5,
        LogLevel.Critical,
        "Scheduled message {Id} (message ID {MessageId}, type {MessageType}) to {DestinationAddress} failed on attempt {Attempt}. The message is retried.")]
    public static partial void ScheduledMessageFailedRepeatedly(
        this ILogger logger,
        Guid id,
        string? messageId,
        string? messageType,
        string? destinationAddress,
        int attempt);

    [LoggerMessage(
        7,
        LogLevel.Warning,
        "Could not resolve a dispatch endpoint for the destination {DestinationAddress} of scheduled message with ID {Id}. The message will be retried.")]
    public static partial void CouldNotDetermineScheduledMessageDestination(
        this ILogger logger,
        Guid id,
        string? destinationAddress);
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
}
