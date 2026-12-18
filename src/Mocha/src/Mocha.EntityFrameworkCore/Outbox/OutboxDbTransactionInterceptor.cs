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

    public override void CreatedSavepoint(DbTransaction transaction, TransactionEventData eventData)
    {
        if (eventData.Context is not { } context)
        {
            return;
        }

        var state = context.GetService<DbContextOutboxState>();
        state.Notifications ??= new OutboxDeliveryNotifications();
        state.Notifications.SavepointCreated(eventData.TransactionId);
    }

    public override Task CreatedSavepointAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        CancellationToken cancellationToken = default)
    {
        CreatedSavepoint(transaction, eventData);
        return Task.CompletedTask;
    }

    public override void ReleasedSavepoint(
        DbTransaction transaction,
        TransactionEventData eventData)
        => eventData.Context?.GetService<DbContextOutboxState>().Notifications?
            .SavepointReleased(eventData.TransactionId);

    public override Task ReleasedSavepointAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        CancellationToken cancellationToken = default)
    {
        ReleasedSavepoint(transaction, eventData);
        return Task.CompletedTask;
    }

    public override void RolledBackToSavepoint(
        DbTransaction transaction,
        TransactionEventData eventData)
        => eventData.Context?.GetService<DbContextOutboxState>().Notifications?
            .RolledBackToSavepoint(eventData.TransactionId);

    public override Task RolledBackToSavepointAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        CancellationToken cancellationToken = default)
    {
        RolledBackToSavepoint(transaction, eventData);
        return Task.CompletedTask;
    }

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
