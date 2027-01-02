namespace Mocha.Transport.Kafka;

/// <summary>
/// Configuration of a Kafka dispatch endpoint.
/// </summary>
public sealed class KafkaDispatchEndpointConfiguration : DispatchEndpointConfiguration
{
    /// <summary>
    /// Gets or sets the topic the endpoint publishes to.
    /// </summary>
    public string? TopicName { get; set; }
}
