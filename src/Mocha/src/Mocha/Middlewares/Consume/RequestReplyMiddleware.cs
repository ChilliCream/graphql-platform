using Microsoft.Extensions.DependencyInjection;

namespace Mocha;

internal static class RequestReplyMiddleware
{
    internal const string Key = "Reply";

    private static async ValueTask InvokeAsync(IConsumeContext context, ConsumerDelegate next)
    {
        try
        {
            await next(context).ConfigureAwait(false);

            // Copy request metadata (correlation/saga-related headers) onto the reply path.
            if (context.Features.Get<RequestResponseFeature>() is { Response: var response }
                && context.TryCreateResponseOptions(out var options))
            {
                var dispatcher = context.Services.GetRequiredService<IMessageBus>();
                await dispatcher.ReplyAsync(response, options, context.CancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            context.Features.Set<RequestResponseFeature>(null);
        }
    }

    internal static ConsumerMiddlewareConfiguration Create()
        => new(static (_, next) => context => InvokeAsync(context, next), Key);
}
