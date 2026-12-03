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
        CompleteSave(eventData.Context);
        return result;
    }

    /// <inheritdoc />
    public override ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        CompleteSave(eventData.Context);
        return new(result);
    }

    private static void CompleteSave(DbContext? context)
        => context?.GetService<DbContextOutboxState>().HasStagedMessages = false;

    private static void PrepareSave(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        var isAtomic = IsSaveAtomic(context);
        var state = context.GetService<DbContextOutboxState>();

        if (isAtomic && !state.HasStagedMessages)
        {
            return;
        }

        Guid? transactionId = null;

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

            transactionId ??= state.GetTransactionId(context, entry.Entity.Id);
            entry.Entity.TransactionId = transactionId;
        }
    }

    private static bool IsSaveAtomic(DbContext context)
        => context.Database.AutoTransactionBehavior != AutoTransactionBehavior.Never
            || context.Database.CurrentTransaction is not null
            || context.HasSystemTransaction();
}
