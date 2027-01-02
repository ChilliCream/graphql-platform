using System.Globalization;
using Mocha.Middlewares;
using RabbitMQ.Client;

namespace Mocha.Transport.RabbitMQ;

internal static class RabbitMQMessageEnvelopeFormatter
{
    public static BasicProperties Format(
        MessageEnvelope envelope,
        TimeProvider timeProvider,
        string? deliveryId = null)
    {
        var publishedAt = timeProvider.GetUtcNow();
        var headers = FormatHeaders(envelope, envelope.SentAt ?? publishedAt, deliveryId);
        var messageType = envelope.MessageType ?? headers.Get(MessageHeaders.Transport.MessageType);

        return new BasicProperties
        {
            MessageId = envelope.MessageId,
            CorrelationId = envelope.CorrelationId,
            Type = messageType,
            Timestamp = publishedAt.ToAmqpTimestamp(),
            Expiration = envelope.DeliverBy.ToExpiration(publishedAt),
            ReplyTo = envelope.ResponseAddress,
            Headers = headers,
            ContentType = envelope.ContentType,
            DeliveryMode = DeliveryModes.Persistent
        };
    }

    private static IDictionary<string, object?> FormatHeaders(
        MessageEnvelope envelope,
        DateTimeOffset sentAt,
        string? deliveryId)
    {
        // The client adds the sequence number of the publish as one more header, which must not make the
        // dictionary grow.
        var headerCount =
            1 // x-dotnet-pub-seq-no
            + 1 // x-sent-at
            + (envelope.DeliverBy is not null ? 1 : 0)
            + (deliveryId is not null ? 1 : 0)
            + (envelope.ConversationId is not null ? 1 : 0)
            + (envelope.CausationId is not null ? 1 : 0)
            + (envelope.SourceAddress is not null ? 1 : 0)
            + (envelope.DestinationAddress is not null ? 1 : 0)
            + (envelope.FaultAddress is not null ? 1 : 0)
            + (envelope.EnclosedMessageTypes is { Length: > 0 } ? 1 : 0)
            + (envelope.MessageType is not null ? 1 : 0)
            + (envelope.Headers?.Count ?? 0);

        var headers = new Dictionary<string, object?>(headerCount);

        if (envelope.Headers is not null)
        {
            foreach (var header in envelope.Headers)
            {
                if (RabbitMQMessageHeaders.IsEnvelopeProperty(header.Key))
                {
                    continue;
                }

                headers[header.Key] = header.Value.ToFieldTableValue(header.Key);
            }
        }

        if (envelope.ConversationId is not null)
        {
            headers.Set(MessageHeaders.Transport.ConversationId, envelope.ConversationId);
        }

        if (envelope.CausationId is not null)
        {
            headers.Set(MessageHeaders.Transport.CausationId, envelope.CausationId);
        }

        if (envelope.SourceAddress is not null)
        {
            headers.Set(MessageHeaders.Transport.SourceAddress, envelope.SourceAddress);
        }

        if (envelope.DestinationAddress is not null)
        {
            headers.Set(MessageHeaders.Transport.DestinationAddress, envelope.DestinationAddress);
        }

        if (envelope.FaultAddress is not null)
        {
            headers.Set(MessageHeaders.Transport.FaultAddress, envelope.FaultAddress);
        }

        if (envelope.EnclosedMessageTypes is { Length: > 0 })
        {
            headers.Set(MessageHeaders.Transport.EnclosedMessageTypes, envelope.EnclosedMessageTypes.Value);
        }

        if (envelope.MessageType is not null)
        {
            headers.Set(MessageHeaders.Transport.MessageType, envelope.MessageType);
        }

        // AMQP timestamps have whole seconds and expirations are relative to the publish,
        // so the exact times travel as headers.
        headers.Set(RabbitMQMessageHeaders.SentAt, sentAt.ToUnixTimeMilliseconds());

        if (envelope.DeliverBy is { } deliverBy)
        {
            headers.Set(RabbitMQMessageHeaders.DeliverBy, deliverBy.ToUnixTimeMilliseconds());
        }

        if (deliveryId is not null)
        {
            headers.Set(RabbitMQMessageHeaders.DeliveryId, deliveryId);
        }

        return headers;
    }
}

file static class Extensions
{
    public static string? ToExpiration(this DateTimeOffset? deliverBy, DateTimeOffset publishedAt)
    {
        if (deliverBy is null)
        {
            return null;
        }

        var timeToLive = deliverBy.Value - publishedAt;
        if (timeToLive <= TimeSpan.Zero)
        {
            return "0";
        }

        return ((long)Math.Ceiling(timeToLive.TotalMilliseconds)).ToString(CultureInfo.InvariantCulture);
    }
}
