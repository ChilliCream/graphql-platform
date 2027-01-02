namespace Mocha.Transport.Kafka;

/// <summary>
/// Configuration of a Kafka topic.
/// </summary>
public sealed class KafkaTopicConfiguration : TopologyConfiguration<KafkaMessagingTopology>
{
    /// <summary>
    /// Gets or sets the name of the topic.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// Gets or sets the number of partitions, or <c>null</c> for the default of the broker.
    /// </summary>
    public int? Partitions { get; set; }

    /// <summary>
    /// Gets or sets the number of replicas of each partition, or <c>null</c> for the default of the broker.
    /// </summary>
    public short? ReplicationFactor { get; set; }

    /// <summary>
    /// Gets or sets whether the topic is created on the broker, or <c>null</c> to use the setting of the
    /// transport.
    /// </summary>
    public bool? AutoProvision { get; set; }
}
