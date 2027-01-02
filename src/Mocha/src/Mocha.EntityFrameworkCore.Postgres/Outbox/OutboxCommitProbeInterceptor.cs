using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Mocha.EntityFrameworkCore;
using Mocha.EntityFrameworkCore.Postgres.Properties;
using Npgsql;

namespace Mocha.Outbox;

/// <summary>
/// Asks the database before an observed commit which outbox rows and scheduled messages the
/// transaction holds, and resolves a commit that throws. Under SERIALIZABLE it reads no table.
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
    {
        if (MarkRolledBack(eventData) is { } notifications)
        {
            var (id, rows, failure) = SelectKeptRows(eventData, transaction, notifications);
            notifications.RolledBackToSavepoint(id, rows, failure);
        }
    }

    public override Task RolledBackToSavepointAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        CancellationToken cancellationToken = default)
    {
        return MarkRolledBack(eventData) is { } notifications
            ? RolledBackToSavepointAsync(notifications, transaction, eventData)
            : Task.CompletedTask;
    }

    // Returns the notifications when the kept rows have to be looked up now, because the
    // application can commit the transaction without EF Core.
    private static OutboxDeliveryNotifications? MarkRolledBack(TransactionEventData eventData)
    {
        var notifications = FindNotifications(eventData);
        notifications?.MarkUncertain(eventData.TransactionId);

        return notifications?.IsTrackingExternal(eventData.TransactionId) == true
            ? notifications
            : null;
    }

    private static async Task RolledBackToSavepointAsync(
        OutboxDeliveryNotifications notifications,
        DbTransaction transaction,
        TransactionEventData eventData)
    {
        var (id, rows, failure) = await SelectKeptRowsAsync(eventData, transaction, notifications)
            .ConfigureAwait(false);
        notifications.RolledBackToSavepoint(id, rows, failure);
    }

    private static (long? TransactionId, HashSet<Guid>? Rows, Exception? Failure) SelectKeptRows(
        TransactionEventData eventData,
        DbTransaction transaction,
        OutboxDeliveryNotifications notifications)
    {
        if (transaction.Connection is not { } connection
            || transaction.IsolationLevel == IsolationLevel.Serializable)
        {
            return (null, null, CannotReadRows());
        }

        try
        {
            using var command = CreateKeptRowsCommand(
                eventData,
                transaction,
                connection,
                notifications);

            var (id, rows) = OutboxRowQuery.ReadWithTransactionId(command);

            return (id, rows, null);
        }
        catch (DbException exception)
        {
            try
            {
                transaction.Rollback(Savepoint);
            }
            catch (Exception ex) when (ex is DbException or InvalidOperationException)
            {
                // The transaction cannot commit anymore.
            }

            return (null, null, exception);
        }
    }

    private static async ValueTask<(long? TransactionId, HashSet<Guid>? Rows, Exception? Failure)>
        SelectKeptRowsAsync(
            TransactionEventData eventData,
            DbTransaction transaction,
            OutboxDeliveryNotifications notifications)
    {
        if (transaction.Connection is not { } connection
            || transaction.IsolationLevel == IsolationLevel.Serializable)
        {
            return (null, null, CannotReadRows());
        }

        try
        {
            var command = CreateKeptRowsCommand(eventData, transaction, connection, notifications);
            await using var commandDisposal = command.ConfigureAwait(false);

            // The savepoint is rolled back, so the question runs even when the caller cancels.
            var (id, rows) = await OutboxRowQuery
                .ReadWithTransactionIdAsync(command, CancellationToken.None)
                .ConfigureAwait(false);

            return (id, rows, null);
        }
        catch (DbException exception)
        {
            try
            {
                await transaction
                    .RollbackAsync(Savepoint, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DbException or InvalidOperationException)
            {
                // The transaction cannot commit anymore.
            }

            return (null, null, exception);
        }
    }

    private static DbCommand CreateKeptRowsCommand(
        TransactionEventData eventData,
        DbTransaction transaction,
        DbConnection connection,
        OutboxDeliveryNotifications notifications)
    {
        var command = OutboxRowQuery.CreateCommand(
            eventData.Context!,
            connection,
            notifications.GetWrittenRows());
        command.Transaction = transaction;
        // The id tells which of the rows the current transaction can hold.
        command.CommandText =
            $"SAVEPOINT {Savepoint}; SELECT txid_current(); {command.CommandText}; "
            + $"RELEASE SAVEPOINT {Savepoint}";

        return command;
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
        var trackedRows = notifications.BeginProbe();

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
                trackedRows,
                readsRows);
            var rows = OutboxRowQuery.Read(command);

            return readsRows ? (rows, null) : AnswerWithoutReading(notifications);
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
        var trackedRows = notifications.BeginProbe();

        if (transaction.Connection is not { } connection)
        {
            return (null, null);
        }

        var readsRows = transaction.IsolationLevel != IsolationLevel.Serializable;

        try
        {
            var command = CreateCommand(
                eventData,
                transaction,
                connection,
                trackedRows,
                readsRows);
            await using var commandDisposal = command.ConfigureAwait(false);
            var rows = await OutboxRowQuery
                .ReadAsync(command, cancellationToken)
                .ConfigureAwait(false);

            return readsRows ? (rows, null) : AnswerWithoutReading(notifications);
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

    // A transaction that accepts statements holds the written rows, unless that is uncertain.
    private static (HashSet<Guid>? Rows, Exception? Failure) AnswerWithoutReading(
        OutboxDeliveryNotifications notifications)
        => notifications.GetRowsWithoutReading() is { } rows
            ? (rows, null)
            : (null, CannotReadRows());

    private static InvalidOperationException CannotReadRows()
        => new(OutboxResources.OutboxCommitProbeInterceptor_CannotReadRows);

    private static DbCommand CreateCommand(
        TransactionEventData eventData,
        DbTransaction transaction,
        DbConnection connection,
        TrackedRows trackedRows,
        bool readsRows)
    {
        var command = readsRows
            ? OutboxRowQuery.CreateCommand(eventData.Context!, connection, trackedRows)
            : connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = readsRows
            ? $"SAVEPOINT {Savepoint}; {command.CommandText}"
            : $"SAVEPOINT {Savepoint}";

        return command;
    }
}
