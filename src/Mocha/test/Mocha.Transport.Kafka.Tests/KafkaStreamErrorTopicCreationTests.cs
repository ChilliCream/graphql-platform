using CookieCrumble.Resources;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Mocha.Transport.Kafka.Tests.Helpers;

namespace Mocha.Transport.Kafka.Tests;

/// <summary>
/// A broker that creates a topic as soon as somebody asks for it, as a broker does by default.
/// </summary>
public sealed class KafkaStreamErrorTopicCreationTests(KafkaStreamErrorTopicCreationTests.Broker broker)
    : IClassFixture<KafkaStreamErrorTopicCreationTests.Broker>
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task StartAsync_Should_NotCreateTheErrorTopic_When_ItAsksWhetherItExists()
    {
        // arrange
        using var admin = new AdminClientBuilder(
                new AdminClientConfig { BootstrapServers = broker.BootstrapServers })
            .Build();
        var topic = KafkaFixture.CreateTopicName("asked");
        var errorTopic = $"{topic}_{topic}_error";
        await admin.CreateTopicsAsync([new TopicSpecification { Name = topic, NumPartitions = 1 }]);

        // act
        await using var bus = await StreamBus.StartAsync(
            broker.BootstrapServers,
            topic,
            topic,
            new StreamRecorder(),
            configureTransport: t => t.AutoProvision(false));
        await Task.Delay(TimeSpan.FromSeconds(2), TestToken);

        // assert
        Assert.Equal([topic], GetTopics());

        // Producing creates it, so the broker does create topics.
        using var producer = new ProducerBuilder<Null, string>(
                new ProducerConfig { BootstrapServers = broker.BootstrapServers })
            .Build();
        await producer.ProduceAsync(errorTopic, new Message<Null, string> { Value = "x" }, TestToken);
        Assert.Equal([topic, errorTopic], GetTopics());

        IEnumerable<string> GetTopics()
            => admin.GetMetadata(s_timeout).Topics
                .Select(t => t.Topic)
                .Where(t => t.StartsWith(topic, StringComparison.Ordinal))
                .Order(StringComparer.Ordinal);
    }

    public sealed class Broker : IAsyncLifetime
    {
        private readonly KafkaResource _resource = new();

        public string BootstrapServers => _resource.BootstrapServers;

        public async ValueTask InitializeAsync()
        {
            await _resource.InitializeAsync();

            using var admin = new AdminClientBuilder(
                    new AdminClientConfig { BootstrapServers = BootstrapServers })
                .Build();
            await KafkaFixture.WaitUntilTopicsAreCreatedAsync(admin);
        }

        public ValueTask DisposeAsync() => _resource.DisposeAsync();
    }
}
