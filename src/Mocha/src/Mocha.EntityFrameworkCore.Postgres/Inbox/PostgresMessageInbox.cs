using System.Data;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mocha.EntityFrameworkCore;
using Mocha.Middlewares;
using Npgsql;

namespace Mocha.Inbox;

/// <summary>
/// Implements <see cref="IMessageInbox"/> for Postgres by recording processed message identifiers
/// in the inbox table using raw SQL through the DbContext Npgsql connection.
/// </summary>
/// <remarks>
/// When a database transaction is active on the DbContext, the inbox operations participate in
/// that transaction to ensure atomicity with message processing.
/// A <see cref="SemaphoreSlim"/> serializes access to the shared connection to prevent concurrent
/// command execution on the same Npgsql connection.
/// </remarks>
internal sealed class PostgresMessageInbox : IMessageInbox, IDisposable
{
    private readonly DbContext _dbContext;
    private readonly NpgsqlConnection _connection;
    private readonly PostgresMessageInboxQueries _queries;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PostgresMessageInbox> _logger;
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    /// <summary>
    /// Creates a new <see cref="PostgresMessageInbox"/> using the provided DbContext connection
    /// and pre-built SQL queries.
    /// </summary>
    /// <param name="dbContext">The DbContext whose underlying Npgsql connection is used for inbox operations.</param>
    /// <param name="connection">The Npgsql connection to use for inbox queries.</param>
    /// <param name="queries">The pre-built SQL queries for inbox operations.</param>
    /// <param name="timeProvider">The time provider used for computing cleanup cutoff timestamps.</param>
    /// <param name="logger">The logger for records that fail outside a transaction.</param>
    internal PostgresMessageInbox(
        DbContext dbContext,
        NpgsqlConnection connection,
        PostgresMessageInboxQueries queries,
        TimeProvider timeProvider,
        ILogger<PostgresMessageInbox> logger)
    {
        _dbContext = dbContext;
        _connection = connection;
        _queries = queries;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public async ValueTask<bool> IsClaimTransactionalAsync(CancellationToken cancellationToken)
    {
        if (_dbContext.Database.CurrentTransaction is not null
            || _dbContext.GetService<IDbContextTransactionManager>()
                is ITransactionEnlistmentManager { EnlistedTransaction: not null })
        {
            return true;
        }

        if (_connection.State != ConnectionState.Open)
        {
            // A closed connection joins the ambient transaction when it opens, unless it opts out.
            return Transaction.Current is not null
                && new NpgsqlConnectionStringBuilder(_connection.ConnectionString).Enlist;
        }

        await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            // Npgsql refuses to begin a transaction on a connection that is already in one.
            var transaction = await _connection
                .BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);

            await transaction.DisposeAsync().ConfigureAwait(false);

            return false;
        }
        // a busy connection throws the same exception type
        catch (InvalidOperationException) when (_connection.FullState == ConnectionState.Open)
        {
            return true;
        }
        finally
        {
            _semaphore.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> ExistsAsync(
        string messageId,
        string consumerType,
        CancellationToken cancellationToken)
    {
        await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await EnsureConnectionOpenAsync(cancellationToken).ConfigureAwait(false);

            var command = new NpgsqlCommand(_queries.Exists, _connection);
            await using var commandDisposal = command.ConfigureAwait(false);

            var activeTransaction = _dbContext.GetActiveTransaction();

            if (activeTransaction is not null)
            {
                command.Transaction = activeTransaction;
            }

            command.Parameters.AddWithValue("message_id", messageId);
            command.Parameters.AddWithValue("consumer_type", consumerType);

            await command.PrepareAsync(cancellationToken).ConfigureAwait(false);

            var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

            return result is not null && (bool)result;
        }
        finally
        {
            _semaphore.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryClaimAsync(
        MessageEnvelope envelope,
        string consumerType,
        CancellationToken cancellationToken)
    {
        await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await EnsureConnectionOpenAsync(cancellationToken).ConfigureAwait(false);

            var command = new NpgsqlCommand(_queries.TryClaim, _connection);
            await using var commandDisposal = command.ConfigureAwait(false);

            var activeTransaction = _dbContext.GetActiveTransaction();

            if (activeTransaction is not null)
            {
                command.Transaction = activeTransaction;
            }

            command.Parameters.AddWithValue("message_id", envelope.MessageId ?? string.Empty);
            command.Parameters.AddWithValue("consumer_type", consumerType);
            command.Parameters.AddWithValue("message_type", envelope.MessageType ?? string.Empty);

            await command.PrepareAsync(cancellationToken).ConfigureAwait(false);

            var rowsAffected = await command
                .ExecuteNonQueryAsync(cancellationToken)
                .ConfigureAwait(false);

            return rowsAffected > 0;
        }
        finally
        {
            _semaphore.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask RecordAsync(
        MessageEnvelope envelope,
        string consumerType,
        CancellationToken cancellationToken)
    {
        try
        {
            await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await EnsureConnectionOpenAsync(cancellationToken).ConfigureAwait(false);

                var command = new NpgsqlCommand(_queries.Insert, _connection);
                await using var commandDisposal = command.ConfigureAwait(false);

                var activeTransaction = _dbContext.GetActiveTransaction();

                if (activeTransaction is not null)
                {
                    command.Transaction = activeTransaction;
                }

                command.Parameters.AddWithValue("message_id", envelope.MessageId ?? string.Empty);
                command.Parameters.AddWithValue("consumer_type", consumerType);
                command.Parameters.AddWithValue("message_type", envelope.MessageType ?? string.Empty);

                await command.PrepareAsync(cancellationToken).ConfigureAwait(false);
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _semaphore.Release();
            }
        }
        catch (Exception ex)
        {
            // Postgres rolls back an aborted transaction on commit without an error, so the failure
            // must not be hidden inside a transaction, also one that began after the inbox was asked.
            // An ambient one counts, because a connection that broke joins it when it opens again.
            if (_dbContext.HasSystemTransaction()
                || await IsClaimTransactionalAsync(CancellationToken.None).ConfigureAwait(false))
            {
                throw;
            }

            _logger.InboxRecordFailed(envelope.MessageId, ex);
        }
    }

    /// <inheritdoc />
    public async ValueTask<int> CleanupAsync(
        TimeSpan maxAge,
        CancellationToken cancellationToken)
    {
        await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await EnsureConnectionOpenAsync(cancellationToken).ConfigureAwait(false);

            var command = new NpgsqlCommand(_queries.Cleanup, _connection);
            await using var commandDisposal = command.ConfigureAwait(false);

            var activeTransaction = _dbContext.GetActiveTransaction();

            if (activeTransaction is not null)
            {
                command.Transaction = activeTransaction;
            }

            command.Parameters.AddWithValue("cutoff", _timeProvider.GetUtcNow().UtcDateTime - maxAge);

            await command.PrepareAsync(cancellationToken).ConfigureAwait(false);

            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    /// <summary>
    /// Ensures the underlying Npgsql connection is open before executing a command.
    /// If the connection is in a <see cref="ConnectionState.Broken"/> state,
    /// it is closed first and then re-opened to recover from transient failures.
    /// </summary>
    /// <param name="cancellationToken">A token to observe for cancellation.</param>
    private async ValueTask EnsureConnectionOpenAsync(CancellationToken cancellationToken)
    {
        if (_connection.State == ConnectionState.Broken)
        {
            await _connection.CloseAsync().ConfigureAwait(false);
        }

        if (_connection.State != ConnectionState.Open)
        {
            await _connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Releases the semaphore used for connection serialization.
    /// </summary>
    public void Dispose()
    {
        _semaphore.Dispose();
    }

    /// <summary>
    /// Creates a new <see cref="PostgresMessageInbox"/> by resolving the DbContext and named inbox
    /// options from the scoped service provider.
    /// </summary>
    /// <param name="contextType">The <see cref="Type"/> of the DbContext to resolve.</param>
    /// <param name="optionsName">The named options key used to retrieve <see cref="PostgresMessageInboxOptions"/>.</param>
    /// <param name="services">The scoped service provider used to resolve dependencies.</param>
    /// <returns>A new <see cref="PostgresMessageInbox"/> configured for the specified DbContext.</returns>
    public static PostgresMessageInbox Create(Type contextType, string optionsName, IServiceProvider services)
    {
        var dbContext = (DbContext)services.GetRequiredService(contextType);
        var connection = dbContext.Database.GetDbConnection() as NpgsqlConnection ??
            throw new InvalidOperationException("Not an Npgsql connection.");

        var optionsMonitor = services.GetRequiredService<IOptionsMonitor<PostgresMessageInboxOptions>>();
        var options = optionsMonitor.Get(optionsName);
        var timeProvider = services.GetService<TimeProvider>() ?? TimeProvider.System;
        var logger = services.GetRequiredService<ILogger<PostgresMessageInbox>>();

        return new PostgresMessageInbox(dbContext, connection, options.Queries, timeProvider, logger);
    }
}

internal static partial class PostgresMessageInboxLogs
{
    [LoggerMessage(
        LogLevel.Warning,
        "Inbox record failed for message {MessageId}. "
            + "A redelivery of the message will be processed again.")]
    public static partial void InboxRecordFailed(
        this ILogger logger,
        string? messageId,
        Exception exception);
}

file static class Extensions
{
    /// <summary>
    /// Retrieves the active <see cref="NpgsqlTransaction"/> from the DbContext, if one exists.
    /// </summary>
    /// <returns>The active transaction, or <c>null</c> if no transaction is in progress.</returns>
    public static NpgsqlTransaction? GetActiveTransaction(this DbContext context)
        => context
            .Database
            .CurrentTransaction
            ?.GetDbTransaction() as NpgsqlTransaction;
}
