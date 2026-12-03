using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Mocha.EntityFrameworkCore;

namespace Mocha.Outbox;

/// <summary>
/// Rejects a save that would write added outbox messages outside a transaction.
/// </summary>
internal sealed class OutboxAtomicSaveInterceptor : SaveChangesInterceptor
{
    /// <inheritdoc />
    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        EnsureAtomicSave(eventData.Context);
        return result;
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        EnsureAtomicSave(eventData.Context);
        return new(result);
    }

    private static void EnsureAtomicSave(DbContext? context)
    {
        if (context is null || IsSaveAtomic(context))
        {
            return;
        }

        foreach (var entry in context.ChangeTracker.Entries<OutboxMessage>())
        {
            if (entry.State == EntityState.Added)
            {
                throw ThrowHelper.OutboxRequiresAtomicSave(context.GetType());
            }
        }
    }

    private static bool IsSaveAtomic(DbContext context)
        => context.Database.AutoTransactionBehavior != AutoTransactionBehavior.Never
            || context.Database.CurrentTransaction is not null
            || context.HasSystemTransaction();
}
