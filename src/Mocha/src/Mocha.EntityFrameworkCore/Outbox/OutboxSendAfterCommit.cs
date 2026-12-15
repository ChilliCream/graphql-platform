using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Mocha.EntityFrameworkCore;

/// <summary>
/// Sends the outbox messages of a consumer transaction right after it commits, and leaves them to the outbox
/// processor when that send does not complete.
/// </summary>
internal sealed class OutboxSendAfterCommit(Type contextType)
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Runs <paramref name="commit"/> and then sends the outbox messages it committed, when the context has an
    /// outbox transaction dispatcher.
    /// </summary>
    public ValueTask CommitAsync(
        IConsumeContext context,
        ConsumerDelegate next,
        DbContext dbContext,
        IDbContextTransaction transaction,
        Func<IConsumeContext, ConsumerDelegate, IDbContextTransaction, ValueTask> commit)
    {
        var dispatcher = context.Services.GetKeyedService<IOutboxTransactionDispatcher>(contextType);
        var state = dispatcher is null ? null : dbContext.GetInfrastructure().GetService<DbContextOutboxState>();

        if (dispatcher is null || state is null)
        {
            return commit(context, next, transaction);
        }

        return CommitAndDispatchAsync(context, next, dbContext, transaction, commit, dispatcher, state);
    }

    private static async ValueTask CommitAndDispatchAsync(
        IConsumeContext context,
        ConsumerDelegate next,
        DbContext dbContext,
        IDbContextTransaction transaction,
        Func<IConsumeContext, ConsumerDelegate, IDbContextTransaction, ValueTask> commit,
        IOutboxTransactionDispatcher dispatcher,
        DbContextOutboxState state)
    {
        var transactionId = transaction.TransactionId;

        state.SuppressCommitSignal = true;

        try
        {
            await commit(context, next, transaction).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A commit that took effect before it failed still has messages for the processor.
            SignalUnsignaledCommit(state, dbContext);
            throw;
        }
        finally
        {
            state.SuppressCommitSignal = false;
        }

        if (state.HasUnsignaledCommit)
        {
            state.HasUnsignaledCommit = false;

            await DispatchAsync(context, dispatcher, dbContext, transactionId).ConfigureAwait(false);
        }
    }

    private static void SignalUnsignaledCommit(DbContextOutboxState state, DbContext dbContext)
    {
        if (state.HasUnsignaledCommit)
        {
            state.HasUnsignaledCommit = false;
            dbContext.GetMessagingServices().OutboxSignal?.Set();
        }
    }

    private static async ValueTask DispatchAsync(
        IConsumeContext context,
        IOutboxTransactionDispatcher dispatcher,
        DbContext dbContext,
        Guid transactionId)
    {
        var sent = false;

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
            timeout.CancelAfter(s_timeout);

            sent = await dispatcher.DispatchAsync(dbContext, transactionId, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            context.Services.GetService<ILogger<OutboxSendAfterCommit>>()?.OutboxSendAfterCommitFailed(exception);
        }

        if (!sent)
        {
            dbContext.GetMessagingServices().OutboxSignal?.Set();
        }
    }
}
