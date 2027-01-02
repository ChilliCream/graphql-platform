using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Middlewares;

/// <summary>
/// Resolves the runtime message type used for deserialization and routing.
/// </summary>
/// <remarks>
/// Selection first uses the envelope message identity, then falls back to enclosed types to support
/// polymorphic contracts when the declared identity is unknown.
/// Without this step, routing may see an unresolved message type and valid consumers will never be
/// selected for otherwise deserializable payloads.
/// </remarks>
internal sealed class MessageTypeSelectionMiddleware(IMessageTypeRegistry registry)
{
    public async ValueTask InvokeAsync(IReceiveContext context, ReceiveDelegate next)
    {
        if (context.Endpoint is StreamEndpoint stream)
        {
            SelectFromStream(stream, context);
        }
        else
        {
            SelectFromQueue(context);
        }

        await next(context).ConfigureAwait(false);
    }

    // A record of a stream can name no type and have no content type.
    private static void SelectFromStream(StreamEndpoint stream, IReceiveContext context)
    {
        // A middleware that replaced a tombstone with an ordinary message made it an ordinary one,
        // also when it set only the envelope. The body of that envelope is not a key.
        var record = context.Features.GetOrSet<StreamRecordFeature>().Run;
        var isTombstone = record is { IsTombstone: true }
            && context.ContentType == MessageContentType.Tombstone
            && context.Envelope?.ContentType == MessageContentType.Tombstone.Value;

        context.MessageType ??= stream.ResolveMessageType(
            context.Envelope?.MessageType,
            context.Envelope?.EnclosedMessageTypes,
            isTombstone);

        if (context.MessageType is { } messageType)
        {
            context.ContentType ??= messageType.DefaultContentType
                ?? context.Transport.Options.DefaultContentType
                ?? context.Runtime.Options.DefaultContentType;
        }
    }

    private void SelectFromQueue(IReceiveContext context)
    {
        if (context.MessageType is null)
        {
            if (context.Envelope?.MessageType is { } messageIdentity)
            {
                var messageType = registry.GetMessageType(messageIdentity);

                context.MessageType = messageType;
            }
        }

        // Fallback supports compatible subtypes without requiring exact identity matches.
        //
        // TODO I don't really know how this will work with interfaces - specifically with
        // deserialization
        if (context.MessageType is null
            && context.Envelope?.EnclosedMessageTypes is { } enclosedMessageTypes)
        {
            foreach (var type in enclosedMessageTypes)
            {
                var enclosedMessageType = registry.GetMessageType(type);

                if (enclosedMessageType is not null)
                {
                    context.MessageType = enclosedMessageType;
                    break;
                }
            }
        }
    }

    public static ReceiveMiddlewareConfiguration Create()
        => new(
            static (context, next) =>
            {
                var registry = context.Services.GetRequiredService<IMessageTypeRegistry>();
                var middleware = new MessageTypeSelectionMiddleware(registry);

                return ctx => middleware.InvokeAsync(ctx, next);
            },
            "MessageTypeSelection");
}
