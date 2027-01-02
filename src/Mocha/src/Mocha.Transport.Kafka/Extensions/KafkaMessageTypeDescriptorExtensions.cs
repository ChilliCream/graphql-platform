namespace Mocha.Transport.Kafka;

/// <summary>
/// Extension methods for directing outbound routes to Kafka topics.
/// </summary>
public static class KafkaMessageTypeDescriptorExtensions
{
    /// <summary>
    /// Sets the destination of the outbound route to a Kafka topic of the transport with the default
    /// schema.
    /// </summary>
    /// <param name="descriptor">The outbound route descriptor.</param>
    /// <param name="topicName">The name of the topic.</param>
    /// <returns>The descriptor for method chaining.</returns>
    /// <exception cref="InvalidOperationException">Kafka does not allow the name.</exception>
    public static IOutboundRouteDescriptor ToKafkaTopic(this IOutboundRouteDescriptor descriptor, string topicName)
    {
        KafkaTopicName.EnsureValid(topicName);

        return descriptor.Destination(new Uri($"{KafkaTransportConfiguration.DefaultSchema}:t/{topicName}"));
    }
}
