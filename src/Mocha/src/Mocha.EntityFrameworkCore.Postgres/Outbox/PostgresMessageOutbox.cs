using System.Text.Json;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Mocha.EntityFrameworkCore;
using Mocha.Middlewares;
using Mocha.Utils;
using Npgsql;
using NpgsqlTypes;

namespace Mocha.Outbox;

/// <summary>
/// Implements <see cref="IMessageOutbox"/> for Postgres by inserting serialized message envelopes
/// into the outbox table using raw SQL through the DbContext Npgsql connection.
/// </summary>
/// <remarks>
/// An active database or ambient transaction defers the outbox signal until commit.
/// A publish or send without a transaction throws when a transaction is required,
/// and otherwise signals immediately after insert.
/// </remarks>
internal sealed class PostgresMessageOutbox : IMessageOutbox, ITransactionalMessageOutbox, IDisposable
{
    private readonly DbContext _originalDbContext;
    private readonly IOutboxSignal _signal;
    private readonly TimeProvider _timeProvider;
    private readonly bool _requireTransaction;
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private PooledArrayWriter? _arrayWriter;
    private readonly string? _insertSql;
    private DbContextOutboxState? _detachedState;

    /// <summary>
    /// Creates a new <see cref="PostgresMessageOutbox"/> using the provided DbContext connection,
    /// outbox signal, clock, and pre-built insert SQL.
    /// </summary>
    /// <param name="originalDbContext">The DbContext whose underlying Npgsql connection is used for outbox inserts.</param>
    /// <param name="signal">The signal used to wake the outbox processor after a message is persisted.</param>
    /// <param name="timeProvider">The clock that gives the time of an inserted row.</param>
    /// <param name="insertSql">The parameterized SQL insert statement for the outbox table.</param>
    /// <param name="requireTransaction">Whether a publish or send without an active transaction throws.</param>
    public PostgresMessageOutbox(
        DbContext originalDbContext,
        IOutboxSignal signal,
        TimeProvider timeProvider,
        string insertSql,
        bool requireTransaction)
    {
        _originalDbContext = originalDbContext;
        _signal = signal;
        _timeProvider = timeProvider;
        _insertSql = insertSql;
        _requireTransaction = requireTransaction;
    }

    /// <summary>
    /// Creates a new <see cref="PostgresMessageOutbox"/> by resolving the DbContext, outbox signal,
    /// and named outbox options from the scoped service provider.
    /// </summary>
    /// <param name="contextType">The <see cref="Type"/> of the DbContext to resolve.</param>
    /// <param name="optionsName">The named options key used to retrieve <see cref="PostgresMessageOutboxOptions"/>.</param>
    /// <param name="services">The scoped service provider used to resolve dependencies.</param>
    /// <returns>A new <see cref="PostgresMessageOutbox"/> configured for the specified DbContext.</returns>
    public static PostgresMessageOutbox Create(Type contextType, string optionsName, IServiceProvider services)
    {
        var dbContext = services.GetRequiredDbContext(contextType);
        var signal = services.GetRequiredKeyedService<IOutboxSignal>(contextType);
        var outboxOptionsMonitor = services.GetRequiredService<IOptionsMonitor<PostgresMessageOutboxOptions>>();
        var outboxOptions = outboxOptionsMonitor.Get(optionsName);
        var insertSql = outboxOptions.Queries.InsertEnvelope;
        var options = services.GetRequiredService<IOptionsMonitor<PostgresOutboxOptions>>().Get(optionsName);

        return new PostgresMessageOutbox(
            dbContext,
            signal,
            services.GetTimeProvider(),
            insertSql,
            options.RequireTransaction);
    }

    /// <summary>
    /// Serializes the message envelope and inserts it into the Postgres outbox table.
    /// </summary>
    /// <remarks>
    /// With an active database transaction, the signal is deferred to the transaction commit interceptor.
    /// With an ambient <see cref="Transaction"/>, it is raised when that transaction completes.
    /// Otherwise, it is raised immediately.
    /// </remarks>
    /// <param name="envelope">The message envelope to persist in the outbox.</param>
    /// <param name="cancellationToken">A token to observe for cancellation.</param>
    /// <exception cref="InvalidOperationException">
    /// A transaction is required and a publish or send is persisted without one.
    /// </exception>
    public ValueTask PersistAsync(MessageEnvelope envelope, CancellationToken cancellationToken)
        => PersistAsync(envelope, cancellationToken, null, null);

    ValueTask ITransactionalMessageOutbox.PersistAsync(
        MessageEnvelope envelope,
        IDispatchContext context,
        MessageDeliveryObservers observers)
        => PersistAsync(envelope, context.CancellationToken, context, observers);

    private async ValueTask PersistAsync(
        MessageEnvelope envelope,
        CancellationToken cancellationToken,
        IDispatchContext? context,
        MessageDeliveryObservers? observers)
    {
        if (_requireTransaction && RequiresTransaction(envelope) && !HasTransaction())
        {
            throw ThrowHelper.OutboxRequiresTransaction(_originalDbContext.GetType());
        }

        await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _arrayWriter ??= new PooledArrayWriter();

            var connection = (NpgsqlConnection)_originalDbContext.Database.GetDbConnection();

            try
            {
                await _originalDbContext.Database
                    .OpenConnectionAsync(cancellationToken)
                    .ConfigureAwait(false);

                var writer = new Utf8JsonWriter(_arrayWriter);
                await using var writerDisposal = writer.ConfigureAwait(false);
                writer.WriteEnvelope(envelope);
                writer.Flush(); // we know it's not async

                // A context without the messaging extension has no outbox state and no commit interceptor.
                var state = _originalDbContext.GetInfrastructure().GetService<DbContextOutboxState>();
                var id = OutboxMessageIdGenerator.Next();
                var outboxState = state ?? (_detachedState ??= new DbContextOutboxState());
                var transactionId = outboxState.GetTransactionId(_originalDbContext, id);

                // Execute the INSERT command
                var command = connection.CreateCommand();
                await using var commandDisposal = command.ConfigureAwait(false);
                command.CommandText = _insertSql;
                command.Parameters.AddWithValue("@id", id);
                command.Parameters.Add(
                    new NpgsqlParameter("@envelope", NpgsqlDbType.Json) { Value = _arrayWriter.WrittenMemory });
                command.Parameters.AddWithValue("@transactionId", transactionId);
                command.Parameters.AddTimestamp("@now", _timeProvider.GetUtcNow());
                command.Parameters.Add(
                    new NpgsqlParameter("@orderingKey", NpgsqlDbType.Text)
                    {
                        Value = (object?)envelope.Headers?.Get(MessageHeaders.OrderingKey) ?? DBNull.Value
                    });
                await command.PrepareAsync(cancellationToken).ConfigureAwait(false);

                observers?.Report(new(
                    MessageDeliveryKind.OutboxStaged,
                    context,
                    envelope,
                    TransactionId: transactionId)
                {
                    OutboxRowId = id
                });

                var isInTransaction = _originalDbContext.Database.CurrentTransaction
                    ?.GetDbTransaction() is NpgsqlTransaction;

                // Read before the insert, so that a cancelled insert can still be asked about.
                var inquiry = observers is not null
                    && PostgresTransactionInquiry.IsNeeded(
                        _originalDbContext,
                        state?.ExternalTransactionId)
                        ? outboxState.FindInquiry(_originalDbContext)
                            ?? outboxState.ShareInquiry(
                                _originalDbContext,
                                await PostgresTransactionInquiry
                                    .CreateAsync(connection)
                                    .ConfigureAwait(false))
                        : null;

                // The row is tracked before the insert runs, so that the commit decides what became
                // of an insert that was cancelled.
                if (isInTransaction && observers is not null && state is not null)
                {
                    state.HasUncommittedMessages = true;
                    state.ObserveWrite(
                        _originalDbContext,
                        observers,
                        envelope,
                        id,
                        transactionId,
                        inquiry);
                }

                try
                {
                    await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (observers is not null)
                {
                    if (!isInTransaction || state is null)
                    {
                        await ReportFailedInsertAsync(
                                observers,
                                connection,
                                envelope,
                                id,
                                transactionId,
                                ex)
                            .ConfigureAwait(false);
                    }
                    else if (state.Notifications is { } notifications)
                    {
                        notifications.MarkUncertain(transactionId);

                        if (ex is PostgresException)
                        {
                            notifications.InsertRejected(id);
                        }
                        else
                        {
                            notifications.InsertUnanswered(id, ex);
                        }
                    }

                    throw;
                }

                if (isInTransaction)
                {
                    state?.HasUncommittedMessages = true;
                }
                else
                {
                    if (observers is not null)
                    {
                        OutboxDeliveryNotifications.AfterSave(
                            observers,
                            envelope,
                            id,
                            transactionId,
                            _originalDbContext.GetSystemTransaction(),
                            inquiry);
                    }

                    _signal.SetAfterAmbientTransaction();
                }
            }
            finally
            {
                await _originalDbContext.Database.CloseConnectionAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _arrayWriter?.Reset();
            _semaphore.Release();
        }
    }

    private async ValueTask ReportFailedInsertAsync(
        MessageDeliveryObservers observers,
        NpgsqlConnection connection,
        MessageEnvelope envelope,
        Guid id,
        Guid transactionId,
        Exception exception)
    {
        var kind = MessageDeliveryKind.OutboxRolledBack;

        if (HasTransaction())
        {
            if (exception is not PostgresException)
            {
                kind = MessageDeliveryKind.OutboxOutcomeUnknown;
            }
        }
        else if (!OutboxRowQuery.IsRejected(exception))
        {
            // The insert committed on its own, so only the database knows whether it took effect.
            var (rows, _) = await OutboxRowQuery
                .SelectAsync(_originalDbContext, connection, [id])
                .ConfigureAwait(false);
            kind = rows is null ? MessageDeliveryKind.OutboxOutcomeUnknown
                : rows.Contains(id) ? MessageDeliveryKind.OutboxCommitted
                : MessageDeliveryKind.OutboxRolledBack;
        }

        observers.Report(new(
            kind,
            Envelope: envelope,
            Exception: kind == MessageDeliveryKind.OutboxOutcomeUnknown ? exception : null,
            TransactionId: transactionId)
        {
            OutboxRowId = id
        });
    }

    private bool HasTransaction()
        => _originalDbContext.Database.CurrentTransaction is not null
            || _originalDbContext.HasSystemTransaction();

    // Replies and faults can be dispatched after the handler transaction rolls back.
    private static bool RequiresTransaction(MessageEnvelope envelope)
        => envelope.Headers?.Get(MessageHeaders.MessageKind) is MessageKind.Publish or MessageKind.Send;

    /// <summary>
    /// Releases the semaphore and pooled array writer used for outbox message serialization.
    /// </summary>
    public void Dispose()
    {
        _semaphore.Dispose();
        _arrayWriter?.Dispose();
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
