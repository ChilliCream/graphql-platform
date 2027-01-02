using System.Runtime.CompilerServices;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using CookieCrumble.Resources;
using Mocha.Transport.Kafka.Tests.Helpers;
using Testcontainers.Kafka;

[assembly: AssemblyFixture(typeof(KafkaFixture))]

namespace Mocha.Transport.Kafka.Tests.Helpers;

/// <summary>
/// One broker for all tests of the assembly. The broker does not create topics by itself, so a topic that
/// exists was created by the transport or by a test. Every test uses topics of its own.
/// </summary>
public sealed class KafkaFixture : IAsyncLifetime
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private readonly BrokerResource _resource = new();
    private readonly Lazy<IAdminClient> _admin;

    public KafkaFixture()
    {
        _admin = new Lazy<IAdminClient>(
            () => new AdminClientBuilder(new AdminClientConfig { BootstrapServers = BootstrapServers }).Build());
    }

    public string BootstrapServers => _resource.BootstrapServers;

    public IAdminClient Admin => _admin.Value;

    public async ValueTask InitializeAsync() => await _resource.InitializeAsync();

    public async ValueTask DisposeAsync()
    {
        if (_admin.IsValueCreated)
        {
            _admin.Value.Dispose();
        }

        await _resource.DisposeAsync();
    }

    public static string CreateTopicName([CallerMemberName] string testName = "")
        => $"{testName}-{Guid.NewGuid():N}";

    /// <summary>
    /// Gets the number of partitions of a topic, or <c>null</c> when the topic does not exist.
    /// </summary>
    public int? GetPartitionCount(string topic)
        => Admin.GetMetadata(s_timeout).Topics.SingleOrDefault(t => t.Topic == topic)?.Partitions.Count;

    /// <summary>
    /// Gets the number of records in a topic that no record was deleted from.
    /// </summary>
    public async Task<int> CountRecordsAsync(string topic)
    {
        var partitions = GetPartitionCount(topic)
            ?? throw new InvalidOperationException($"No topic '{topic}'.");
        var ends = await Admin.ListOffsetsAsync(
            Enumerable
                .Range(0, partitions)
                .Select(p => new TopicPartitionOffsetSpec
                {
                    TopicPartition = new TopicPartition(topic, p),
                    OffsetSpec = OffsetSpec.Latest()
                }));

        return (int)ends.ResultInfos.Sum(r => r.TopicPartitionOffsetError.Offset.Value);
    }

    /// <summary>
    /// Reads the first records of a topic, ordered by partition and offset.
    /// </summary>
    public IReadOnlyList<ConsumeResult<byte[]?, byte[]>> Consume(string topic, int count)
    {
        var config = new ConsumerConfig
        {
            BootstrapServers = BootstrapServers,
            GroupId = Guid.NewGuid().ToString("N"),
            EnableAutoCommit = false
        };

        using var consumer = new ConsumerBuilder<byte[]?, byte[]>(config).Build();

        var partitions = GetPartitionCount(topic) ?? throw new InvalidOperationException($"No topic '{topic}'.");
        consumer.Assign(
            Enumerable.Range(0, partitions).Select(p => new TopicPartitionOffset(topic, p, Offset.Beginning)));

        var records = new List<ConsumeResult<byte[]?, byte[]>>(count);
        using var timeout = new CancellationTokenSource(s_timeout);
        while (records.Count < count)
        {
            records.Add(consumer.Consume(timeout.Token));
        }

        return records.OrderBy(r => r.Partition.Value).ThenBy(r => r.Offset.Value).ToList();
    }

    /// <summary>
    /// Produces one record for each key with the console producer of the broker, which is a Java producer.
    /// </summary>
    public async Task ProduceWithJavaAsync(string topic, IEnumerable<string> keys)
    {
        var records = string.Concat(keys.Select(key => $"{key}:java\\n"));

        await _resource.ExecAsync(
            $"printf '{records}' | kafka-console-producer --bootstrap-server localhost:9093 --topic '{topic}' "
            + "--property parse.key=true --property key.separator=:");
    }

    private sealed class BrokerResource : KafkaResource
    {
        public async Task ExecAsync(string script)
        {
            var result = await Container.ExecAsync(["sh", "-c", script], TestContext.Current.CancellationToken);

            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException($"'{script}' failed: {result.Stderr}");
            }
        }

        protected override KafkaBuilder Configure(KafkaBuilder builder)
            => builder.WithEnvironment("KAFKA_AUTO_CREATE_TOPICS_ENABLE", "false");
    }
}
