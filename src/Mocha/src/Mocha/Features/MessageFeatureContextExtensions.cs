using Mocha.Middlewares;

namespace Mocha;

/// <summary>
/// Provides extension methods on <see cref="IMessageContext"/> for deserializing and caching the message payload.
/// </summary>
public static class MessageFeatureContextExtensions
{
    /// <summary>
    /// Deserializes the message payload from the envelope as the specified message type, caching the result for subsequent calls.
    /// </summary>
    /// <typeparam name="TMessage">The expected message type to deserialize.</typeparam>
    /// <param name="context">The message context containing the envelope and serialization metadata.</param>
    /// <returns>The deserialized message, or <c>null</c> if the body is empty.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the envelope, message type, content type, or a matching serializer is not available.
    /// </exception>
    public static TMessage? GetMessage<TMessage>(this IMessageContext context)
    {
        var feature = context.Features.GetOrSet<MessageParsingFeature>();
        if (feature.Message is TMessage messageOfT)
        {
            return messageOfT;
        }

        if (context.Envelope is null)
        {
            throw ThrowHelper.EnvelopeRequired();
        }

        TMessage? message;

        try
        {
            message = context.GetSerializer().Deserialize<TMessage>(context.Envelope.Body);
            context.EnsureReadable(message);
        }
        catch (Exception ex) when (context.IsStreamRecord())
        {
            throw ThrowHelper.UnreadableMessage(ex);
        }

        feature.Message = message;

        return message;
    }

    /// <summary>
    /// Deserializes the message payload from the envelope as an untyped object, caching the result for subsequent calls.
    /// </summary>
    /// <param name="context">The message context containing the envelope and serialization metadata.</param>
    /// <returns>The deserialized message object, or <c>null</c> if the body is empty.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the envelope, message type, content type, or a matching serializer is not available.
    /// </exception>
    public static object? GetMessage(this IMessageContext context)
    {
        var feature = context.Features.GetOrSet<MessageParsingFeature>();
        if (feature.Message is not null)
        {
            return feature.Message;
        }

        if (context.Envelope is null)
        {
            throw ThrowHelper.EnvelopeRequired();
        }

        object? message;

        try
        {
            message = context.GetSerializer().Deserialize(context.Envelope.Body);
            context.EnsureReadable(message);
        }
        catch (Exception ex) when (context.IsStreamRecord())
        {
            throw ThrowHelper.UnreadableMessage(ex);
        }

        feature.Message = message;
        return message;
    }

    // The failures of a stream record are reported as unreadable, so that a policy can tell them apart.
    private static bool IsStreamRecord(this IMessageContext context)
        => context is IReceiveContext { Endpoint: StreamEndpoint };

    private static void EnsureReadable(this IMessageContext context, object? message)
    {
        if (message is null && context.IsStreamRecord())
        {
            throw ThrowHelper.CouldNotDeserializeMessage();
        }
    }

    private static IMessageSerializer GetSerializer(this IMessageContext context)
    {
        if (context.MessageType is null)
        {
            throw ThrowHelper.MessageTypeRequired();
        }

        if (context.ContentType is null)
        {
            throw ThrowHelper.ContentTypeRequired();
        }

        var serializer = context.MessageType.GetSerializer(context.ContentType);

        if (serializer is null)
        {
            throw ThrowHelper.SerializerNotFound(context.MessageType.Identity, context.ContentType.Value);
        }

        return serializer;
    }
}
