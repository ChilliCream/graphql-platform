using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Features;
using Mocha.Mediator;

namespace Mocha.EntityFrameworkCore;

/// <summary>
/// Wraps only commands in a database transaction unless
/// <see cref="MediatorEntityFrameworkOptions.ShouldCreateTransaction"/> decides otherwise; handlers save their own
/// changes. Rolls back on an exception or when a failure check rejects the final response.
/// </summary>
internal sealed class EntityFrameworkTransactionMiddleware(
    Type dbContextType,
    Func<IMediatorContext, bool>? shouldCreateTransaction,
    FailureCheckFeature? failureChecks)
{
    public async ValueTask InvokeAsync(IMediatorContext context, MediatorDelegate next)
    {
        if (shouldCreateTransaction is not null && !shouldCreateTransaction(context))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var dbContext = (DbContext)context.Services.GetRequiredService(dbContextType);
        var strategy = dbContext.Database.CreateExecutionStrategy();

        if (strategy.RetriesOnFailure)
        {
            await strategy
                .ExecuteAsync(
                    ct => ExecuteAttemptAsync(context, next, dbContext, ct),
                    context.CancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            await ExecuteAttemptAsync(context, next, dbContext, context.CancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ExecuteAttemptAsync(
        IMediatorContext context,
        MediatorDelegate next,
        DbContext dbContext,
        CancellationToken cancellationToken)
    {
        var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var transactionDisposal = transaction.ConfigureAwait(false);

        try
        {
            await next(context).ConfigureAwait(false);

            if (failureChecks is null || !failureChecks.IsFailure(context.Result))
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);

            throw;
        }

        // Cancellation does not replace a returned failure with an exception.
        await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
    }

    public static MediatorMiddlewareConfiguration Create()
        => new(
            static (factoryCtx, next) =>
            {
                var feature = factoryCtx.Features.GetRequired<EntityFrameworkTransactionFeature>();

                // When no custom predicate is set, apply the default policy at compile
                // time: commands get transactions, queries and notifications do not.
                // This eliminates the middleware entirely from those pipelines (zero cost).
                if (feature.ShouldCreateTransaction is null
                    && (factoryCtx.IsQuery() || factoryCtx.IsNotification()))
                {
                    return next;
                }

                var middleware = new EntityFrameworkTransactionMiddleware(
                    feature.ContextType,
                    feature.ShouldCreateTransaction,
                    factoryCtx.Features.Get<FailureCheckFeature>());

                return ctx => middleware.InvokeAsync(ctx, next);
            },
            "EntityFrameworkTransaction");
}
