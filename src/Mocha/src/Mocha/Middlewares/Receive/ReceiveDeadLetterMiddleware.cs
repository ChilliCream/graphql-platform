using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mocha.Features;

namespace Mocha.Middlewares;

/// <summary>
/// Final receive-pipeline safety net that guarantees unconsumed messages are forwarded to the
/// endpoint-specific skipped endpoint, or the fault endpoint when no skipped endpoint is configured.
/// </summary>
/// <remarks>
/// Exceptions from downstream middleware are swallowed after logging because dead-lettering is the
/// terminal reliability behavior for this pipeline branch.
/// Without this middleware, poison/unhandled messages can stay in the normal receive flow and be
/// repeatedly retried, wasting throughput and making the failure harder to diagnose and recover.
/// </remarks>
internal sealed class ReceiveDeadLetterMiddleware(
    DispatchEndpoint deadLetterEndpoint,
    IMessagingPools pools,
    ILogger<ReceiveDeadLetterMiddleware> logger)
{
    public async ValueTask InvokeAsync(IReceiveContext context, ReceiveDelegate next)
    {
        var feature = context.Features.GetOrSet<ReceiveConsumerFeature>();

        try
        {
            await next(context).ConfigureAwait(false);
        }
        catch (Exception ex) when (!context.CancellationToken.IsCancellationRequested)
        {
            logger.ExceptionOccurred(ex);
        }

        if (!feature.MessageConsumed)
        {
            // Re-dispatch the original envelope as-is so diagnostics and payload stay intact.
            var dispatchContext = pools.DispatchContext.Get();
            try
            {
                dispatchContext.Initialize(
                    context.Services,
                    deadLetterEndpoint,
                    context.Runtime,
                    context.MessageType,
                    context.CancellationToken);

                dispatchContext.Envelope = context.Envelope;

                await deadLetterEndpoint.ExecuteAsync(dispatchContext).ConfigureAwait(false);
                logger.MessageSkipped(context.MessageId, deadLetterEndpoint.Destination?.Address ?? deadLetterEndpoint.Address);
            }
            finally
            {
                pools.DispatchContext.Return(dispatchContext);
            }

            // Mark consumed to prevent duplicate settlement/forwarding decisions downstream.
            feature.MessageConsumed = true;
        }
    }

    public static ReceiveMiddlewareConfiguration Create()
        => new(
            static (context, next) =>
            {
                // Handling an exception here would finish the record. A stream endpoint also passes over a
                // record that no handler takes, and never moves it.
                if (context.Endpoint is StreamEndpoint)
                {
                    return next;
                }

                var deadLetterEndpoint =
                    context.Endpoint.Features.Get<ReceiveSkippedEndpointFeature>()?.Endpoint
                    ?? context.Endpoint.Features.Get<ReceiveFaultEndpointFeature>()?.Endpoint;

                if (deadLetterEndpoint is null)
                {
                    return next;
                }

                var pools = context.Services.GetRequiredService<IMessagingPools>();
                var logger = context.Services.GetRequiredService<ILogger<ReceiveDeadLetterMiddleware>>();
                var middleware = new ReceiveDeadLetterMiddleware(deadLetterEndpoint, pools, logger);
                return ctx => middleware.InvokeAsync(ctx, next);
            },
            "DeadLetter");
}

internal static partial class ReceiveDeadLetterMiddlewareLogs
{
    [LoggerMessage(
        LogLevel.Critical,
        "An exception occurred while processing the message. The message will be moved to the dead-letter endpoint.")]
    public static partial void ExceptionOccurred(this ILogger<ReceiveDeadLetterMiddleware> logger, Exception ex);
}
