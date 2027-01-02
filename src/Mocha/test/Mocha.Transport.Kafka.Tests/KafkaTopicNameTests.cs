using Mocha.Transport.Kafka.Tests.Helpers;

namespace Mocha.Transport.Kafka.Tests;

public sealed class KafkaTopicNameTests(KafkaFixture kafka)
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public static TheoryData<string> InvalidNames()
        =>
        [
            "",
            ".",
            "..",
            "orders#1",
            "orders?x",
            "orders/1",
            "or ders",
            "bestellung-ü",
            new string('a', 250)
        ];

    [Theory]
    [MemberData(nameof(InvalidNames))]
    public async Task StartAsync_Should_Throw_When_ToKafkaTopicNamesInvalidTopic(string name)
    {
        await AssertInvalidAtStartupAsync(
            name,
            configureBus: builder => builder.AddMessage<NamedEvent>(
                m => m.Publish(route => route.ToKafkaTopic(name))));
    }

    [Theory]
    [MemberData(nameof(InvalidNames))]
    public async Task StartAsync_Should_Throw_When_ToTopicNamesInvalidTopic(string name)
    {
        await AssertInvalidAtStartupAsync(
            name,
            configureBus: builder => builder.AddMessage<NamedEvent>(
                m => m.Publish(route => route.ToTopic(name))));
    }

    [Theory]
    [MemberData(nameof(InvalidNames))]
    public async Task StartAsync_Should_Throw_When_DeclaredTopicHasInvalidName(string name)
    {
        await AssertInvalidAtStartupAsync(name, transport => transport.DeclareTopic(name));
    }

    [Fact]
    public async Task StartAsync_Should_Throw_When_ConventionNameIsInvalid()
    {
        await AssertInvalidAtStartupAsync(
            "mocha.transport.kafka.tests.kafka-topic-name-tests.änderung",
            configureBus: builder => builder.AddMessage<Änderung>(m => m.Publish(_ => { })));
    }

    [Theory]
    [InlineData("kafka:t/{1}#1", "{1}#1")]
    [InlineData("kafka:t/{1}?x", "{1}?x")]
    [InlineData("topic:{1}#1", "{1}#1")]
    [InlineData("topic://{1}", "//{1}")]
    [InlineData("kafka://{0}/t/{1}#1", "{1}#1")]
    [InlineData("kafka:t/other/../{1}", "other/../{1}")]
    public async Task SendAsync_Should_Throw_When_EndpointAddressNamesInvalidTopic(
        string addressFormat,
        string nameFormat)
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName().ToLowerInvariant();
        await using var bus = await TestBus.StartAsync(kafka.BootstrapServers);
        var broker = bus.Transport.Topology.Address.Authority;
        // The valid address is resolved first, so that its endpoint is known to the bus.
        await bus.Bus.SendAsync(new NamedEvent("valid"), To("kafka:t/" + topic), TestToken);
        var address = string.Format(addressFormat, broker, topic);

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await bus.Bus.SendAsync(new NamedEvent("invalid"), To(address), TestToken));

        // assert
        Assert.Equal(InvalidName(string.Format(nameFormat, broker, topic)), exception.Message);
    }

    private static async Task AssertInvalidAtStartupAsync(
        string name,
        Action<IKafkaMessagingTransportDescriptor>? configureTransport = null,
        Action<IMessageBusHostBuilder>? configureBus = null)
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => TestBus.StartAsync(
                "localhost:1",
                transport =>
                {
                    transport.AutoProvision(false);
                    configureTransport?.Invoke(transport);
                },
                configureBus));

        Assert.Equal(InvalidName(name), exception.Message);
    }

    private static string InvalidName(string name)
        => $"'{name}' is not a valid Kafka topic name. A name has 1 to 249 letters, digits, '.', '_' or '-', "
            + "and is not '.' or '..'.";

    private static SendOptions To(string address) => new() { Endpoint = new Uri(address) };

    public sealed record NamedEvent(string Text);

    public sealed record Änderung(string Text);
}
