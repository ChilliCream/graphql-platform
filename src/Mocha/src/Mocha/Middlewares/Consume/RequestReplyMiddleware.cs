using Microsoft.Extensions.DependencyInjection;

namespace Mocha;

internal static class RequestReplyMiddleware
{
    internal const string Key = "RequestReply";

    private static async ValueTask InvokeAsync(IConsumeContext context, ConsumerDelegate next)
    {
        try
        {
            await next(context).ConfigureAwait(false);

            // Copy request metadata (correlation/saga-related headers) onto the reply path.
            if (context.Features.Get<RequestResponseFeature>()?.Response is { } response
                && context.TryCreateResponseOptions(out var options))
            {
                var dispatcher = context.Services.GetRequiredService<IMessageBus>();
                await dispatcher.ReplyAsync(response, options, context.CancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            if (context.Features.Get<RequestResponseFeature>() is { } slot)
            {
                slot.Response = null;
            }
        }
    }

    internal static ConsumerMiddlewareConfiguration Create()
        => new(
            static (factoryContext, next) =>
            {
                var routes = factoryContext.Consumer.Configuration!.Routes;
                if (!routes.Any(static route => route.Kind == InboundRouteKind.Request))
                {
                    return next;
                }

                return context => InvokeAsync(context, next);
            },
            Key);
}
