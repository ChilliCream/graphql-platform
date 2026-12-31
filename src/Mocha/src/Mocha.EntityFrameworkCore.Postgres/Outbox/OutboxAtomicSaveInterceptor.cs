using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Mocha.EntityFrameworkCore;
using Npgsql;

namespace Mocha.Outbox;

/// <summary>
/// Rejects a save that would write added outbox messages outside a transaction, gives the added
/// outbox messages of a save the identifier of its transaction, and resolves what became of a save.
/// </summary>
internal sealed class OutboxAtomicSaveInterceptor : SaveChangesInterceptor, IDbCommandInterceptor
{
    /// <inheritdoc />
    public void CommandCanceled(DbCommand command, CommandEndEventData eventData)
    {
        // A cancellation that the server does not answer breaks the connection.
        if (OutboxDeliveryNotifications.AnyCreated
            && eventData.Context is { } context
            && command.Connection is NpgsqlConnection connection
            && connection.FullState.HasFlag(ConnectionState.Broken))
        {
            context.GetService<DbContextOutboxState>().Notifications?.SessionLost();
        }
    }

    /// <inheritdoc />
    public Task CommandCanceledAsync(
        DbCommand command,
        CommandEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        CommandCanceled(command, eventData);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result)
    {
        if (FindSaveWithoutInquiry(eventData.Context) is { } state)
        {
            AttachInquiry(state, CreateInquiry(eventData.Context));
        }

        return result;
    }

    /// <inheritdoc />
    public async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        if (FindSaveWithoutInquiry(eventData.Context) is { } state
            && NeedsInquiry(eventData.Context))
        {
            AttachInquiry(
                state,
                await CreateInquiryAsync(eventData.Context).ConfigureAwait(false));
        }

        return result;
    }

    /// <inheritdoc />
    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        PrepareSave(eventData.Context, CreateInquiry(eventData.Context));
        return result;
    }

    /// <inheritdoc />
    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        var inquiry = NeedsInquiry(eventData.Context)
            ? await CreateInquiryAsync(eventData.Context).ConfigureAwait(false)
            : null;
        PrepareSave(eventData.Context, inquiry);

        return result;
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
    public override InterceptionResult ThrowingConcurrencyException(
        ConcurrencyExceptionEventData eventData,
        InterceptionResult result)
    {
        // EF Core reports a thrown concurrency conflict nowhere else, and an interceptor can still
        // suppress it.
        RememberConflict(eventData);
        return result;
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult> ThrowingConcurrencyExceptionAsync(
        ConcurrencyExceptionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        RememberConflict(eventData);
        return new(result);
    }

    /// <inheritdoc />
    public override void SaveChangesCanceled(DbContextEventData eventData)
    {
        if (CancelSave(eventData.Context) is not { } notifications)
        {
            return;
        }

        var context = eventData.Context!;
        var rowIds = notifications.GetSavingRowIds();

        try
        {
            context.Database.OpenConnection();

            try
            {
                using var command = OutboxRowQuery.CreateCommand(
                    context,
                    context.Database.GetDbConnection(),
                    rowIds);
                notifications.SaveCancelled(OutboxRowQuery.Read(command), null);
            }
            finally
            {
                context.Database.CloseConnection();
            }
        }
        catch (DbException exception)
        {
            notifications.SaveCancelled(null, exception);
        }
    }

    /// <inheritdoc />
    public override Task SaveChangesCanceledAsync(
        DbContextEventData eventData,
        CancellationToken cancellationToken = default)
    {
        return CancelSave(eventData.Context) is { } notifications
            ? SelectSavedRowsAsync(eventData.Context!, notifications)
            : Task.CompletedTask;
    }

    // Without a transaction, only the database knows what a cancelled save wrote. Returns the
    // notifications of a save whose rows have to be looked up.
    private static OutboxDeliveryNotifications? CancelSave(DbContext? context)
    {
        var state = context?.GetService<DbContextOutboxState>();

        if (state is { Notifications.IsSavingRows: true }
            && context!.Database.CurrentTransaction is null
            && !context.HasSystemTransaction())
        {
            state.EndSave(succeeded: false);
            return state.Notifications;
        }

        FailSave(context, null);
        return null;
    }

    private static async Task SelectSavedRowsAsync(
        DbContext context,
        OutboxDeliveryNotifications notifications)
    {
        var rowIds = notifications.GetSavingRowIds();

        try
        {
            // The save is cancelled, the question about its rows is not.
            await context.Database
                .OpenConnectionAsync(CancellationToken.None)
                .ConfigureAwait(false);

            try
            {
                var (rows, failure) = await OutboxRowQuery
                    .SelectAsync(context, context.Database.GetDbConnection(), rowIds)
                    .ConfigureAwait(false);
                notifications.SaveCancelled(rows, failure);
            }
            finally
            {
                await context.Database.CloseConnectionAsync().ConfigureAwait(false);
            }
        }
        catch (DbException exception)
        {
            notifications.SaveCancelled(null, exception);
        }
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
            state.Notifications?.SaveFailed(
                context,
                exception,
                OutboxRowQuery.IsRejected(exception));
        }
    }

    private static void RememberConflict(ConcurrencyExceptionEventData eventData)
    {
        if (eventData.Context is { } context)
        {
            var state = context.GetService<DbContextOutboxState>();
            state.Notifications?.Conflicted(
                eventData.Exception,
                context.Database.CurrentTransaction?.TransactionId,
                isInOwnTransaction: state.SaveDatabaseTransactionId is null
                    && !context.HasSystemTransaction());
        }
    }

    // A row that is staged while the save runs, by an interceptor of the application, is only
    // known when the first command of the save runs.
    private static DbContextOutboxState? FindSaveWithoutInquiry(DbContext? context)
    {
        if (!OutboxDeliveryNotifications.AnyCreated || context is null)
        {
            return null;
        }

        var state = context.GetService<DbContextOutboxState>();

        return state is { IsSaving: true, SaveInquiry: null, Notifications.IsSavingRows: true }
            ? state
            : null;
    }

    private static void AttachInquiry(
        DbContextOutboxState state,
        OutboxTransactionInquiry? inquiry)
    {
        if (inquiry is not null)
        {
            state.SaveInquiry = inquiry;
            state.Notifications!.Attach(inquiry);
        }
    }

    // The database is asked later about observed rows that the save writes in a transaction that
    // the application ends without EF Core.
    private static bool NeedsInquiry([NotNullWhen(true)] DbContext? context)
    {
        var state = context?.GetService<DbContextOutboxState>();

        return state is { Notifications.HasStagedEntries: true }
            && PostgresTransactionInquiry.IsNeeded(context!, state.ExternalTransactionId);
    }

    private static OutboxTransactionInquiry? CreateInquiry(DbContext? context)
    {
        if (!NeedsInquiry(context))
        {
            return null;
        }

        var state = context.GetService<DbContextOutboxState>();

        if (state.FindInquiry(context) is { } read)
        {
            return read;
        }

        try
        {
            context.Database.OpenConnection();

            try
            {
                return state.ShareInquiry(
                    context,
                    PostgresTransactionInquiry.Create(
                        (NpgsqlConnection)context.Database.GetDbConnection()));
            }
            finally
            {
                context.Database.CloseConnection();
            }
        }
        catch (Exception exception)
        {
            return PostgresTransactionInquiry.Failed(exception);
        }
    }

    private static async ValueTask<OutboxTransactionInquiry> CreateInquiryAsync(DbContext context)
    {
        var state = context.GetService<DbContextOutboxState>();

        if (state.FindInquiry(context) is { } read)
        {
            return read;
        }

        try
        {
            // The id is read for the observer, so the cancellation of the save does not stop it.
            await context.Database
                .OpenConnectionAsync(CancellationToken.None)
                .ConfigureAwait(false);

            try
            {
                return state.ShareInquiry(
                    context,
                    await PostgresTransactionInquiry
                        .CreateAsync((NpgsqlConnection)context.Database.GetDbConnection())
                        .ConfigureAwait(false));
            }
            finally
            {
                await context.Database.CloseConnectionAsync().ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            return PostgresTransactionInquiry.Failed(exception);
        }
    }

    private static void PrepareSave(DbContext? context, OutboxTransactionInquiry? inquiry)
    {
        if (context is null)
        {
            return;
        }

        var isAtomic = IsSaveAtomic(context);
        var state = context.GetService<DbContextOutboxState>();
        state.BeginSave(context);
        state.SaveInquiry = inquiry;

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
            state.Notifications?.Saving(context, entry.Entity, id, state.ExternalTransactionId);
        }
    }

    private static bool IsSaveAtomic(DbContext context)
        => context.Database.AutoTransactionBehavior != AutoTransactionBehavior.Never
            || context.Database.CurrentTransaction is not null
            || context.HasSystemTransaction();
}
