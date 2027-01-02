using System.Text;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Mocha.Transport.Kafka.Tests.Helpers;

namespace Mocha.Transport.Kafka.Tests;

public sealed class KafkaPublishTests(KafkaFixture kafka)
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PublishAsync_Should_PublishToConventionTopic_When_MessageTypeHasNoRoute()
    {
        // arrange
        await using var bus = await TestBus.StartAsync(kafka.BootstrapServers);
        var topic = bus.Runtime.Naming.GetPublishEndpointName(typeof(UnroutedEvent));

        // act
        await bus.Bus.PublishAsync(new UnroutedEvent("published"), TestToken);

        // assert
        var record = Assert.Single(kafka.Consume(topic, 1));
        Assert.Equal("""{"Text":"published"}""", Encoding.UTF8.GetString(record.Message.Value));
    }

    [Fact]
    public async Task SendAsync_Should_PublishToConventionTopic_When_MessageTypeHasNoRoute()
    {
        // arrange
        await using var bus = await TestBus.StartAsync(kafka.BootstrapServers);
        var topic = bus.Runtime.Naming.GetSendEndpointName(typeof(UnroutedCommand));

        // act
        await bus.Bus.SendAsync(new UnroutedCommand("sent"), TestToken);

        // assert
        var record = Assert.Single(kafka.Consume(topic, 1));
        Assert.Equal("""{"Text":"sent"}""", Encoding.UTF8.GetString(record.Message.Value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_PublishToTopic_When_RouteNamesTopic(bool useToTopic)
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await using var bus = await TestBus.StartAsync(
            kafka.BootstrapServers,
            configureBus: builder => builder.AddMessage<RoutedEvent>(m => m.Publish(route =>
            {
                if (useToTopic)
                {
                    route.ToTopic(topic);
                }
                else
                {
                    route.ToKafkaTopic(topic);
                }
            })));

        // act
        await bus.Bus.PublishAsync(new RoutedEvent("routed"), TestToken);

        // assert
        var record = Assert.Single(kafka.Consume(topic, 1));
        Assert.Equal("""{"Text":"routed"}""", Encoding.UTF8.GetString(record.Message.Value));
    }

    [Theory]
    [InlineData("kafka:t/{1}")]
    [InlineData("topic:{1}")]
    [InlineData("kafka://{0}/t/{1}")]
    public async Task SendAsync_Should_PublishToTopic_When_EndpointAddressNamesTopic(string addressFormat)
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await using var bus = await TestBus.StartAsync(kafka.BootstrapServers);
        var broker = bus.Transport.Topology.Address.Authority;
        var address = new Uri(string.Format(addressFormat, broker, topic));

        // act
        await bus.Bus.SendAsync(
            new UnroutedCommand("addressed"),
            new SendOptions { Endpoint = address },
            TestToken);

        // assert
        var record = Assert.Single(kafka.Consume(topic, 1));
        Assert.Equal("""{"Text":"addressed"}""", Encoding.UTF8.GetString(record.Message.Value));
    }

    [Fact]
    public async Task PublishAsync_Should_Throw_When_BrokerRejectsRecord()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await kafka.Admin.CreateTopicsAsync(
        [
            new TopicSpecification { Name = topic, Configs = new() { ["max.message.bytes"] = "128" } }
        ]);
        await using var bus = await TestBus.StartAsync(
            kafka.BootstrapServers,
            configureBus: builder => builder.AddMessage<RoutedEvent>(
                m => m.Publish(route => route.ToKafkaTopic(topic))));

        // act
        var exception = await Assert.ThrowsAsync<ProduceException<byte[]?, byte[]>>(
            async () => await bus.Bus.PublishAsync(new RoutedEvent(new string('x', 1024)), TestToken));

        // assert
        Assert.Equal(ErrorCode.MsgSizeTooLarge, exception.Error.Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposeAsync_Should_FailPendingPublish_When_BrokerIsUnreachable(bool autoProvision)
    {
        // arrange
        // With auto provisioning the publish is still creating its topic.
        var bus = await TestBus.StartAsync(
            "localhost:1",
            transport => transport.AutoProvision(autoProvision));
        var publish = bus.Bus.PublishAsync(new UnroutedEvent("pending"), TestToken).AsTask();

        // act
        await bus.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), TestToken);

        // assert
        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => publish.WaitAsync(TimeSpan.FromSeconds(10), TestToken));
    }

    [Fact]
    public async Task RequestAsync_Should_ThrowAtOnce_When_DestinationIsKafka()
    {
        // arrange
        await using var bus = await TestBus.StartAsync(kafka.BootstrapServers);

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => bus.Bus
                .RequestAsync(new PingRequest("ping"), TestToken)
                .AsTask()
                .WaitAsync(TimeSpan.FromSeconds(10), TestToken));

        // assert
        Assert.Equal(
            "The transport 'kafka' does not support request and reply. Use 'PublishAsync' or 'SendAsync' for a "
            + "message that this transport delivers.",
            exception.Message);
    }

    [Fact]
    public async Task StartAsync_Should_CreateNoReplyEndpoint_When_TransportIsKafka()
    {
        // arrange & act
        await using var bus = await TestBus.StartAsync(kafka.BootstrapServers);

        // assert
        Assert.Null(bus.Transport.ReplyReceiveEndpoint);
        Assert.Null(bus.Transport.ReplyDispatchEndpoint);
        Assert.Empty(bus.Transport.ReceiveEndpoints);
        Assert.Empty(bus.Transport.Topology.Topics);
    }

    public sealed record UnroutedEvent(string Text);

    public sealed record UnroutedCommand(string Text);

    public sealed record RoutedEvent(string Text);

    public sealed record PingRequest(string Text) : IEventRequest<PingResponse>;

    public sealed record PingResponse(string Text);
}
