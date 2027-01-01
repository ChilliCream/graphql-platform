using Mocha.Middlewares;

namespace Mocha.Testing;

internal static class EnvelopeReader
{
    /// <summary>
    /// Reads a captured envelope using the message type and serializer registered on the runtime,
    /// or returns <c>null</c> when the type is unknown or the body cannot be read.
    /// </summary>
    public static object? Read(IMessagingRuntime runtime, MessageEnvelope envelope)
    {
        var messageType = TypeOf(runtime, envelope);
        var contentType = MessageContentType.Parse(envelope.ContentType);
        if (messageType is null || contentType is null)
        {
            return null;
        }

        try
        {
            return messageType.GetSerializer(contentType)?.Deserialize(envelope.Body);
        }
        catch (Exception)
        {
            // The body is whatever the sender wrote, and a serializer can fail on it in many ways.
            return null;
        }
    }

    /// <summary>
    /// The registered type of the message in the envelope, or of the first enclosed type that is
    /// registered, or <c>null</c> when there is none.
    /// </summary>
    public static MessageType? TypeOf(IMessagingRuntime runtime, MessageEnvelope envelope)
    {
        var messageType = runtime.GetMessageType(envelope.MessageType);
        if (messageType is null && envelope.EnclosedMessageTypes is { } identities)
        {
            foreach (var identity in identities)
            {
                if (runtime.GetMessageType(identity) is { } enclosed)
                {
                    return enclosed;
                }
            }
        }

        return messageType;
    }
}
