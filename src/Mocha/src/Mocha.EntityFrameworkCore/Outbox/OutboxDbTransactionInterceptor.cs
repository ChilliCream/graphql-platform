using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Mocha.EntityFrameworkCore;

/// <summary>
/// Signals the outbox processor of a context when a transaction commits in which the context wrote
/// outbox messages, and tells what the context tracks how its transactions ended.
/// </summary>
internal sealed class OutboxDbTransactionInterceptor : DbTransactionInterceptor
{
    /// <inheritdoc />
    public override Task TransactionRolledBackAsync(
        DbTransaction transaction,
        TransactionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        TransactionRolledBack(transaction, eventData);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData)
    {
        if (eventData.Context is { } context)
        {
            context.GetService<DbContextOutboxState>().Notifications?
                .Completed(context, eventData.TransactionId, committed: false);
        }
    }

    /// <inheritdoc />
    public override void TransactionFailed(
        DbTransaction transaction,
        TransactionErrorEventData eventData)
    {
        // A failed rollback commits nothing. The database provider resolves a failed commit.
        if (eventData.Action == "Rollback")
        {
            TransactionRolledBack(transaction, eventData);
        }
    }

    /// <inheritdoc />
    public override Task TransactionFailedAsync(
        DbTransaction transaction,
        TransactionErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        TransactionFailed(transaction, eventData);
        return Task.CompletedTask;
    }

    public override DbTransaction TransactionStarted(
        DbConnection connection,
        TransactionEndEventData eventData,
        DbTransaction result)
    {
        if (eventData.Context is { } context)
        {
            context.GetService<DbContextOutboxState>().Notifications?
                .Replaced(eventData.TransactionId);
        }

        return result;
    }

    public override ValueTask<DbTransaction> TransactionStartedAsync(
        DbConnection connection,
        TransactionEndEventData eventData,
        DbTransaction result,
        CancellationToken cancellationToken = default)
        => new(TransactionStarted(connection, eventData, result));

    public override DbTransaction TransactionUsed(
        DbConnection connection,
        TransactionEventData eventData,
        DbTransaction result)
    {
        if (eventData.Context is { } context)
        {
            var state = context.GetService<DbContextOutboxState>();
            state.Notifications?.Replaced(eventData.TransactionId);
            state.ExternalTransactionId = eventData.TransactionId;
        }

        return result;
    }

    public override ValueTask<DbTransaction> TransactionUsedAsync(
        DbConnection connection,
        TransactionEventData eventData,
        DbTransaction result,
        CancellationToken cancellationToken = default)
        => new(TransactionUsed(connection, eventData, result));

    /// <inheritdoc />
    public override Task TransactionCommittedAsync(
        DbTransaction transaction,
        TransactionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        TransactionCommitted(transaction, eventData);

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData)
    {
        if (eventData.Context is not { } context)
        {
            return;
        }

        var state = context.GetService<DbContextOutboxState>();

        state.Notifications?.Completed(context, eventData.TransactionId, committed: true);
        if (state.HasUncommittedMessages)
        {
            state.HasUncommittedMessages = false;

            if (state.SuppressCommitSignal)
            {
                state.HasUnsignaledCommit = true;
                return;
            }

            var services = context.GetMessagingServices();
            var signal = services.OutboxSignal;
            signal?.Set();
        }
    }
}
