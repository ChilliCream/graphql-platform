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
internal sealed class PostgresMessageOutbox : IMessageOutbox, IDisposable
{
    private readonly DbContext _originalDbContext;
    private readonly IOutboxSignal _signal;
    private readonly bool _requireTransaction;
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private PooledArrayWriter? _arrayWriter;
    private readonly string? _insertSql;
    private DbContextOutboxState? _detachedState;

    /// <summary>
    /// Creates a new <see cref="PostgresMessageOutbox"/> using the provided DbContext connection,
    /// outbox signal, and pre-built insert SQL.
    /// </summary>
    /// <param name="originalDbContext">The DbContext whose underlying Npgsql connection is used for outbox inserts.</param>
    /// <param name="signal">The signal used to wake the outbox processor after a message is persisted.</param>
    /// <param name="insertSql">The parameterized SQL insert statement for the outbox table.</param>
    /// <param name="requireTransaction">Whether a publish or send without an active transaction throws.</param>
    public PostgresMessageOutbox(
        DbContext originalDbContext,
        IOutboxSignal signal,
        string insertSql,
        bool requireTransaction)
    {
        _originalDbContext = originalDbContext;
        _signal = signal;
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

        return new PostgresMessageOutbox(dbContext, signal, insertSql, options.RequireTransaction);
    }

    /// <inheritdoc />
    public ValueTask PersistAsync(MessageEnvelope envelope, CancellationToken cancellationToken)
        => PersistAsync(envelope, null, cancellationToken);

    /// <summary>
    /// Serializes the message envelope and inserts it into the Postgres outbox table.
    /// </summary>
    /// <remarks>
    /// With an active database transaction, the signal is deferred to the transaction commit interceptor.
    /// With an ambient <see cref="Transaction"/>, it is raised when that transaction completes.
    /// Otherwise, it is raised immediately.
    /// </remarks>
    /// <param name="envelope">The message envelope to persist in the outbox.</param>
    /// <param name="orderingKey">
    /// The ordering key of the message. <c>null</c> means the message is only ordered within its transaction.
    /// </param>
    /// <param name="cancellationToken">A token to observe for cancellation.</param>
    /// <exception cref="InvalidOperationException">
    /// A transaction is required and a publish or send is persisted without one.
    /// </exception>
    public async ValueTask PersistAsync(
        MessageEnvelope envelope,
        string? orderingKey,
        CancellationToken cancellationToken)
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
                var transactionId = (state ?? (_detachedState ??= new DbContextOutboxState()))
                    .GetTransactionId(_originalDbContext, id);

                // Execute the INSERT command
                var command = connection.CreateCommand();
                await using var commandDisposal = command.ConfigureAwait(false);
                command.CommandText = _insertSql;
                command.Parameters.AddWithValue("@id", id);
                command.Parameters.Add(
                    new NpgsqlParameter("@envelope", NpgsqlDbType.Json) { Value = _arrayWriter.WrittenMemory });
                command.Parameters.AddWithValue("@transactionId", transactionId);
                command.Parameters.Add(
                    new NpgsqlParameter("@orderingKey", NpgsqlDbType.Text)
                    {
                        Value = (object?)orderingKey ?? DBNull.Value
                    });
                await command.PrepareAsync(cancellationToken).ConfigureAwait(false);

                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

                if (_originalDbContext.Database.CurrentTransaction?.GetDbTransaction() is NpgsqlTransaction)
                {
                    state?.HasUncommittedMessages = true;
                }
                else
                {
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
