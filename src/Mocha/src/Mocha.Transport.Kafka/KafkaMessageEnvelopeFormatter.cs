using System.Buffers;
using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Mocha.Middlewares;
using KafkaHeaders = Confluent.Kafka.Headers;

namespace Mocha.Transport.Kafka;

/// <summary>
/// Maps a <see cref="MessageEnvelope"/> to a record: the partition key becomes the record key, the body
/// the record value, and everything else record headers. A tombstone has no value.
/// </summary>
internal static class KafkaMessageEnvelopeFormatter
{
    // The header value of the enclosed types of a message type, which is the same for every message.
    private static readonly ConditionalWeakTable<MessageType, byte[]?> s_enclosedMessageTypes = [];

    public static Message<byte[]?, byte[]> Format(MessageEnvelope envelope, MessageType? messageType)
        => new()
        {
            Key = FormatKey(envelope),
            Value = IsTombstone(envelope) ? null! : envelope.Body.ToArray(),
            Headers = FormatHeaders(envelope, messageType)
        };

    private static bool IsTombstone(MessageEnvelope envelope)
        => envelope.ContentType == MessageContentType.Tombstone.Value;

    private static byte[]? FormatKey(MessageEnvelope envelope)
        => envelope.Headers is { } headers
            && headers.TryGetValue(MessageHeaders.PartitionKey.Key, out var key)
                ? FormatValue(MessageHeaders.PartitionKey.Key, key)
                : null;

    private static KafkaHeaders FormatHeaders(MessageEnvelope envelope, MessageType? messageType)
    {
        var headers = new KafkaHeaders();

        headers.AddText(KafkaMessageHeaders.MessageId.Key, envelope.MessageId);
        headers.AddText(KafkaMessageHeaders.CorrelationId.Key, envelope.CorrelationId);
        headers.AddText(MessageHeaders.Transport.ConversationId.Key, envelope.ConversationId);
        headers.AddText(MessageHeaders.Transport.CausationId.Key, envelope.CausationId);
        headers.AddText(MessageHeaders.Transport.SourceAddress.Key, envelope.SourceAddress);
        headers.AddText(MessageHeaders.Transport.DestinationAddress.Key, envelope.DestinationAddress);
        headers.AddText(KafkaMessageHeaders.ResponseAddress.Key, envelope.ResponseAddress);
        headers.AddText(MessageHeaders.Transport.FaultAddress.Key, envelope.FaultAddress);
        headers.AddText(
            KafkaMessageHeaders.ContentType.Key,
            IsTombstone(envelope) ? null : envelope.ContentType);
        headers.AddText(MessageHeaders.Transport.MessageType.Key, envelope.MessageType);

        if (envelope.EnclosedMessageTypes is { Length: > 0 } enclosedMessageTypes)
        {
            headers.Add(
                MessageHeaders.Transport.EnclosedMessageTypes.Key,
                FormatEnclosedMessageTypes(enclosedMessageTypes, messageType));
        }

        headers.AddTime(KafkaMessageHeaders.SentAt.Key, envelope.SentAt);
        headers.AddTime(KafkaMessageHeaders.DeliverBy.Key, envelope.DeliverBy);

        if (envelope.Headers is null)
        {
            return headers;
        }

        foreach (var header in envelope.Headers)
        {
            // The partition key is the record key. The times are envelope properties, and a header that
            // the envelope already wrote keeps the value of the envelope.
            if (header.Key == MessageHeaders.PartitionKey.Key
                || header.Key == KafkaMessageHeaders.SentAt.Key
                || header.Key == KafkaMessageHeaders.DeliverBy.Key
                || headers.TryGetLastBytes(header.Key, out _))
            {
                continue;
            }

            headers.Add(header.Key, FormatValue(header.Key, header.Value));
        }

        return headers;
    }

    private static byte[]? FormatEnclosedMessageTypes(
        ImmutableArray<string> enclosedMessageTypes,
        MessageType? messageType)
    {
        // A stored envelope has its own types, which can differ from those of the message type.
        if (messageType is null || enclosedMessageTypes != messageType.EnclosedMessageIdentities)
        {
            return Format(enclosedMessageTypes);
        }

        return s_enclosedMessageTypes.GetValue(
            messageType,
            static type => Format(type.EnclosedMessageIdentities));

        static byte[]? Format(ImmutableArray<string> types)
            => FormatValue(MessageHeaders.Transport.EnclosedMessageTypes.Key, types);
    }

    internal static void AddText(this KafkaHeaders headers, string key, string? value)
    {
        if (value is not null)
        {
            headers.Add(key, Encoding.UTF8.GetBytes(value));
        }
    }

    private static void AddTime(this KafkaHeaders headers, string key, DateTimeOffset? value)
    {
        if (value is { } time)
        {
            headers.AddText(key, time.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
        }
    }

    /// <summary>
    /// Strings are sent as they are, other values as the JSON that the outbox stores for them, without
    /// quotes when that JSON is a string. A stored message produces the same bytes, except for a decimal,
    /// whose stored number is read back as <c>double</c> and can lose digits.
    /// </summary>
    private static byte[]? FormatValue(string key, object? value)
    {
        switch (value)
        {
            case null:
                return null;

            case string text:
                return Encoding.UTF8.GetBytes(text);
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            HeadersJsonConverter.WriteValue(writer, value, HeadersJsonConverter.Options, key);
        }

        var reader = new Utf8JsonReader(buffer.WrittenSpan);
        reader.Read();

        return reader.TokenType == JsonTokenType.String
            ? Encoding.UTF8.GetBytes(reader.GetString()!)
            : buffer.WrittenSpan.ToArray();
    }
}
