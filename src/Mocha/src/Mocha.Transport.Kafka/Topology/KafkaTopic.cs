namespace Mocha.Transport.Kafka;

/// <summary>
/// A topic of the Kafka topology.
/// </summary>
public sealed class KafkaTopic : TopologyResource<KafkaTopicConfiguration>
{
    private volatile bool _isProvisioned;

    /// <summary>
    /// Gets the name of the topic.
    /// </summary>
    public string Name { get; private set; } = null!;

    /// <summary>
    /// Gets the number of partitions the topic is created with, or <c>null</c> for the default of the
    /// broker.
    /// </summary>
    public int? Partitions { get; private set; }

    /// <summary>
    /// Gets the number of replicas the topic is created with, or <c>null</c> for the default of the broker.
    /// </summary>
    public short? ReplicationFactor { get; private set; }

    /// <summary>
    /// Gets whether the topic is created on the broker, or <c>null</c> to use the setting of the transport.
    /// </summary>
    public bool? AutoProvision { get; private set; }

    /// <summary>
    /// Whether the topic is known to exist on the broker.
    /// </summary>
    internal bool IsProvisioned
    {
        get => _isProvisioned;
        set => _isProvisioned = value;
    }

    protected override void OnInitialize(KafkaTopicConfiguration configuration)
    {
        Name = configuration.Name!;
        Partitions = configuration.Partitions;
        ReplicationFactor = configuration.ReplicationFactor;
        AutoProvision = configuration.AutoProvision;
    }

    protected override void OnComplete(KafkaTopicConfiguration configuration)
        => Address = new UriBuilder(Topology.Address) { Path = "t/" + Name }.Uri;
}
