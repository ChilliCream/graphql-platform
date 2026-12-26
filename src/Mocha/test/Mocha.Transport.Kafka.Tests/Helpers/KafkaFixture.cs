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

    public async ValueTask InitializeAsync()
    {
        await _resource.InitializeAsync();
        await WaitUntilTopicsAreCreatedAsync(Admin);
    }

    /// <summary>
    /// Freezes the broker, which then answers nothing. Only for a broker of a test's own.
    /// </summary>
    public Task PauseAsync() => _resource.PauseAsync();

    /// <summary>
    /// Wakes the broker and waits until it creates topics and ACLs again, which takes a while after a
    /// pause.
    /// </summary>
    public async Task UnpauseAsync()
    {
        await _resource.UnpauseAsync();
        await WaitUntilTopicsAreCreatedAsync(Admin);
        await WaitUntilAclsAreCreatedAsync(Admin);
    }

    /// <summary>
    /// Waits until a broker creates topics, which takes a while after it has started or woken up.
    /// </summary>
    public static async Task WaitUntilTopicsAreCreatedAsync(IAdminClient admin)
    {
        // A request can wait out its whole time although the broker is ready by then.
        var options = new CreateTopicsOptions { RequestTimeout = TimeSpan.FromSeconds(5) };
        using var timeout = new CancellationTokenSource(s_timeout);

        while (true)
        {
            try
            {
                await admin.CreateTopicsAsync(
                    [new TopicSpecification { Name = CreateTopicName("probe"), NumPartitions = 1 }],
                    options);
                return;
            }
            catch (KafkaException) when (!timeout.IsCancellationRequested)
            {
                await Task.Delay(200, timeout.Token);
            }
        }
    }

    // The authorizer has a session of its own with ZooKeeper, which can expire during a pause.
    private static async Task WaitUntilAclsAreCreatedAsync(IAdminClient admin)
    {
        // Allows everything on a topic that no test has, so the probe restricts nothing.
        var probe = KafkaStreamExtensions.CreateAcl(
            ResourceType.Topic,
            CreateTopicName("probe"),
            AclOperation.All,
            AclPermissionType.Allow);
        using var timeout = new CancellationTokenSource(s_timeout);

        while (true)
        {
            try
            {
                await admin.CreateAclsAsync([probe]);
                break;
            }
            // The broker answers with an unknown error while the authorizer is not ready.
            catch (CreateAclsException ex) when (!timeout.IsCancellationRequested
                && ex.Results.All(static r => r.Error.Code is ErrorCode.Unknown))
            {
                await Task.Delay(200, timeout.Token);
            }
        }

        await admin.DeleteAclsAsync([probe.ToFilter()]);
    }

    /// <summary>
    /// Changes one byte in the second batch of the first partition of a topic, as a broken disk would.
    /// </summary>
    /// <param name="topic">A topic whose records were produced one by one, each in a batch of its own.</param>
    /// <param name="position">The position of the byte, counted from the start of the batch.</param>
    public Task DamageSecondBatchAsync(string topic, int position)
        => _resource.ExecAsync(
            $"f=$(ls /var/lib/kafka/data/{topic}-0/*.log); "
            // A batch starts with its offset and its length, which counts what follows these 12 bytes.
            + "l=$((0x$(od -An -tx1 -j8 -N4 $f | tr -d ' '))); "
            + $"printf '\\011' | dd of=$f bs=1 seek=$((12 + l + {position})) conv=notrunc");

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
        public Task PauseAsync() => Container.PauseAsync();

        public Task UnpauseAsync() => Container.UnpauseAsync();

        public async Task ExecAsync(string script)
        {
            var result = await Container.ExecAsync(["sh", "-c", script], TestContext.Current.CancellationToken);

            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException($"'{script}' failed: {result.Stderr}");
            }
        }

        protected override KafkaBuilder Configure(KafkaBuilder builder)
            => builder
                .WithEnvironment("KAFKA_AUTO_CREATE_TOPICS_ENABLE", "false")
                // For tests that take a permission away. Everything without an ACL stays allowed.
                .WithEnvironment(
                    "KAFKA_AUTHORIZER_CLASS_NAME",
                    "kafka.security.authorizer.AclAuthorizer")
                .WithEnvironment("KAFKA_ALLOW_EVERYONE_IF_NO_ACL_FOUND", "true");
    }
}
