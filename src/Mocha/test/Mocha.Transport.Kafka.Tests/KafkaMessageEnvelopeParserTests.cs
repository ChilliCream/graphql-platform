using System.Text;
using Confluent.Kafka;

namespace Mocha.Transport.Kafka.Tests;

public sealed class KafkaMessageEnvelopeParserTests
{
    [Theory]
    [InlineData("x-conversation-id")]
    [InlineData("x-causation-id")]
    [InlineData("x-source-address")]
    [InlineData("x-destination-address")]
    [InlineData("x-fault-address")]
    [InlineData("x-message-type")]
    public void Parse_Should_KeepTheHeader_When_ItIsAnEnvelopeProperty(string key)
    {
        // arrange
        var record = new ConsumeResult<byte[]?, byte[]>
        {
            Message = new Message<byte[]?, byte[]>
            {
                Value = [],
                Headers = [new Header(key, Encoding.UTF8.GetBytes("urn:value-ü"))]
            }
        };

        // act
        var envelope = KafkaMessageEnvelopeParser.Parse(record, "orders");

        // assert
        var property = key switch
        {
            "x-conversation-id" => envelope.ConversationId,
            "x-causation-id" => envelope.CausationId,
            "x-source-address" => envelope.SourceAddress,
            "x-destination-address" => envelope.DestinationAddress,
            "x-fault-address" => envelope.FaultAddress,
            _ => envelope.MessageType
        };
        Assert.Equal(("urn:value-ü", "urn:value-ü"), (property, envelope.Headers!.GetValue(key)));
    }
}
