using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Features;
using Mocha.Mediator;

namespace Mocha.EntityFrameworkCore;

/// <summary>
/// Mediator middleware that wraps command handling in a database transaction.
/// Commits on success and rolls back on failure. Handlers are responsible for
/// calling <see cref="DbContext.SaveChangesAsync(CancellationToken)"/> themselves.
/// Queries and notifications are excluded by default but can be opted in via
/// <see cref="MediatorEntityFrameworkOptions.ShouldCreateTransaction"/>.
/// </summary>
internal sealed class EntityFrameworkTransactionMiddleware(
    Type dbContextType,
    Func<IMediatorContext, bool>? shouldCreateTransaction)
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
                    async ct =>
                    {
                        var transaction =
                            await dbContext.Database
                                .BeginTransactionAsync(ct)
                                .ConfigureAwait(false);
                        await using var transactionDisposal = transaction.ConfigureAwait(false);

                        try
                        {
                            await next(context).ConfigureAwait(false);
                        }
                        catch
                        {
                            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);

                            throw;
                        }

                        await transaction.CommitAsync(ct).ConfigureAwait(false);
                    },
                    context.CancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            var transaction =
                await dbContext.Database
                    .BeginTransactionAsync(context.CancellationToken)
                    .ConfigureAwait(false);
            await using var transactionDisposal = transaction.ConfigureAwait(false);

            try
            {
                await next(context).ConfigureAwait(false);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);

                throw;
            }

            await transaction.CommitAsync(context.CancellationToken).ConfigureAwait(false);
        }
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
                    feature.ShouldCreateTransaction);

                return ctx => middleware.InvokeAsync(ctx, next);
            },
            "EntityFrameworkTransaction");
}
