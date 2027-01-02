namespace Mocha.Transport.Kafka;

/// <summary>
/// Declares a Kafka topic. The declaration applies when the topic is created, and an existing topic is
/// never changed.
/// </summary>
public interface IKafkaTopicTopologyDescriptor : IMessagingDescriptor<KafkaTopicConfiguration>
{
    /// <summary>
    /// Sets the number of partitions. The default is the default of the broker.
    /// </summary>
    /// <param name="partitions">The number of partitions.</param>
    /// <returns>The descriptor for method chaining.</returns>
    IKafkaTopicTopologyDescriptor Partitions(int partitions);

    /// <summary>
    /// Sets the number of replicas of each partition. The default is the default of the broker.
    /// </summary>
    /// <param name="replicationFactor">The number of replicas.</param>
    /// <returns>The descriptor for method chaining.</returns>
    IKafkaTopicTopologyDescriptor ReplicationFactor(short replicationFactor);

    /// <summary>
    /// Sets whether the topic is created on the broker.
    /// </summary>
    /// <param name="autoProvision">Whether to create the topic.</param>
    /// <returns>The descriptor for method chaining.</returns>
    IKafkaTopicTopologyDescriptor AutoProvision(bool autoProvision = true);
}
