using System.Buffers;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using CookieCrumble;
using Mocha.Middlewares;
using Mocha.Transport.Kafka.Tests.Helpers;

namespace Mocha.Transport.Kafka.Tests;

public sealed class KafkaMessageEnvelopeFormatterTests
{
    [Fact]
    public void Format_Should_WriteEnvelopeAsTextHeaders_When_AllPropertiesAreSet()
    {
        // arrange
        var envelope = CreateEnvelope();

        // act
        var message = KafkaMessageEnvelopeFormatter.Format(envelope, messageType: null);

        // assert
        Describe(message).MatchInlineSnapshot(
            """
            key: order-1
            value: {"id":1}
            x-message-id: message-1
            x-correlation-id: correlation-1
            x-conversation-id: conversation-1
            x-causation-id: causation-1
            x-source-address: source:1
            x-destination-address: destination:1
            x-response-address: response:1
            x-fault-address: fault:1
            x-content-type: application/json
            x-message-type: urn:message:order
            x-enclosed-message-types: ["urn:message:order","urn:message:base"]
            x-sent-at: 1767225600000
            x-deliver-by: 1767229200000
            text: ü
            number: 42
            flag: true
            id: 6f9619ff-8b86-d011-b42d-00cf4fc964ff
            time: 2026-01-01T00:00:00+00:00
            list: ["a",1]
            nothing: null
            """);
    }

    [Fact]
    public void Format_Should_ProduceSameRecord_When_EnvelopeWasStored()
    {
        // arrange
        var envelope = CreateEnvelope();
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            new MessageEnvelopeWriter(writer).WriteMessage(envelope);
        }

        var stored = MessageEnvelopeReader.Parse(buffer.WrittenMemory);

        // act
        var message = KafkaMessageEnvelopeFormatter.Format(stored, messageType: null);

        // assert
        Assert.Equal(Describe(KafkaMessageEnvelopeFormatter.Format(envelope, messageType: null)), Describe(message));
    }

    [Fact]
    public void Format_Should_SendEveryDigit_When_DecimalHeaderIsPublishedDirectly()
    {
        // arrange
        var headers = new Headers();
        headers.Set("price", 19.90m);
        headers.Set("total", 12345678901234567890.1234567m);
        var envelope = new MessageEnvelope { Headers = headers, Body = "{}"u8.ToArray() };

        // act
        var message = KafkaMessageEnvelopeFormatter.Format(envelope, messageType: null);

        // assert
        Assert.Equal("19.90", Encoding.UTF8.GetString(message.Headers.GetLastBytes("price")));
        Assert.Equal(
            "12345678901234567890.1234567",
            Encoding.UTF8.GetString(message.Headers.GetLastBytes("total")));
    }

    [Fact]
    public async Task Format_Should_ReuseEnclosedTypeBytes_When_MessageTypeRepeats()
    {
        // arrange
        await using var bus = await StartBusAsync();
        var messageType = bus.Runtime.GetMessageType(typeof(EnclosingEvent));
        var envelope = new MessageEnvelope
        {
            EnclosedMessageTypes = messageType.EnclosedMessageIdentities,
            Body = "{}"u8.ToArray()
        };

        // act
        var first = KafkaMessageEnvelopeFormatter.Format(envelope, messageType);
        var second = KafkaMessageEnvelopeFormatter.Format(envelope, messageType);

        // assert
        Assert.Same(
            first.Headers.GetLastBytes("x-enclosed-message-types"),
            second.Headers.GetLastBytes("x-enclosed-message-types"));
    }

    [Fact]
    public async Task Format_Should_WriteTypesOfEnvelope_When_TheyDifferFromMessageType()
    {
        // arrange
        await using var bus = await StartBusAsync();
        var messageType = bus.Runtime.GetMessageType(typeof(EnclosingEvent));
        var envelope = new MessageEnvelope
        {
            EnclosedMessageTypes = ["urn:message:stored"],
            Body = "{}"u8.ToArray()
        };

        // act
        var message = KafkaMessageEnvelopeFormatter.Format(envelope, messageType);

        // assert
        Assert.Equal(
            """["urn:message:stored"]""",
            Encoding.UTF8.GetString(message.Headers.GetLastBytes("x-enclosed-message-types")));
    }

    private static Task<TestBus> StartBusAsync()
        => TestBus.StartAsync("localhost:1", transport => transport.AutoProvision(false));

    private static MessageEnvelope CreateEnvelope()
    {
        var headers = new Headers();
        headers.Set(MessageHeaders.PartitionKey.Key, "order-1");
        headers.Set("text", "ü");
        headers.Set("number", 42);
        headers.Set("flag", true);
        headers.Set("id", Guid.Parse("6f9619ff-8b86-d011-b42d-00cf4fc964ff"));
        headers.Set("time", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        headers.Set("list", new object?[] { "a", 1 });
        headers.Set("nothing", (object?)null);
        headers.Set("x-message-id", "ignored");

        return new MessageEnvelope
        {
            MessageId = "message-1",
            CorrelationId = "correlation-1",
            ConversationId = "conversation-1",
            CausationId = "causation-1",
            SourceAddress = "source:1",
            DestinationAddress = "destination:1",
            ResponseAddress = "response:1",
            FaultAddress = "fault:1",
            ContentType = "application/json",
            MessageType = "urn:message:order",
            EnclosedMessageTypes = ["urn:message:order", "urn:message:base"],
            SentAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            DeliverBy = new DateTimeOffset(2026, 1, 1, 1, 0, 0, TimeSpan.Zero),
            Headers = headers,
            Body = "{\"id\":1}"u8.ToArray()
        };
    }

    private static string Describe(Message<byte[]?, byte[]> message)
    {
        var description = new StringBuilder()
            .Append("key: ").AppendLine(Encoding.UTF8.GetString(message.Key!))
            .Append("value: ").Append(Encoding.UTF8.GetString(message.Value));

        foreach (var header in message.Headers)
        {
            var value = header.GetValueBytes();
            description
                .AppendLine()
                .Append(header.Key)
                .Append(": ")
                .Append(value is null ? "null" : Encoding.UTF8.GetString(value));
        }

        return description.ToString();
    }

    public sealed record EnclosingEvent(string Text);
}
