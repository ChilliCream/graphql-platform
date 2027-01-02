using Confluent.Kafka;

namespace Mocha.Transport.Kafka;

/// <summary>
/// Configuration of a Kafka messaging transport.
/// </summary>
public class KafkaTransportConfiguration : MessagingTransportConfiguration
{
    /// <summary>
    /// The default transport name used when no explicit name is specified.
    /// </summary>
    public const string DefaultName = "kafka";

    /// <summary>
    /// The default URI schema used for Kafka transport addresses.
    /// </summary>
    public const string DefaultSchema = "kafka";

    /// <summary>
    /// Creates a new configuration instance with the default name and schema.
    /// </summary>
    public KafkaTransportConfiguration()
    {
        Name = DefaultName;
        Schema = DefaultSchema;
        RoutingStrategyFactory = static _ => new KafkaRoutingStrategy();
    }

    /// <summary>
    /// Gets or sets the brokers the clients connect to first, as a comma separated list of host and port.
    /// </summary>
    public string? BootstrapServers { get; set; }

    /// <summary>
    /// Gets or sets the delegates that configure the producer, applied in order.
    /// </summary>
    public List<Action<ProducerConfig>> ProducerConfigurations { get; set; } = [];

    /// <summary>
    /// Gets or sets the delegates that configure the consumers, applied in order.
    /// </summary>
    public List<Action<ConsumerConfig>> ConsumerConfigurations { get; set; } = [];

    /// <summary>
    /// Gets or sets the explicitly declared topics of this transport.
    /// </summary>
    public List<KafkaTopicConfiguration> Topics { get; set; } = [];

    /// <summary>
    /// Gets or sets whether topics are created on the broker. <c>null</c> means <c>true</c>, and each
    /// topic can override it.
    /// </summary>
    public bool? AutoProvision { get; set; }
}
