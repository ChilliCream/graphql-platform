using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Features;

namespace Mocha.EntityFrameworkCore;

internal sealed class EntityFrameworkSavepointConsumeMiddleware(Type contextType, FailureCheckFeature checks)
{
    private const string Savepoint = "__MochaRequest";

    private async ValueTask InvokeAsync(IConsumeContext context, ConsumerDelegate next)
    {
        var dbContext = (DbContext)context.Services.GetRequiredService(contextType);
        var transaction = dbContext.Database.CurrentTransaction;

        // Some providers, such as EF InMemory, do not open a transaction.
        if (transaction is null || !transaction.SupportsSavepoints)
        {
            throw ThrowHelper.SavepointsNotSupported(dbContext.GetType());
        }

        await transaction.CreateSavepointAsync(Savepoint, context.CancellationToken).ConfigureAwait(false);
        await next(context).ConfigureAwait(false);

        var response = context.Features.Get<RequestResponseFeature>();
        if (response is not null && (response.IsFailure ??= checks.IsFailure(response.Response)))
        {
            // A later save could otherwise write the handler's pending changes.
            dbContext.ChangeTracker.Clear();
            await transaction.RollbackToSavepointAsync(Savepoint, context.CancellationToken).ConfigureAwait(false);
        }
    }

    internal static ConsumerMiddlewareConfiguration Create(Type contextType)
        => new(
            (factoryContext, next) =>
            {
                var checks = factoryContext.Services.GetRequiredService<IFeatureCollection>()
                    .Get<FailureCheckFeature>();
                var routes = factoryContext.Consumer.Configuration!.Routes;
                if (checks is null || !routes.Any(route => route.Kind == InboundRouteKind.Request
                    && route.ResponseRuntimeType is { } responseType && checks.CanApply(responseType)))
                {
                    return next;
                }

                var middleware = new EntityFrameworkSavepointConsumeMiddleware(contextType, checks);
                return context => middleware.InvokeAsync(context, next);
            },
            "EntityFrameworkSavepoint");
}
