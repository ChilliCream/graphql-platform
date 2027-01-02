namespace Mocha.Transport.Kafka;

internal sealed class KafkaTopicTopologyDescriptor
    : MessagingDescriptorBase<KafkaTopicConfiguration>
    , IKafkaTopicTopologyDescriptor
{
    public KafkaTopicTopologyDescriptor(IMessagingConfigurationContext context, string name) : base(context)
    {
        Configuration = new KafkaTopicConfiguration { Name = name, Origin = TopologyOrigin.Declared };
    }

    protected internal override KafkaTopicConfiguration Configuration { get; protected set; }

    public IKafkaTopicTopologyDescriptor Partitions(int partitions)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(partitions);

        Configuration.Partitions = partitions;
        return this;
    }

    public IKafkaTopicTopologyDescriptor ReplicationFactor(short replicationFactor)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(replicationFactor);

        Configuration.ReplicationFactor = replicationFactor;
        return this;
    }

    public IKafkaTopicTopologyDescriptor AutoProvision(bool autoProvision = true)
    {
        Configuration.AutoProvision = autoProvision;
        return this;
    }

    public KafkaTopicConfiguration CreateConfiguration() => Configuration;
}
