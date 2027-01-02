using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Mocha.EntityFrameworkCore;
using Mocha.Middlewares;
using Mocha.Outbox;
using Mocha.Utils;
using Npgsql;
using NpgsqlTypes;

namespace Mocha.Scheduling;

/// <summary>
/// Implements <see cref="IScheduledMessageStore"/> for Postgres by inserting serialized message envelopes
/// into the scheduled messages table using raw SQL through the DbContext Npgsql connection.
/// </summary>
/// <remarks>
/// Creates a new <see cref="EfCoreScheduledMessageStore"/> using the provided DbContext connection,
/// scheduler signal, and pre-built SQL statements.
/// </remarks>
/// <param name="originalDbContext">The DbContext whose underlying Npgsql connection is used for operations.</param>
/// <param name="runtime">The runtime whose delivery observers learn how a transaction ended.</param>
/// <param name="signal">The signal used to wake the scheduler after a message is persisted.</param>
/// <param name="timeProvider">The clock that tells when a message was stored.</param>
/// <param name="insertSql">The parameterized SQL insert statement for the scheduled messages table.</param>
/// <param name="cancelSql">The parameterized SQL delete statement for cancelling a scheduled message.</param>
internal sealed class EfCoreScheduledMessageStore(
    DbContext originalDbContext,
    IMessagingRuntime runtime,
    ISchedulerSignal signal,
    TimeProvider timeProvider,
    string insertSql,
    string cancelSql) : IScheduledMessageStore, IDisposable
{
    internal const string ProviderPrefix = "postgres-scheduler:";

    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private PooledArrayWriter? _arrayWriter;

    /// <inheritdoc />
    public Guid? TransactionId
        => State is { } state
            && (originalDbContext.Database.CurrentTransaction is not null
                || originalDbContext.HasSystemTransaction())
                ? state.GetTransactionId(originalDbContext, Guid.Empty)
                : null;

    // A context without the messaging extension has no state and no transaction interceptors, so
    // nothing could follow a transaction id.
    private DbContextOutboxState? State
        => originalDbContext.GetInfrastructure().GetService<DbContextOutboxState>();

    /// <summary>
    /// Serializes the message envelope and inserts it into the Postgres scheduled messages table.
    /// </summary>
    /// <param name="context">The dispatch context containing the serialized envelope.</param>
    /// <param name="cancellationToken">A token to observe for cancellation.</param>
    /// <returns>An opaque token string for later cancellation.</returns>
    public async ValueTask<string> PersistAsync(
        IDispatchContext context,
        CancellationToken cancellationToken)
    {
        if (context.Envelope is not { } envelope)
        {
            throw new InvalidOperationException("Envelope is not set");
        }

        if (envelope.ScheduledTime is not { } scheduledTime)
        {
            throw new InvalidOperationException("Scheduled time is not set on the envelope.");
        }

        await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            _arrayWriter ??= new PooledArrayWriter();

            var connection = (NpgsqlConnection)originalDbContext.Database.GetDbConnection();

            // Opened through EF Core, so that the connection takes part in an ambient transaction.
            await originalDbContext.Database
                .OpenConnectionAsync(cancellationToken)
                .ConfigureAwait(false);

            try
            {
                var transaction = originalDbContext.Database.CurrentTransaction
                    ?.GetDbTransaction() as NpgsqlTransaction;

                var writer = new Utf8JsonWriter(_arrayWriter);
                await using var writerDisposal = writer.ConfigureAwait(false);
                writer.WriteEnvelope(envelope);
                writer.Flush(); // we know it's not async

                // Execute the INSERT command
                var id = NewVersion();
                var token = $"{ProviderPrefix}{id}";
                var command = connection.CreateCommand();
                await using var commandDisposal = command.ConfigureAwait(false);
                command.CommandText = insertSql;
                if (transaction is not null)
                {
                    command.Transaction = transaction;
                }
                command.Parameters.AddWithValue("@id", id);
                command.Parameters.Add(
                    new NpgsqlParameter("@envelope", NpgsqlDbType.Json)
                    {
                        Value = _arrayWriter.WrittenMemory
                    });
                // The endpoint of a redelivery differs from the destination of the envelope. The
                // address of the resource also resolves on a host that has not used the endpoint.
                // A reply goes to the destination of its envelope.
                var endpointAddress = context.Endpoint.Kind == DispatchEndpointKind.Reply
                    ? null
                    : context.Endpoint.Destination.Address.AbsoluteUri;
                command.Parameters.Add(
                    new NpgsqlParameter("@endpoint_address", NpgsqlDbType.Text)
                    {
                        Value = (object?)endpointAddress ?? DBNull.Value
                    });
                command.Parameters.AddWithValue("@scheduled_time", scheduledTime.UtcDateTime);
                command.Parameters.AddWithValue("@created_at", timeProvider.GetUtcNow().UtcDateTime);
                await command.PrepareAsync(cancellationToken).ConfigureAwait(false);

                var tracked = await TrackAsync(connection, TrackedWrite.ScheduledRow, id, token)
                    .ConfigureAwait(false);
                var isStored = false;

                try
                {
                    await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    isStored = true;
                }
                finally
                {
                    EndTracking(tracked, isStored);
                }

                if (transaction is null)
                {
                    signal.Notify(scheduledTime);
                }

                return token;
            }
            finally
            {
                await originalDbContext.Database.CloseConnectionAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _arrayWriter?.Reset();
            _semaphore.Release();
        }
    }

    /// <summary>
    /// Cancels a scheduled message by deleting it from the store.
    /// </summary>
    /// <param name="token">The opaque scheduling token returned by <see cref="PersistAsync"/>.</param>
    /// <param name="cancellationToken">A token to observe for cancellation.</param>
    /// <returns><c>true</c> if the message was cancelled; <c>false</c> if not found or already dispatched.</returns>
    public async ValueTask<bool> CancelAsync(string token, CancellationToken cancellationToken)
    {
        var value = token.StartsWith(ProviderPrefix, StringComparison.Ordinal)
            ? token[ProviderPrefix.Length..]
            : token;

        if (!Guid.TryParse(value, out var id))
        {
            return false;
        }

        await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var connection = (NpgsqlConnection)originalDbContext.Database.GetDbConnection();

            await originalDbContext.Database
                .OpenConnectionAsync(cancellationToken)
                .ConfigureAwait(false);

            try
            {
                var transaction = originalDbContext.Database.CurrentTransaction
                    ?.GetDbTransaction() as NpgsqlTransaction;

                var command = connection.CreateCommand();
                await using var commandDisposal = command.ConfigureAwait(false);
                command.CommandText = cancelSql;
                if (transaction is not null)
                {
                    command.Transaction = transaction;
                }
                command.Parameters.AddWithValue("@id", id);
                await command.PrepareAsync(cancellationToken).ConfigureAwait(false);

                var tracked = await TrackAsync(connection, TrackedWrite.CancelledRow, id, token)
                    .ConfigureAwait(false);
                var isCancelled = false;

                try
                {
                    var result = await command
                        .ExecuteScalarAsync(cancellationToken)
                        .ConfigureAwait(false);
                    isCancelled = result is not null and not DBNull;
                }
                finally
                {
                    EndTracking(tracked, isCancelled);
                }

                return isCancelled;
            }
            finally
            {
                await originalDbContext.Database.CloseConnectionAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _semaphore.Release();
        }
    }

    private static Guid NewVersion()
    {
        return Guid.CreateVersion7();
    }

    // Returns null when nobody observes the bus or the write takes effect at once.
    private async ValueTask<OutboxDeliveryNotifications.Entry?> TrackAsync(
        NpgsqlConnection connection,
        TrackedWrite write,
        Guid id,
        string token)
    {
        if (runtime.GetDeliveryObservers() is not { } observers
            || State is not { } state
            || TransactionId is not { } transactionId)
        {
            return null;
        }

        // Read before the statement, for a transaction that the application ends without EF Core.
        var inquiry = PostgresTransactionInquiry.IsNeeded(originalDbContext, state.ExternalTransactionId)
            ? state.FindInquiry(originalDbContext)
                ?? state.ShareInquiry(
                    originalDbContext,
                    await PostgresTransactionInquiry.CreateAsync(connection).ConfigureAwait(false))
            : null;

        return state.ObserveSchedule(
            originalDbContext,
            observers,
            write,
            id,
            token,
            transactionId,
            inquiry);
    }

    private void EndTracking(OutboxDeliveryNotifications.Entry? tracked, bool changed)
    {
        if (tracked is not null)
        {
            State?.Notifications?.EndSchedule(originalDbContext, tracked, changed);
        }
    }

    /// <summary>
    /// Releases the semaphore and pooled array writer used for scheduled message serialization.
    /// </summary>
    public void Dispose()
    {
        _semaphore.Dispose();
        _arrayWriter?.Dispose();
    }

    /// <summary>
    /// Creates a new <see cref="EfCoreScheduledMessageStore"/> by resolving the DbContext, scheduler signal,
    /// and named options from the scoped service provider.
    /// </summary>
    /// <param name="contextType">The <see cref="Type"/> of the DbContext to resolve.</param>
    /// <param name="optionsName">The named options key used to retrieve <see cref="PostgresScheduledMessageOptions"/>.</param>
    /// <param name="services">The scoped service provider used to resolve dependencies.</param>
    /// <returns>A new <see cref="EfCoreScheduledMessageStore"/> configured for the specified DbContext.</returns>
    public static EfCoreScheduledMessageStore Create(Type contextType, string optionsName, IServiceProvider services)
    {
        var dbContext = (DbContext)services.GetRequiredService(contextType);
        var signal = services.GetRequiredService<ISchedulerSignal>();
        var optionsMonitor = services.GetRequiredService<IOptionsMonitor<PostgresScheduledMessageOptions>>();
        var options = optionsMonitor.Get(optionsName);
        var insertSql = options.Queries.InsertMessage;
        var cancelSql = options.Queries.CancelMessage;

        return new EfCoreScheduledMessageStore(
            dbContext,
            services.GetRequiredService<IMessagingRuntime>(),
            signal,
            services.GetTimeProvider(),
            insertSql,
            cancelSql);
    }
}

file static class Extensions
{
    public static void WriteEnvelope(this Utf8JsonWriter writer, MessageEnvelope envelope)
    {
        var envelopeWriter = new MessageEnvelopeWriter(writer);
        envelopeWriter.WriteMessage(envelope);
    }
}
