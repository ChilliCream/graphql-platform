using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Mocha.EntityFrameworkCore;

namespace Mocha.Outbox;

internal sealed class OutboxAbortedCommitInterceptor : DbTransactionInterceptor
{
    private const string Probe = "SELECT 1";

    public override InterceptionResult TransactionCommitting(
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result)
    {
        if (FindObserved(eventData) is { } notifications && !AcceptsStatements(transaction))
        {
            notifications.MarkOutcomeUnknown(eventData.Context!, eventData.TransactionId);
        }

        return result;
    }

    public override ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        return FindObserved(eventData) is { } notifications
            ? ProbeAsync(notifications, transaction, eventData, result, cancellationToken)
            : new(result);
    }

    private static async ValueTask<InterceptionResult> ProbeAsync(
        OutboxDeliveryNotifications notifications,
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken)
    {
        if (!await AcceptsStatementsAsync(transaction, cancellationToken).ConfigureAwait(false))
        {
            notifications.MarkOutcomeUnknown(eventData.Context!, eventData.TransactionId);
        }

        return result;
    }

    private static OutboxDeliveryNotifications? FindObserved(TransactionEventData eventData)
    {
        if (!OutboxDeliveryNotifications.AnyCreated || eventData.Context is not { } context)
        {
            return null;
        }

        var notifications = context.GetService<DbContextOutboxState>().Notifications;

        return notifications?.IsTracking(eventData.TransactionId) == true ? notifications : null;
    }

    private static bool AcceptsStatements(DbTransaction transaction)
    {
        if (transaction.Connection is not { } connection)
        {
            return false;
        }

        try
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = Probe;
            command.ExecuteScalar();

            return true;
        }
        catch (DbException)
        {
            return false;
        }
    }

    private static async ValueTask<bool> AcceptsStatementsAsync(
        DbTransaction transaction,
        CancellationToken cancellationToken)
    {
        if (transaction.Connection is not { } connection)
        {
            return false;
        }

        try
        {
            var command = connection.CreateCommand();
            await using var commandDisposal = command.ConfigureAwait(false);
            command.Transaction = transaction;
            command.CommandText = Probe;
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

            return true;
        }
        catch (DbException)
        {
            return false;
        }
    }
}
