using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Mocha.EntityFrameworkCore;
using Npgsql;

namespace Mocha.Outbox;

/// <summary>
/// Asks the database before an observed commit which outbox rows the transaction holds, and resolves a
/// commit that throws.
/// </summary>
internal sealed class OutboxCommitProbeInterceptor : DbTransactionInterceptor
{
    private const string Savepoint = "mocha_outbox_probe";

    public override InterceptionResult TransactionCommitting(
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result)
    {
        if (FindTracking(eventData) is { } notifications)
        {
            var (rows, failure) = Probe(eventData, transaction, notifications.BeginProbe());
            notifications.Probed(rows, failure);
        }

        return result;
    }

    public override ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        return FindTracking(eventData) is { } notifications
            ? ProbeAsync(notifications, transaction, eventData, result, cancellationToken)
            : new(result);
    }

    public override void TransactionFailed(
        DbTransaction transaction,
        TransactionErrorEventData eventData)
    {
        if (eventData.Action == "Commit" && FindNotifications(eventData) is { } notifications)
        {
            notifications.CommitFailed(
                eventData.Context!,
                eventData.TransactionId,
                eventData.Exception,
                OutboxRowQuery.IsRejected(eventData.Exception));
        }
    }

    public override Task TransactionFailedAsync(
        DbTransaction transaction,
        TransactionErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        TransactionFailed(transaction, eventData);
        return Task.CompletedTask;
    }

    private static OutboxDeliveryNotifications? FindNotifications(TransactionEventData eventData)
        => OutboxDeliveryNotifications.AnyCreated && eventData.Context is { } context
            ? context.GetService<DbContextOutboxState>().Notifications
            : null;

    private static OutboxDeliveryNotifications? FindTracking(TransactionEventData eventData)
    {
        var notifications = FindNotifications(eventData);

        return notifications?.IsTracking(eventData.TransactionId) == true ? notifications : null;
    }

    private static async ValueTask<InterceptionResult> ProbeAsync(
        OutboxDeliveryNotifications notifications,
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken)
    {
        var (rows, failure) = await ProbeAsync(
                eventData,
                transaction,
                notifications.BeginProbe(),
                cancellationToken)
            .ConfigureAwait(false);
        notifications.Probed(rows, failure);

        return result;
    }

    // A question that fails must not abort a transaction that can still commit, so it runs after a
    // savepoint. An aborted transaction and a lost connection hold none of the rows.
    private static (HashSet<Guid>? Rows, Exception? Failure) Probe(
        TransactionEventData eventData,
        DbTransaction transaction,
        Guid[] rowIds)
    {
        if (transaction.Connection is not { } connection)
        {
            return (null, null);
        }

        try
        {
            using var command = CreateCommand(eventData, transaction, connection, rowIds);

            return (OutboxRowQuery.Read(command), null);
        }
        catch (PostgresException exception)
            when (exception.SqlState == PostgresErrorCodes.InFailedSqlTransaction)
        {
            return ([], null);
        }
        catch (DbException exception)
        {
            try
            {
                transaction.Rollback(Savepoint);
            }
            catch (Exception ex) when (ex is DbException or InvalidOperationException)
            {
                return ([], null);
            }

            return (null, exception);
        }
    }

    private static async ValueTask<(HashSet<Guid>? Rows, Exception? Failure)> ProbeAsync(
        TransactionEventData eventData,
        DbTransaction transaction,
        Guid[] rowIds,
        CancellationToken cancellationToken)
    {
        if (transaction.Connection is not { } connection)
        {
            return (null, null);
        }

        try
        {
            var command = CreateCommand(eventData, transaction, connection, rowIds);
            await using var commandDisposal = command.ConfigureAwait(false);

            return (await OutboxRowQuery.ReadAsync(command, cancellationToken).ConfigureAwait(false), null);
        }
        catch (PostgresException exception)
            when (exception.SqlState == PostgresErrorCodes.InFailedSqlTransaction)
        {
            return ([], null);
        }
        catch (DbException exception)
        {
            try
            {
                await transaction.RollbackAsync(Savepoint, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DbException or InvalidOperationException)
            {
                return ([], null);
            }

            return (null, exception);
        }
    }

    private static DbCommand CreateCommand(
        TransactionEventData eventData,
        DbTransaction transaction,
        DbConnection connection,
        Guid[] rowIds)
    {
        var command = OutboxRowQuery.CreateCommand(eventData.Context!, connection, rowIds);
        command.Transaction = transaction;
        command.CommandText = $"SAVEPOINT {Savepoint}; {command.CommandText}";

        return command;
    }
}
