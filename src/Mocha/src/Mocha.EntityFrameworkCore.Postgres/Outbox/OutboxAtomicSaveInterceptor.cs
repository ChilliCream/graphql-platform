using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Mocha.EntityFrameworkCore;

namespace Mocha.Outbox;

/// <summary>
/// Rejects a save that would write added outbox messages outside a transaction, and gives the added outbox
/// messages of a save the identifier of its transaction.
/// </summary>
internal sealed class OutboxAtomicSaveInterceptor : SaveChangesInterceptor
{
    /// <inheritdoc />
    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        PrepareSave(eventData.Context);
        return result;
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        PrepareSave(eventData.Context);
        return new(result);
    }

    /// <inheritdoc />
    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        CompleteSave(eventData.Context, succeeded: true);
        return result;
    }

    /// <inheritdoc />
    public override ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        CompleteSave(eventData.Context, succeeded: true);
        return new(result);
    }

    /// <inheritdoc />
    public override void SaveChangesFailed(DbContextErrorEventData eventData)
        => CompleteSave(eventData.Context, succeeded: false);

    /// <inheritdoc />
    public override Task SaveChangesFailedAsync(
        DbContextErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        CompleteSave(eventData.Context, succeeded: false);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override void SaveChangesCanceled(DbContextEventData eventData)
        => CompleteSave(eventData.Context, succeeded: false);

    /// <inheritdoc />
    public override Task SaveChangesCanceledAsync(
        DbContextEventData eventData,
        CancellationToken cancellationToken = default)
    {
        CompleteSave(eventData.Context, succeeded: false);
        return Task.CompletedTask;
    }

    private static void CompleteSave(DbContext? context, bool succeeded)
    {
        if (context is not null)
        {
            var state = context.GetService<DbContextOutboxState>();
            state.EndSave(succeeded);
            state.Notifications?.Saved(context, succeeded);
        }
    }

    private static void PrepareSave(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        var isAtomic = IsSaveAtomic(context);
        var state = context.GetService<DbContextOutboxState>();
        state.BeginSave();

        if (isAtomic && !state.HasStagedMessages)
        {
            return;
        }

        foreach (var entry in context.ChangeTracker.Entries<OutboxMessage>())
        {
            if (entry.State != EntityState.Added)
            {
                continue;
            }

            if (!isAtomic)
            {
                throw ThrowHelper.OutboxRequiresAtomicSave(context.GetType());
            }

            var id = state.GetSaveTransactionId(context, entry.Entity.Id);
            entry.Entity.TransactionId = id;
            state.Notifications?.Saving(entry.Entity, id);
        }
    }

    private static bool IsSaveAtomic(DbContext context)
        => context.Database.AutoTransactionBehavior != AutoTransactionBehavior.Never
            || context.Database.CurrentTransaction is not null
            || context.HasSystemTransaction();
}
