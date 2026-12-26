using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Confluent.Kafka.Admin;

namespace Mocha.Transport.Kafka.Tests.Helpers;

/// <summary>
/// Creates what the tests of consuming need on the broker, and reads the positions of a group.
/// </summary>
public static class KafkaStreamExtensions
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    public static Task CreateTopicAsync(this KafkaFixture kafka, string topic, int partitions = 1)
        => kafka.Admin.CreateTopicsAsync([new TopicSpecification { Name = topic, NumPartitions = partitions }]);

    public static Task AddPartitionsAsync(this KafkaFixture kafka, string topic, int partitions)
        => kafka.Admin.CreatePartitionsAsync(
            [new PartitionsSpecification { Topic = topic, IncreaseTo = partitions }]);

    /// <summary>
    /// Takes the permission to read a topic, or as a group, away from everyone. Everything else stays
    /// allowed.
    /// </summary>
    public static Task DenyReadAsync(this KafkaFixture kafka, ResourceType type, string name)
        => kafka.DenyAsync(type, name, AclOperation.Read);

    /// <summary>
    /// Takes one permission for a resource away from everyone. Everything else stays allowed.
    /// </summary>
    public static Task DenyAsync(
        this KafkaFixture kafka,
        ResourceType type,
        string name,
        AclOperation operation)
        => kafka.Admin.CreateAclsAsync(
            [
                CreateAcl(type, name, AclOperation.All, AclPermissionType.Allow),
                CreateAcl(type, name, operation, AclPermissionType.Deny)
            ]);

    /// <summary>
    /// Gives the permission to read back.
    /// </summary>
    public static Task AllowReadAsync(this KafkaFixture kafka, ResourceType type, string name)
        => kafka.AllowAsync(type, name, AclOperation.Read);

    /// <summary>
    /// Gives a permission that was taken away back.
    /// </summary>
    public static Task AllowAsync(
        this KafkaFixture kafka,
        ResourceType type,
        string name,
        AclOperation operation)
    {
        var denied = CreateAcl(type, name, operation, AclPermissionType.Deny);

        return kafka.Admin.DeleteAclsAsync([denied.ToFilter()]);
    }

    public static Task DeleteRecordsBeforeAsync(
        this KafkaFixture kafka,
        string topic,
        int partition,
        long offset)
        => kafka.Admin.DeleteRecordsAsync([new TopicPartitionOffset(topic, partition, offset)]);

    /// <summary>
    /// Creates the record that a bus would publish for a message.
    /// </summary>
    public static Message<byte[]?, byte[]> CreateRecord<TMessage>(this TestBus bus, TMessage message)
    {
        var identity = bus.Runtime.Messages.GetMessageType(typeof(TMessage))!.Identity;

        return new Message<byte[]?, byte[]>
        {
            Value = JsonSerializer.SerializeToUtf8Bytes(message),
            Headers =
            [
                new Header(MessageHeaders.Transport.MessageType.Key, Encoding.UTF8.GetBytes(identity)),
                new Header("x-content-type", "application/json"u8.ToArray())
            ]
        };
    }

    /// <summary>
    /// Produces one event for each name to a partition, in order.
    /// </summary>
    public static Task ProduceAsync(
        this KafkaFixture kafka,
        TestBus bus,
        string topic,
        int partition,
        params IEnumerable<string> names)
        => kafka.ProduceAsync(
            topic,
            partition,
            names.Select(name => bus.CreateRecord(new StreamEvent(name))));

    public static async Task ProduceAsync(
        this KafkaFixture kafka,
        string topic,
        int partition,
        params IEnumerable<Message<byte[]?, byte[]>> records)
    {
        var config = new ProducerConfig { BootstrapServers = kafka.BootstrapServers };

        using var producer = new ProducerBuilder<byte[]?, byte[]>(config).Build();

        // Records that are produced one after another keep their order in the partition.
        await Task.WhenAll(
            records.Select(
                record => producer.ProduceAsync(
                    new TopicPartition(topic, partition),
                    record,
                    TestContext.Current.CancellationToken)));
    }

    /// <summary>
    /// The position a group has stored for a partition, or <c>null</c> when it has none.
    /// </summary>
    public static long? GetCommitted(this KafkaFixture kafka, string group, string topic, int partition = 0)
    {
        using var consumer = CreateGroupConsumer(kafka, group);
        var offset = consumer.Committed([new TopicPartition(topic, partition)], s_timeout)[0].Offset;

        return offset == Offset.Unset ? null : offset.Value;
    }

    /// <summary>
    /// Stores a position for a group that has no member.
    /// </summary>
    public static void Commit(this KafkaFixture kafka, string group, string topic, int partition, long offset)
    {
        using var consumer = CreateGroupConsumer(kafka, group);
        consumer.Commit([new TopicPartitionOffset(topic, partition, offset)]);
    }

    public static async Task<int> CountMembersAsync(this KafkaFixture kafka, string group)
    {
        var result = await kafka.Admin.DescribeConsumerGroupsAsync([group]);

        return result.ConsumerGroupDescriptions.Single().Members.Count;
    }

    internal static AclBinding CreateAcl(
        ResourceType type,
        string name,
        AclOperation operation,
        AclPermissionType permission)
        => new()
        {
            Pattern = new ResourcePattern
            {
                Type = type,
                Name = name,
                ResourcePatternType = ResourcePatternType.Literal
            },
            Entry = new AccessControlEntry
            {
                Principal = "User:*",
                Host = "*",
                Operation = operation,
                PermissionType = permission
            }
        };

    private static IConsumer<byte[]?, byte[]> CreateGroupConsumer(KafkaFixture kafka, string group)
        => new ConsumerBuilder<byte[]?, byte[]>(
                new ConsumerConfig
                {
                    BootstrapServers = kafka.BootstrapServers,
                    GroupId = group,
                    EnableAutoCommit = false
                })
            .Build();
}
