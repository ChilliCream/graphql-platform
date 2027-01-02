using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Mocha.EntityFrameworkCore;
using Mocha.EntityFrameworkCore.Postgres;
using Mocha.Scheduling;
using Npgsql;

namespace Mocha.Outbox;

/// <summary>
/// Asks the database what became of outbox rows and scheduled messages.
/// </summary>
internal static class OutboxRowQuery
{
    /// <summary>
    /// Returns whether the database answered with an error that rejects the statement or commit. An error
    /// that ends the session, such as a FATAL error, is not such an answer.
    /// </summary>
    public static bool IsRejected(Exception? exception)
    {
        for (; exception is not null; exception = exception.InnerException)
        {
            if (exception is PostgresException { InvariantSeverity: "ERROR" })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Creates the command that selects which of the outbox rows exist.
    /// </summary>
    public static DbCommand CreateCommand(DbContext context, DbConnection connection, Guid[] rowIds)
        => CreateCommand(context, connection, new TrackedRows(rowIds, [], []));

    /// <summary>
    /// Creates the command that selects the rows whose write the database holds: the inserted rows
    /// that exist and the cancelled rows that do not.
    /// </summary>
    public static DbCommand CreateCommand(
        DbContext context,
        DbConnection connection,
        TrackedRows rows)
    {
        var command = connection.CreateCommand();
        var queries = new List<string>(3);

        if (rows.Outbox.Length > 0)
        {
            var table = new OutboxTableInfo();
            OutboxServiceCollectionExtensions.ConfigureOutboxTableInfo(table, context.Model);

            queries.Add(
                $"""SELECT "{table.Id}" FROM {table.QualifiedTableName} WHERE "{table.Id}" = ANY(@ids)""");
            command.Parameters.Add(new NpgsqlParameter("@ids", rows.Outbox));
        }

        if (rows.Scheduled.Length > 0 || rows.Cancelled.Length > 0)
        {
            var table = new ScheduledMessageTableInfo();
            SchedulingServiceCollectionExtensions.ConfigureScheduledMessageTableInfo(
                table,
                context.Model);

            if (rows.Scheduled.Length > 0)
            {
                queries.Add(
                    $"""
                    SELECT "{table.Id}" FROM {table.QualifiedTableName}
                    WHERE "{table.Id}" = ANY(@scheduled)
                    """);
                command.Parameters.Add(new NpgsqlParameter("@scheduled", rows.Scheduled));
            }

            if (rows.Cancelled.Length > 0)
            {
                queries.Add(
                    $"""
                    SELECT c.id FROM unnest(@cancelled) AS c(id) WHERE NOT EXISTS
                    (SELECT 1 FROM {table.QualifiedTableName} WHERE "{table.Id}" = c.id)
                    """);
                command.Parameters.Add(new NpgsqlParameter("@cancelled", rows.Cancelled));
            }
        }

        command.CommandText = string.Join(" UNION ALL ", queries);

        return command;
    }

    public static HashSet<Guid> Read(DbCommand command)
    {
        using var reader = command.ExecuteReader();

        return ReadRowIds(reader);
    }

    /// <summary>
    /// Reads a command that selects the id of the current transaction before it selects the rows.
    /// </summary>
    public static (long TransactionId, HashSet<Guid> Rows) ReadWithTransactionId(DbCommand command)
    {
        using var reader = command.ExecuteReader();
        reader.Read();
        var transactionId = reader.GetInt64(0);
        reader.NextResult();

        return (transactionId, ReadRowIds(reader));
    }

    public static async ValueTask<HashSet<Guid>> ReadAsync(
        DbCommand command,
        CancellationToken cancellationToken)
    {
        var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await using var readerDisposal = reader.ConfigureAwait(false);

        return await ReadRowIdsAsync(reader, cancellationToken).ConfigureAwait(false);
    }

    public static async ValueTask<(long TransactionId, HashSet<Guid> Rows)>
        ReadWithTransactionIdAsync(DbCommand command, CancellationToken cancellationToken)
    {
        var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await using var readerDisposal = reader.ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var transactionId = reader.GetInt64(0);
        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);

        return (
            transactionId,
            await ReadRowIdsAsync(reader, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Selects which of the rows exist on an open connection without a transaction. Returns <c>null</c> rows
    /// and the reason when the connection cannot answer.
    /// </summary>
    public static async ValueTask<(HashSet<Guid>? Rows, Exception? Failure)> SelectAsync(
        DbContext context,
        DbConnection connection,
        Guid[] rowIds)
    {
        if (connection.State != ConnectionState.Open)
        {
            return (null, null);
        }

        try
        {
            var command = CreateCommand(context, connection, rowIds);
            await using var commandDisposal = command.ConfigureAwait(false);

            // The operation that wrote the rows is cancelled, the question about them is not.
            return (await ReadAsync(command, CancellationToken.None).ConfigureAwait(false), null);
        }
        catch (DbException exception)
        {
            return (null, exception);
        }
    }

    private static HashSet<Guid> ReadRowIds(DbDataReader reader)
    {
        var rowIds = new HashSet<Guid>();

        while (reader.Read())
        {
            rowIds.Add(reader.GetGuid(0));
        }

        return rowIds;
    }

    private static async ValueTask<HashSet<Guid>> ReadRowIdsAsync(
        DbDataReader reader,
        CancellationToken cancellationToken)
    {
        var rowIds = new HashSet<Guid>();

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rowIds.Add(reader.GetGuid(0));
        }

        return rowIds;
    }
}
