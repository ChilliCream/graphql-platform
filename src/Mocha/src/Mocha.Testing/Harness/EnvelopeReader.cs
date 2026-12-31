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
        var messageType = runtime.GetMessageType(envelope.MessageType);
        if (messageType is null && envelope.EnclosedMessageTypes is { } identities)
        {
            foreach (var identity in identities)
            {
                if (runtime.GetMessageType(identity) is { } enclosed)
                {
                    messageType = enclosed;
                    break;
                }
            }
        }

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
}
