using Mocha.Middlewares;

namespace Mocha;

/// <summary>
/// Ensures outgoing messages are serialized into an envelope before transport dispatch.
/// </summary>
/// <remarks>
/// Serialization only runs when the envelope is not already pre-built, which allows advanced
/// callers to provide a custom envelope/body path.
/// Without this middleware, transports can receive incomplete dispatch contexts and fail at runtime
/// with missing body, content-type, or envelope metadata.
/// </remarks>
internal sealed class DispatchSerializerMiddleware()
{
    public async ValueTask InvokeAsync(IDispatchContext context, DispatchDelegate next)
    {
        // If the body is empty, we need to serialize the message
        if (context.Envelope is null)
        {
            if (context.Message is null)
            {
                throw ThrowHelper.DispatchMessageRequired();
            }

            if (context.MessageType is null)
            {
                throw ThrowHelper.DispatchMessageTypeRequired();
            }

            if (context.MessageType.TombstoneOf is { } deletedType)
            {
                // Refused here, before an outbox or a scheduler stores the message.
                if (!context.Transport.SupportsTombstones)
                {
                    throw ThrowHelper.TombstonesNotSupported(
                        context.Transport.Name,
                        deletedType.RuntimeType);
                }

                // There is no content. The content type says so, also in a stored envelope.
                context.ContentType = MessageContentType.Tombstone;
            }
            else
            {
                Serialize(context, context.Message, context.MessageType);
            }

            // Envelope is materialized after serialization so body metadata reflects final bytes.
            context.Envelope = context.CreateEnvelope();
        }

        await next(context).ConfigureAwait(false);
    }

    private static void Serialize(IDispatchContext context, object message, MessageType messageType)
    {
        if (context.ContentType is null)
        {
            throw ThrowHelper.DispatchContentTypeRequired();
        }

        var serializer = messageType.GetSerializer(context.ContentType);

        if (serializer is null)
        {
            throw ThrowHelper.DispatchSerializerNotFound(
                context.ContentType.Value,
                messageType.Identity);
        }

        serializer.Serialize(message, context.Body);
    }

    public static DispatchMiddlewareConfiguration Create()
        => new(
            static (_, next) =>
            {
                var middleware = new DispatchSerializerMiddleware();
                return ctx => middleware.InvokeAsync(ctx, next);
            },
            "Serialization");
}

/// <summary>
/// Extension methods for <see cref="IDispatchContext"/> used during dispatch serialization.
/// </summary>
public static class DispatchContextExtensions
{
    /// <summary>
    /// Creates a <see cref="MessageEnvelope"/> from the dispatch context, copying message metadata and headers.
    /// </summary>
    /// <param name="context">The dispatch context to create the envelope from.</param>
    /// <returns>A new message envelope populated from the context.</returns>
    public static MessageEnvelope CreateEnvelope(this IDispatchContext context)
    {
        // A tombstone names the type it deletes.
        var messageType = context.MessageType?.TombstoneOf ?? context.MessageType;

        return new MessageEnvelope
        {
            MessageId = context.MessageId,
            CorrelationId = context.CorrelationId,
            ConversationId = context.ConversationId,
            CausationId = context.CausationId,
            SourceAddress = context.SourceAddress?.ToString(),
            DestinationAddress = context.DestinationAddress?.ToString(),
            ResponseAddress = context.ResponseAddress?.ToString(),
            FaultAddress = context.FaultAddress?.ToString(),
            ContentType = context.ContentType?.Value,
            MessageType = messageType?.Identity,
            EnclosedMessageTypes = messageType?.EnclosedMessageIdentities,
            Host = context.Host,
            SentAt = context.SentAt,
            DeliverBy = context.DeliverBy,
            ScheduledTime = context.ScheduledTime,
            DeliveryCount = 0,
            Headers = context.Headers,
            Body = context.Body.WrittenMemory
        };
    }
}
