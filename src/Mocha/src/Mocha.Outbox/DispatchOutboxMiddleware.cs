using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;

namespace Mocha.Outbox;

/// <summary>
/// Dispatch middleware that redirects outgoing messages to the outbox store instead of sending
/// them to the transport.
/// </summary>
/// <remarks>
/// Messages of kind Publish, Send, Reply, or Fault replace the pipeline terminal with a persist step of
/// <see cref="IMessageOutbox"/> unless another terminal is already set. The remaining middleware still
/// runs. All other message kinds pass through unchanged. A dispatch that carries an
/// <see cref="IMessageOutbox"/> feature is persisted in that outbox.
/// </remarks>
public sealed class DispatchOutboxMiddleware
{
    private static readonly DispatchDelegate s_persistTarget = PersistAsync;

    /// <summary>
    /// Sets the outbox as the pipeline terminal for eligible messages and forwards the dispatch to the
    /// next middleware.
    /// </summary>
    /// <param name="context">The current dispatch context containing the message envelope and metadata.</param>
    /// <param name="next">The next middleware delegate in the dispatch pipeline.</param>
    /// <returns>A value task that completes when the remaining pipeline has completed.</returns>
    public ValueTask InvokeAsync(IDispatchContext context, DispatchDelegate next)
    {
        if (context.Headers.Get(MessageHeaders.MessageKind)
            is MessageKind.Publish
            or MessageKind.Send
            or MessageKind.Reply
            or MessageKind.Fault)
        {
            context.Features.GetOrSet<DispatchTargetFeature>().Target ??= s_persistTarget;
        }

        return next(context);
    }

    private static ValueTask PersistAsync(IDispatchContext context)
    {
        var envelope = context.Envelope ?? throw ThrowHelper.EnvelopeNotSet();
        var outbox = context.Features.Get<IMessageOutbox>()
            ?? context.Services.GetRequiredService<IMessageOutbox>();

        if (GetOrderingKey(context) is { } orderingKey)
        {
            envelope.Headers?.Set(MessageHeaders.OrderingKey, orderingKey);
        }

        return outbox.PersistAsync(envelope, context.CancellationToken);
    }

    private static string? GetOrderingKey(IDispatchContext context)
        => context.Message is { } message
            && context.MessageType is { } messageType
            && messageType.Features.TryGet<OutboxOrderingKeyExtractor>(out var extractor)
                ? extractor.Extract(message)
                : null;

    /// <summary>
    /// Creates the middleware configuration that wires the outbox middleware into the dispatch pipeline.
    /// </summary>
    /// <returns>A <see cref="DispatchMiddlewareConfiguration"/> named "Outbox" for pipeline registration.</returns>
    public static DispatchMiddlewareConfiguration Create()
        => new(
            static (_, next) =>
            {
                var middleware = new DispatchOutboxMiddleware();
                return ctx => middleware.InvokeAsync(ctx, next);
            },
            "Outbox");
}
