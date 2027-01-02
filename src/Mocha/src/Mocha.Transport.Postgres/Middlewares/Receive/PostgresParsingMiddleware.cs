using Mocha.Middlewares;
using Mocha.Transport.Postgres.Features;

namespace Mocha.Transport.Postgres.Middlewares;

/// <summary>
/// Receive middleware that parses the raw PostgreSQL message item into a <see cref="MessageEnvelope"/>
/// and sets it on the receive context for downstream processing.
/// </summary>
internal sealed class PostgresParsingMiddleware
{
    /// <summary>
    /// Parses the PostgreSQL message item into a message envelope, unless the context already has
    /// one, and invokes the next middleware. When that pipeline throws, the failed consumer and its
    /// attempt are kept for the reports of the settlement.
    /// </summary>
    /// <param name="context">The receive context containing the current message features.</param>
    /// <param name="next">The next middleware delegate in the pipeline.</param>
    public async ValueTask InvokeAsync(IReceiveContext context, ReceiveDelegate next)
    {
        var feature = context.Features.GetOrSet<PostgresReceiveFeature>();
        var settlement = feature.Settlement;

        // A redelivery brings its envelope and has no message item.
        if (context.Envelope is null)
        {
            var envelope = PostgresMessageEnvelopeParser.Instance.Parse(feature.MessageItem);

            settlement?.Envelope = envelope;

            context.SetEnvelope(envelope);
        }

        try
        {
            await next(context).ConfigureAwait(false);
        }
        catch when (settlement is not null)
        {
            // The context goes back to its pool before the transport settles the message.
            settlement.Consumer = context.Features.Get<ReceiveConsumerFeature>()?.FailedConsumer;
            settlement.Attempt =
                context.Features.Get<RetryFeature>() is { CurrentAttempt: > 0 } retry
                    ? retry.CurrentAttempt
                    : null;
            throw;
        }
    }

    private static readonly PostgresParsingMiddleware s_instance = new();

    /// <summary>
    /// Creates a <see cref="ReceiveMiddlewareConfiguration"/> that wraps the parsing middleware singleton.
    /// </summary>
    /// <returns>A middleware configuration keyed as "PostgresParsing".</returns>
    public static ReceiveMiddlewareConfiguration Create()
        => new(static (_, next) => ctx => s_instance.InvokeAsync(ctx, next), "PostgresParsing");
}
