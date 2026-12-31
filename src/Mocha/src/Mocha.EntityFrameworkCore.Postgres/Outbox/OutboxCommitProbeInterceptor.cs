using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Mocha.EntityFrameworkCore;
using Npgsql;

namespace Mocha.Outbox;

/// <summary>
/// Asks the database before an observed commit which outbox rows the transaction holds, and resolves a
/// commit that throws. Under SERIALIZABLE it does not read the outbox table.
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
            var (rows, failure) = Probe(eventData, transaction, notifications);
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

    public override void RolledBackToSavepoint(
        DbTransaction transaction,
        TransactionEventData eventData)
        => FindNotifications(eventData)?.MarkUncertain(eventData.TransactionId);

    public override Task RolledBackToSavepointAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        CancellationToken cancellationToken = default)
    {
        RolledBackToSavepoint(transaction, eventData);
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
                notifications,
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
        OutboxDeliveryNotifications notifications)
    {
        var rowIds = notifications.BeginProbe();

        if (transaction.Connection is not { } connection)
        {
            return (null, null);
        }

        // Reading the table under SERIALIZABLE can make a commit fail that would have succeeded.
        var readsRows = transaction.IsolationLevel != IsolationLevel.Serializable;

        try
        {
            using var command = CreateCommand(
                eventData,
                transaction,
                connection,
                rowIds,
                readsRows);
            var rows = OutboxRowQuery.Read(command);

            return readsRows ? (rows, null) : AnswerWithoutReading(notifications, rowIds);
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
        OutboxDeliveryNotifications notifications,
        CancellationToken cancellationToken)
    {
        var rowIds = notifications.BeginProbe();

        if (transaction.Connection is not { } connection)
        {
            return (null, null);
        }

        var readsRows = transaction.IsolationLevel != IsolationLevel.Serializable;

        try
        {
            var command = CreateCommand(eventData, transaction, connection, rowIds, readsRows);
            await using var commandDisposal = command.ConfigureAwait(false);
            var rows = await OutboxRowQuery
                .ReadAsync(command, cancellationToken)
                .ConfigureAwait(false);

            return readsRows ? (rows, null) : AnswerWithoutReading(notifications, rowIds);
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

    // A transaction that accepts statements holds every tracked row, unless that is uncertain.
    private static (HashSet<Guid>? Rows, Exception? Failure) AnswerWithoutReading(
        OutboxDeliveryNotifications notifications,
        Guid[] rowIds)
        => notifications.HasUncertainRows
            ? (null, new InvalidOperationException(
                "The outbox rows cannot be read under SERIALIZABLE isolation."))
            : ([.. rowIds], null);

    private static DbCommand CreateCommand(
        TransactionEventData eventData,
        DbTransaction transaction,
        DbConnection connection,
        Guid[] rowIds,
        bool readsRows)
    {
        var command = readsRows
            ? OutboxRowQuery.CreateCommand(eventData.Context!, connection, rowIds)
            : connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = readsRows
            ? $"SAVEPOINT {Savepoint}; {command.CommandText}"
            : $"SAVEPOINT {Savepoint}";

        return command;
    }
}
