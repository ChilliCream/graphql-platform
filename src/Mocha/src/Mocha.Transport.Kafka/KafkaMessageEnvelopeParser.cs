using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Mocha.Middlewares;
using KafkaHeaders = Confluent.Kafka.Headers;

namespace Mocha.Transport.Kafka;

/// <summary>
/// Maps a record to a <see cref="MessageEnvelope"/>. The record is not changed. The record key is not
/// restored as a header.
/// </summary>
internal static class KafkaMessageEnvelopeParser
{
    // Reading a property of the envelope must not silently replace characters.
    private static readonly UTF8Encoding s_strictUtf8 = new(false, throwOnInvalidBytes: true);

    private static readonly long s_maxUnixTimeMilliseconds = DateTimeOffset.MaxValue.ToUnixTimeMilliseconds();

    /// <summary>
    /// Reads the message type that a record names, without the rest of its envelope.
    /// </summary>
    public static string? ParseMessageType(ConsumeResult<byte[]?, byte[]> record)
        => record.Message.Headers?.GetText(MessageHeaders.Transport.MessageType.Key);

    /// <summary>
    /// Reads the enclosed message types that a record names, without the rest of its envelope.
    /// </summary>
    public static ImmutableArray<string> ParseEnclosedMessageTypes(
        ConsumeResult<byte[]?, byte[]> record)
        => record.Message.Headers?.GetStringArray(MessageHeaders.Transport.EnclosedMessageTypes.Key)
            ?? [];

    /// <summary>
    /// Maps a record to an envelope. The body of a record without a value is its key, which its tombstone
    /// is read from.
    /// </summary>
    /// <param name="record">The record.</param>
    /// <param name="stream">The topic of the record, which names a record without a message ID.</param>
    /// <exception cref="Exception">A header of an envelope property cannot be read.</exception>
    public static MessageEnvelope Parse(ConsumeResult<byte[]?, byte[]> record, string stream)
    {
        var message = record.Message;
        var headers = message.Headers ?? [];
        var timestamp = message.Timestamp.Type == TimestampType.NotAvailable
            ? (DateTimeOffset?)null
            : DateTimeOffset.FromUnixTimeMilliseconds(message.Timestamp.UnixTimestampMs);
        var parsed = ParseHeaders(headers);

        return new MessageEnvelope
        {
            MessageId = headers.GetText(KafkaMessageHeaders.MessageId.Key)
                ?? string.Create(
                    CultureInfo.InvariantCulture,
                    $"{stream}/{record.Partition.Value}/{record.Offset.Value}"),
            CorrelationId = headers.GetText(KafkaMessageHeaders.CorrelationId.Key),
            ConversationId = parsed.GetValue(MessageHeaders.Transport.ConversationId.Key) as string,
            CausationId = parsed.GetValue(MessageHeaders.Transport.CausationId.Key) as string,
            SourceAddress = parsed.GetValue(MessageHeaders.Transport.SourceAddress.Key) as string,
            DestinationAddress = parsed.GetValue(MessageHeaders.Transport.DestinationAddress.Key) as string,
            ResponseAddress = headers.GetText(KafkaMessageHeaders.ResponseAddress.Key),
            FaultAddress = parsed.GetValue(MessageHeaders.Transport.FaultAddress.Key) as string,
            ContentType = message.Value is null
                ? MessageContentType.Tombstone.Value
                : headers.GetText(KafkaMessageHeaders.ContentType.Key),
            MessageType = parsed.GetValue(MessageHeaders.Transport.MessageType.Key) as string,
            EnclosedMessageTypes = headers.GetStringArray(MessageHeaders.Transport.EnclosedMessageTypes.Key),
            SentAt = headers.GetTime(KafkaMessageHeaders.SentAt.Key) ?? timestamp,
            DeliverBy = headers.GetTime(KafkaMessageHeaders.DeliverBy.Key),
            Headers = parsed,
            Body = message.Value ?? message.Key
        };
    }

    private static Headers ParseHeaders(KafkaHeaders headers)
    {
        var parsed = new Headers(headers.Count);

        foreach (var header in headers)
        {
            if (IsEnvelopeProperty(header.Key))
            {
                continue;
            }

            // The other headers of the transport are envelope properties as well, and are read from here.
            var encoding = MessageHeaders.Transport.IsDefined(header.Key) ? s_strictUtf8 : Encoding.UTF8;
            var value = header.GetValueBytes() is { } bytes ? encoding.GetString(bytes) : null;

            // The one header that core reads as a number.
            if (header.Key == MessageHeaders.Retry.DelayedRetryCount.Key
                && int.TryParse(value, CultureInfo.InvariantCulture, out var count))
            {
                parsed.Set(header.Key, count);
                continue;
            }

            parsed.Set(header.Key, value);
        }

        return parsed;
    }

    private static bool IsEnvelopeProperty(string key)
        => key == KafkaMessageHeaders.MessageId.Key
            || key == KafkaMessageHeaders.CorrelationId.Key
            || key == KafkaMessageHeaders.ResponseAddress.Key
            || key == KafkaMessageHeaders.ContentType.Key
            || key == KafkaMessageHeaders.SentAt.Key
            || key == KafkaMessageHeaders.DeliverBy.Key
            || key == MessageHeaders.Transport.EnclosedMessageTypes.Key;

    private static string? GetText(this KafkaHeaders headers, string key)
        => headers.TryGetLastBytes(key, out var bytes) && bytes is not null
            ? s_strictUtf8.GetString(bytes)
            : null;

    private static DateTimeOffset? GetTime(this KafkaHeaders headers, string key)
    {
        if (headers.GetText(key) is not { } text)
        {
            return null;
        }

        var milliseconds = long.Parse(text, CultureInfo.InvariantCulture);

        return milliseconds <= s_maxUnixTimeMilliseconds
            ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds)
            : DateTimeOffset.MaxValue;
    }

    private static ImmutableArray<string> GetStringArray(this KafkaHeaders headers, string key)
        => headers.TryGetLastBytes(key, out var bytes)
            && bytes is { Length: > 0 }
            && JsonSerializer.Deserialize(bytes, KafkaJsonContext.Default.StringArray) is { } values
                ? ImmutableCollectionsMarshal.AsImmutableArray(values)
                : [];
}
