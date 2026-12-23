using System.Diagnostics;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using CookieCrumble;
using Mocha.Transport.Kafka.Tests.Helpers;

namespace Mocha.Transport.Kafka.Tests;

public sealed class KafkaProvisioningTests(KafkaFixture kafka)
{
    [Fact]
    public async Task StartAsync_Should_CreateTopicWithDeclaredPartitions_When_TopicIsDeclared()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();

        // act
        await using var bus = await TestBus.StartAsync(
            kafka.BootstrapServers,
            transport => transport.DeclareTopic(topic).Partitions(3).ReplicationFactor(1));

        // assert
        Assert.Equal(3, kafka.GetPartitionCount(topic));
    }

    [Fact]
    public async Task StartAsync_Should_CreateTopicWithBrokerDefaults_When_RouteNamesTopic()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();

        // act
        await using var bus = await TestBus.StartAsync(kafka.BootstrapServers, configureBus: RouteTo(topic));

        // assert
        Assert.Equal(1, kafka.GetPartitionCount(topic));
    }

    [Fact]
    public async Task StartAsync_Should_LeaveTopicUnchanged_When_TopicExists()
    {
        // arrange
        var existing = KafkaFixture.CreateTopicName();
        var missing = KafkaFixture.CreateTopicName();
        await kafka.Admin.CreateTopicsAsync([new TopicSpecification { Name = existing, NumPartitions = 2 }]);

        // act
        await using var bus = await TestBus.StartAsync(
            kafka.BootstrapServers,
            transport =>
            {
                transport.DeclareTopic(existing).Partitions(5);
                transport.DeclareTopic(missing).Partitions(4);
            });

        // assert
        Assert.Equal(2, kafka.GetPartitionCount(existing));
        Assert.Equal(4, kafka.GetPartitionCount(missing));
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(false, null, false)]
    [InlineData(false, true, true)]
    [InlineData(null, false, false)]
    public async Task StartAsync_Should_FollowAutoProvision_When_ConfiguredOnTransportAndTopic(
        bool? transportSetting,
        bool? topicSetting,
        bool exists)
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();

        // act
        await using var bus = await TestBus.StartAsync(
            kafka.BootstrapServers,
            transport =>
            {
                if (transportSetting is { } autoProvisionTransport)
                {
                    transport.AutoProvision(autoProvisionTransport);
                }

                var declaration = transport.DeclareTopic(topic);
                if (topicSetting is { } autoProvisionTopic)
                {
                    declaration.AutoProvision(autoProvisionTopic);
                }
            });

        // assert
        Assert.Equal(exists, kafka.GetPartitionCount(topic) is not null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartAsync_Should_CreateRoutedTopicOnlyWhenDeclared_When_BindingIsExplicit(bool declare)
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();

        // act
        await using var bus = await TestBus.StartAsync(
            kafka.BootstrapServers,
            transport =>
            {
                transport.BindExplicitly();
                if (declare)
                {
                    transport.DeclareTopic(topic);
                }
            },
            RouteTo(topic));

        // assert
        Assert.Equal(declare, kafka.GetPartitionCount(topic) is not null);
    }

    [Fact]
    public async Task StartAsync_Should_CreateTheTopic_When_TheFirstMetadataAnswersNameNoController()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await using var proxy = new BrokerProxy(kafka.BootstrapServers, group: topic)
        {
            ControllerHiddenFor = TimeSpan.FromSeconds(5)
        };
        var watch = Stopwatch.StartNew();

        // act
        await using var bus = await TestBus.StartAsync(
            proxy.BootstrapServers,
            transport => transport.DeclareTopic(topic));
        watch.Stop();

        // assert
        Assert.True(proxy.HiddenControllers > 0);
        Assert.Equal(1, kafka.GetPartitionCount(topic));
        // One request that waits out its time takes 60 seconds.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"The start took {watch.Elapsed}.");
    }

    [Fact]
    public async Task StartAsync_Should_CreateTheMissingTopic_When_EveryCreationReachesTheBrokerLate()
    {
        // arrange
        var existing = KafkaFixture.CreateTopicName("existing");
        var missing = KafkaFixture.CreateTopicName("missing");
        await kafka.CreateTopicAsync(existing, partitions: 2);
        await using var proxy = new BrokerProxy(kafka.BootstrapServers, group: missing)
        {
            // The first request has given up by then, so its repeat finds both topics.
            CreationHeldFor = TimeSpan.FromSeconds(3)
        };

        // act
        await using var bus = await TestBus.StartAsync(
            proxy.BootstrapServers,
            transport =>
            {
                transport.ConfigureProducer(c => c.SocketTimeoutMs = 20_000);
                transport.DeclareTopic(existing);
                transport.DeclareTopic(missing);
            });

        // assert
        Assert.True(proxy.Creations > 1);
        Assert.Equal(2, kafka.GetPartitionCount(existing));
        Assert.Equal(1, kafka.GetPartitionCount(missing));
    }

    [Fact]
    public async Task StartAsync_Should_GiveUpAfterTheSocketTimeout_When_TheBrokerIsUnreachable()
    {
        // arrange
        var watch = Stopwatch.StartNew();

        // act
        var exception = await Assert.ThrowsAsync<KafkaException>(
            () => TestBus.StartAsync(
                "localhost:1",
                transport =>
                {
                    transport.ConfigureProducer(c => c.SocketTimeoutMs = 10_000);
                    transport.DeclareTopic("unreachable");
                }));
        watch.Stop();

        // assert
        Assert.Equal("Failed while waiting for controller: Local: Timed out", exception.Message);
        // The requests share the time. With the full time for each, they take 24 seconds.
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(9.5), TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task Describe_Should_ListTopics_When_TopicsAreDeclaredAndRouted()
    {
        // arrange
        await using var bus = await TestBus.StartAsync(
            kafka.BootstrapServers,
            transport => transport.DeclareTopic("describe-declared").Partitions(2),
            RouteTo("describe-routed"));

        // act
        var description = bus.Transport.Describe();

        // assert
        description
            .Topology!
            .Entities
            .Select(e => $"{e.Kind} {e.Name} {e.Properties!["origin"]}")
            .MatchInlineSnapshots(
            [
                """
                topic describe-declared declared
                """,
                """
                topic describe-routed convention
                """
            ]);
    }

    private static Action<IMessageBusHostBuilder> RouteTo(string topic)
        => builder => builder.AddMessage<ProvisionedEvent>(
            m => m.Publish(route => route.ToKafkaTopic(topic)));

    public sealed record ProvisionedEvent(string Text);
}
