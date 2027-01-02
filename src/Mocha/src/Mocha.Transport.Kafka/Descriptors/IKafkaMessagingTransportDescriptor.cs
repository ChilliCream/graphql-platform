using Confluent.Kafka;

namespace Mocha.Transport.Kafka;

/// <summary>
/// Configures a Kafka messaging transport.
/// </summary>
public interface IKafkaMessagingTransportDescriptor
    : IMessagingTransportDescriptor
    , IMessagingDescriptor<KafkaTransportConfiguration>
{
    /// <inheritdoc cref="IMessagingTransportDescriptor.ModifyOptions" />
    new IKafkaMessagingTransportDescriptor ModifyOptions(Action<TransportOptions> configure);

    /// <inheritdoc cref="IMessagingTransportDescriptor.Schema" />
    new IKafkaMessagingTransportDescriptor Schema(string schema);

    /// <inheritdoc cref="IMessagingTransportDescriptor.BindImplicitly" />
    new IKafkaMessagingTransportDescriptor BindImplicitly();

    /// <inheritdoc cref="IMessagingTransportDescriptor.BindExplicitly" />
    new IKafkaMessagingTransportDescriptor BindExplicitly();

    /// <summary>
    /// Sets the brokers the clients connect to first.
    /// </summary>
    /// <param name="bootstrapServers">A comma separated list of host and port.</param>
    /// <returns>The descriptor for method chaining.</returns>
    IKafkaMessagingTransportDescriptor BootstrapServers(string bootstrapServers);

    /// <summary>
    /// Configures the producer. The transport owns <c>enable.idempotence</c>, <c>acks</c>,
    /// <c>partitioner</c>, <c>transactional.id</c>, <c>dotnet.producer.enable.background.poll</c> and
    /// <c>dotnet.producer.enable.delivery.reports</c>, and startup fails when the delegate changes one of
    /// them.
    /// </summary>
    /// <param name="configure">A delegate that changes the producer configuration.</param>
    /// <returns>The descriptor for method chaining.</returns>
    IKafkaMessagingTransportDescriptor ConfigureProducer(Action<ProducerConfig> configure);

    /// <summary>
    /// Configures the consumers. The transport owns <c>enable.auto.commit</c>,
    /// <c>enable.auto.offset.store</c>, <c>auto.offset.reset</c>, <c>enable.partition.eof</c>,
    /// <c>group.id</c>, <c>partition.assignment.strategy</c> and <c>group.protocol</c>, and startup
    /// fails when the delegate changes one of them.
    /// </summary>
    /// <param name="configure">A delegate that changes the consumer configuration.</param>
    /// <returns>The descriptor for method chaining.</returns>
    IKafkaMessagingTransportDescriptor ConfigureConsumer(Action<ConsumerConfig> configure);

    /// <summary>
    /// Sets whether topics are created on the broker. The default is <c>true</c>.
    /// </summary>
    /// <param name="autoProvision">Whether to create topics.</param>
    /// <returns>The descriptor for method chaining.</returns>
    IKafkaMessagingTransportDescriptor AutoProvision(bool autoProvision = true);

    /// <summary>
    /// Declares a topic. Calls with the same name return the same descriptor.
    /// </summary>
    /// <param name="name">The name of the topic.</param>
    /// <returns>A descriptor of the topic.</returns>
    IKafkaTopicTopologyDescriptor DeclareTopic(string name);

    /// <summary>
    /// Consumes a topic for a group. The group stores its own position of every partition.
    /// </summary>
    /// <param name="name">The name of the topic.</param>
    /// <param name="group">The name of the group.</param>
    /// <returns>A descriptor of the stream.</returns>
    IKafkaStreamDescriptor Stream(string name, string group);

    /// <inheritdoc cref="IMessagingTransportDescriptor.Name" />
    new IKafkaMessagingTransportDescriptor Name(string name);

    /// <inheritdoc cref="IMessagingTransportDescriptor.AddConvention" />
    new IKafkaMessagingTransportDescriptor AddConvention(IConvention convention);

    /// <inheritdoc cref="IMessagingTransportDescriptor.IsDefaultTransport" />
    new IKafkaMessagingTransportDescriptor IsDefaultTransport();

    /// <inheritdoc cref="IMessagingTransportDescriptor.UseRoutingStrategy" />
    new IKafkaMessagingTransportDescriptor UseRoutingStrategy(Func<IServiceProvider, RoutingStrategy> factory);

    /// <inheritdoc cref="IMessagingTransportDescriptor.UseDispatch" />
    new IKafkaMessagingTransportDescriptor UseDispatch(
        DispatchMiddlewareConfiguration configuration,
        string? before = null,
        string? after = null);

    /// <inheritdoc cref="IMessagingTransportDescriptor.UseReceive" />
    new IKafkaMessagingTransportDescriptor UseReceive(
        ReceiveMiddlewareConfiguration configuration,
        string? before = null,
        string? after = null);
}
