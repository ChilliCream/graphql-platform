using Microsoft.Extensions.DependencyInjection;
using Mocha.Features;
using Mocha.Middlewares;
using Mocha.Outbox;

namespace Mocha.Scheduling;

/// <summary>
/// Dispatch middleware that redirects outgoing messages with a scheduled time to the scheduled
/// message store instead of sending them to the transport.
/// </summary>
/// <remarks>
/// Messages with a <see cref="IDispatchContext.ScheduledTime"/> replace the pipeline terminal with a
/// persist step of the store registered for the current transport. The remaining middleware still runs.
/// Messages without a scheduled time pass through unchanged. A scheduled message of a dispatch that carries
/// an <see cref="IMessageOutbox"/> feature is persisted in that outbox instead.
/// </remarks>
public sealed class DispatchSchedulingMiddleware
{
    private static readonly DispatchDelegate s_persistTarget = PersistAsync;

    /// <summary>
    /// Sets the scheduled message store as the pipeline terminal when the message has a scheduled time
    /// and forwards the dispatch to the next middleware.
    /// </summary>
    /// <param name="context">The current dispatch context containing the message envelope and metadata.</param>
    /// <param name="next">The next middleware delegate in the dispatch pipeline.</param>
    /// <returns>A value task that completes when the remaining pipeline has completed.</returns>
    public ValueTask InvokeAsync(IDispatchContext context, DispatchDelegate next)
    {
        if (context.ScheduledTime is not null)
        {
            context.Features.GetOrSet<DispatchTargetFeature>().Target = s_persistTarget;
        }

        return next(context);
    }

    private static async ValueTask PersistAsync(IDispatchContext context)
    {
        var envelope = context.Envelope ?? throw ThrowHelper.EnvelopeNotSet();

        if (context.ScheduledTime is { } scheduledTime && envelope.ScheduledTime != scheduledTime)
        {
            envelope = envelope.WithScheduledTime(scheduledTime);
            context.Envelope = envelope;
        }

        // Resolved first, so that a transport without scheduling support throws before the outbox stores anything.
        var store = context.GetScheduledMessageStore();

        if (context.Features.Get<IMessageOutbox>() is { } outbox)
        {
            await outbox.PersistAsync(envelope, context).ConfigureAwait(false);
            return;
        }

        var token = await store
            .PersistAsync(context, context.CancellationToken)
            .ConfigureAwait(false);

        context.Features.Configure<ScheduledMessageFeature>(f => f.Token = token);
        // The store is asked only when somebody observes, because the id is made on demand.
        var transactionId = context.Runtime.GetDeliveryObservers() is null ? null : store.TransactionId;
        context.ReportDelivery(
            MessageDeliveryKind.Scheduled,
            token: token,
            transactionId: transactionId);
    }

    /// <summary>
    /// Creates the middleware configuration that wires the scheduling middleware into the dispatch
    /// pipeline.
    /// </summary>
    /// <returns>
    /// A <see cref="DispatchMiddlewareConfiguration"/> named "Scheduling" for pipeline registration.
    /// </returns>
    public static DispatchMiddlewareConfiguration Create()
        => new(
            static (_, next) =>
            {
                var middleware = new DispatchSchedulingMiddleware();
                return ctx => middleware.InvokeAsync(ctx, next);
            },
            "Scheduling");
}

file static class Extensions
{
    public static MessageEnvelope WithScheduledTime(this MessageEnvelope envelope, DateTimeOffset scheduledTime)
    {
        return new MessageEnvelope(envelope) { ScheduledTime = scheduledTime };
    }
}
