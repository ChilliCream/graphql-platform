using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Mocha.EntityFrameworkCore;
using Mocha.EntityFrameworkCore.Postgres.Properties;
using Npgsql;

namespace Mocha.Outbox;

/// <summary>
/// Reads the id of the current transaction of a connection, so that the database can be asked
/// later, on a separate connection, what became of that transaction.
/// </summary>
internal static class PostgresTransactionInquiry
{
    private const string Savepoint = "mocha_outbox_transaction_id";

    // A read that fails must not abort the transaction of the application.
    private const string ReadIdSql =
        $"SAVEPOINT {Savepoint}; SELECT txid_current(); RELEASE SAVEPOINT {Savepoint}";

    private const string UndoReadIdSql = $"ROLLBACK TO SAVEPOINT {Savepoint}";

    /// <summary>
    /// Returns whether the application ends the transaction of the context without EF Core.
    /// </summary>
    public static bool IsNeeded(DbContext context, Guid? externalTransactionId)
        => context.Database.CurrentTransaction is { } transaction
            ? transaction.TransactionId == externalTransactionId
            : context.HasSystemTransaction();

    public static OutboxTransactionInquiry Create(NpgsqlConnection connection)
    {
        long id;

        try
        {
            using var command = new NpgsqlCommand(ReadIdSql, connection);
            id = (long)command.ExecuteScalar()!;
        }
        catch (Exception exception)
        {
            try
            {
                using var undo = new NpgsqlCommand(UndoReadIdSql, connection);
                undo.ExecuteNonQuery();
            }
            catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
            {
                // The transaction was already aborted, or the connection is lost.
            }

            return Failed(exception);
        }

        return CreateFor(connection, id);
    }

    public static async ValueTask<OutboxTransactionInquiry> CreateAsync(NpgsqlConnection connection)
    {
        long id;

        try
        {
            var command = new NpgsqlCommand(ReadIdSql, connection);
            await using var commandDisposal = command.ConfigureAwait(false);
            id = (long)(await command
                .ExecuteScalarAsync(CancellationToken.None)
                .ConfigureAwait(false))!;
        }
        catch (Exception exception)
        {
            try
            {
                var undo = new NpgsqlCommand(UndoReadIdSql, connection);
                await using var undoDisposal = undo.ConfigureAwait(false);
                await undo.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
            {
                // The transaction was already aborted, or the connection is lost.
            }

            return Failed(exception);
        }

        return CreateFor(connection, id);
    }

    public static OutboxTransactionInquiry Failed(Exception exception)
        => new(null, () => (MessageDeliveryKind.OutboxOutcomeUnknown, exception));

    private static OutboxTransactionInquiry CreateFor(NpgsqlConnection connection, long id)
    {
        // Cloned now, because the context can have disposed its connection when it is asked.
        var separate = (NpgsqlConnection)((ICloneable)connection).Clone();

        return new(id, () => Ask(separate, id));
    }

    private static (MessageDeliveryKind Kind, Exception? Failure) Ask(
        NpgsqlConnection connection,
        long id)
    {
        try
        {
            // The connection must not enlist, which can turn a commit into a prepared transaction.
            using var suppression = new TransactionScope(TransactionScopeOption.Suppress);
            connection.Open();

            try
            {
                using var command = new NpgsqlCommand("SELECT txid_status(@id)", connection);
                command.Parameters.AddWithValue("@id", id);

                return command.ExecuteScalar() switch
                {
                    "committed" => (MessageDeliveryKind.OutboxCommitted, null),
                    "aborted" => (MessageDeliveryKind.OutboxRolledBack, null),
                    "in progress" => (MessageDeliveryKind.OutboxOutcomeUnknown, null),
                    _ => (
                        MessageDeliveryKind.OutboxOutcomeUnknown,
                        new InvalidOperationException(
                            OutboxResources.PostgresTransactionInquiry_Ask_OutcomeUnknown))
                };
            }
            finally
            {
                connection.Close();
            }
        }
        catch (Exception exception)
        {
            return (MessageDeliveryKind.OutboxOutcomeUnknown, exception);
        }
    }
}
