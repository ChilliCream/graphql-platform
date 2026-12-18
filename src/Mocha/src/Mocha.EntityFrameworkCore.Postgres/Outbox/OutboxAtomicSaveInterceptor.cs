using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Mocha.EntityFrameworkCore;
using Npgsql;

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

    /// <inheritdoc />
    public override void SaveChangesFailed(DbContextErrorEventData eventData)
        => FailSave(eventData.Context, eventData.Exception);

    /// <inheritdoc />
    public override Task SaveChangesFailedAsync(
        DbContextErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        FailSave(eventData.Context, eventData.Exception);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override void SaveChangesCanceled(DbContextEventData eventData)
        => FailSave(eventData.Context, null);

    /// <inheritdoc />
    public override Task SaveChangesCanceledAsync(
        DbContextEventData eventData,
        CancellationToken cancellationToken = default)
    {
        FailSave(eventData.Context, null);
        return Task.CompletedTask;
    }

    private static void CompleteSave(DbContext? context)
    {
        if (context is not null)
        {
            var state = context.GetService<DbContextOutboxState>();
            state.EndSave(succeeded: true);
            state.Notifications?.Saved(context, state.ExternalTransactionId);
        }
    }

    private static void FailSave(DbContext? context, Exception? exception)
    {
        if (context is not null)
        {
            var state = context.GetService<DbContextOutboxState>();
            state.EndSave(succeeded: false);
            state.Notifications?.SaveFailed(context, IsRejected(exception));
        }
    }

    private static bool IsRejected(Exception? exception)
    {
        if (exception is DbUpdateConcurrencyException)
        {
            return true;
        }

        for (; exception is not null; exception = exception.InnerException)
        {
            if (exception is PostgresException)
            {
                return true;
            }
        }

        return false;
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
