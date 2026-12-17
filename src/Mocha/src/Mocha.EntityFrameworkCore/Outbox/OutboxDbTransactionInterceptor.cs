using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Mocha.EntityFrameworkCore;

/// <summary>
/// Signals the outbox processor of a context when a transaction commits in which the context wrote
/// outbox messages.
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
        => eventData.Context?.GetService<DbContextOutboxState>().Notifications?
            .Completed(eventData.TransactionId, committed: false);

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

        state.Notifications?.Completed(eventData.TransactionId, committed: true);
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
