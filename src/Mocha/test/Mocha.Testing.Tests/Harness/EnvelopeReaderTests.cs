using Mocha.Middlewares;

namespace Mocha.Testing.Tests.Harness;

public sealed class EnvelopeReaderTests
{
    private static CancellationToken CT => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Read_Should_ReturnTheMessage_When_TypeIsRegistered()
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(CT);
        var envelope = Envelope(host);

        // act
        var message = EnvelopeReader.Read(host.Runtime, envelope);

        // assert
        Assert.Equal(new OrderPlaced("o1"), message);
    }

    [Fact]
    public async Task Read_Should_ReturnTheMessage_When_OnlyAnEnclosedTypeIsRegistered()
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(CT);
        var envelope = Envelope(host);
        var derived = new MessageEnvelope(envelope)
        {
            MessageType = "urn:message:unknown",
            EnclosedMessageTypes = ["urn:message:unknown", envelope.MessageType!]
        };

        // act
        var message = EnvelopeReader.Read(host.Runtime, derived);

        // assert
        Assert.Equal(new OrderPlaced("o1"), message);
    }

    [Theory]
    [InlineData("urn:message:unknown", "application/json", """{"Id":"o1"}""")]
    [InlineData(null, "application/json", "not json")]
    [InlineData(null, "application/unknown", """{"Id":"o1"}""")]
    [InlineData(null, null, """{"Id":"o1"}""")]
    public async Task Read_Should_ReturnNull_When_TheEnvelopeCannotBeRead(
        string? messageType,
        string? contentType,
        string body)
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(CT);
        var envelope = Envelope(host);
        var unreadable = new MessageEnvelope(envelope)
        {
            MessageType = messageType ?? envelope.MessageType,
            EnclosedMessageTypes = null,
            ContentType = contentType,
            Body = System.Text.Encoding.UTF8.GetBytes(body)
        };

        // act
        var message = EnvelopeReader.Read(host.Runtime, unreadable);

        // assert
        Assert.Null(message);
    }

    private static MessageEnvelope Envelope(HarnessTestHost host)
        => new()
        {
            MessageType = host.Runtime.GetMessageType(typeof(OrderPlaced)).Identity,
            ContentType = "application/json",
            Body = """{"Id":"o1"}"""u8.ToArray()
        };
}
