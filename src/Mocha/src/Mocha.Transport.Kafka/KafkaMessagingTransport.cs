using System.Diagnostics.CodeAnalysis;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Mocha.Transport.Kafka;

/// <summary>
/// Kafka implementation of <see cref="MessagingTransport"/> that provisions topics, publishes to
/// them and consumes them as streams.
/// </summary>
public sealed class KafkaMessagingTransport : MessagingTransport
{
    private readonly Action<IKafkaMessagingTransportDescriptor> _configure;
    private KafkaMessagingTopology _topology = null!;
    private ConsumerConfig _consumerConfig = null!;

    /// <summary>
    /// Creates a new Kafka transport with the specified configuration delegate.
    /// </summary>
    /// <param name="configure">A delegate that configures the transport.</param>
    public KafkaMessagingTransport(Action<IKafkaMessagingTransportDescriptor> configure)
    {
        _configure = configure;
    }

    /// <inheritdoc />
    public override KafkaMessagingTopology Topology => _topology;

    internal KafkaDispatcher Dispatcher { get; private set; } = null!;

    internal override bool SupportsTombstones => true;

    /// <inheritdoc />
    protected override MessagingTransportConfiguration CreateConfiguration(IMessagingSetupContext context)
    {
        var descriptor = new KafkaMessagingTransportDescriptor(context);

        _configure(descriptor);

        return descriptor.CreateConfiguration();
    }

    /// <summary>
    /// Validates the client settings, creates the declared topics of the topology and creates the producer.
    /// </summary>
    /// <param name="context">The setup context.</param>
    protected override void OnAfterInitialized(IMessagingSetupContext context)
    {
        var configuration = (KafkaTransportConfiguration)Configuration;

        var producer = KafkaClientConfiguration.CreateProducer(configuration);

        // Created here, so that a delegate that changes an owned setting fails at startup.
        _consumerConfig = KafkaClientConfiguration.CreateConsumer(configuration);

        if (string.IsNullOrWhiteSpace(producer.BootstrapServers))
        {
            throw ThrowHelper.BootstrapServersRequired(Name);
        }

        _topology = new KafkaMessagingTopology(
            this,
            CreateTopologyAddress(Schema, producer.BootstrapServers),
            configuration.AutoProvision ?? true);

        foreach (var topic in configuration.Topics)
        {
            _topology.AddTopic(topic);
        }

        Dispatcher = new KafkaDispatcher(
            producer,
            context.Services.GetRequiredService<ILogger<KafkaMessagingTransport>>(),
            context.Services.GetRequiredService<TimeProvider>());
    }

    /// <summary>
    /// Creates the configuration of a consumer of a group.
    /// </summary>
    internal ConsumerConfig CreateConsumerConfig(string group)
        => new(new Dictionary<string, string>(_consumerConfig)) { GroupId = group };

    private static Uri CreateTopologyAddress(string schema, string bootstrapServers)
    {
        // The first broker names the transport. It can carry a protocol, such as "SSL://host:9093".
        var broker = bootstrapServers.Split(',')[0].Trim();
        var protocolEnd = broker.IndexOf("://", StringComparison.Ordinal);
        if (protocolEnd >= 0)
        {
            broker = broker[(protocolEnd + 3)..];
        }

        return new Uri($"{schema}://{broker}/");
    }

    /// <summary>
    /// Creates the topics of the topology that do not exist, and prepares the error topics of the
    /// stream endpoints that are going to be started.
    /// </summary>
    /// <param name="context">The configuration context for the current startup phase.</param>
    /// <param name="cancellationToken">A token to cancel the provisioning.</param>
    protected override async ValueTask OnBeforeStartAsync(
        IMessagingConfigurationContext context,
        CancellationToken cancellationToken)
    {
        await KafkaTopicProvisioner
            .ProvisionAsync(
                Dispatcher,
                _topology.Topics.Where(_topology.ShouldProvision).ToList(),
                cancellationToken)
            .ConfigureAwait(false);

        if (RuntimeMode == MessagingRuntimeMode.DispatchAndReceive)
        {
            // All at once, so that a broker that does not answer delays the start only once.
            await Task
                .WhenAll(
                    ReceiveEndpoints
                        .OfType<KafkaStreamEndpoint>()
                        .Select(e => e.PrepareErrorTopicAsync(cancellationToken)))
                .ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    protected override async ValueTask OnAfterStopAsync(CancellationToken cancellationToken)
        => await Dispatcher.FlushAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public override TransportDescription Describe()
    {
        var receiveEndpoints = ReceiveEndpoints.Select(e => e.Describe()).ToList();
        var dispatchEndpoints = DispatchEndpoints.Select(e => e.Describe()).ToList();
        var entities = new List<TopologyEntityDescription>();

        foreach (var topic in _topology.Topics)
        {
            entities.Add(
                new TopologyEntityDescription(
                    MochaUrn.TopologyEntity(topic.Address.ToString(), "topic", topic.Name),
                    "topic",
                    topic.Name,
                    topic.Address.ToString(),
                    "inbound",
                    new Dictionary<string, object?>
                    {
                        ["partitions"] = topic.Partitions,
                        ["replicationFactor"] = topic.ReplicationFactor,
                        ["autoProvision"] = _topology.ShouldProvision(topic),
                        ["origin"] = topic.Origin
                    }));
        }

        return new TransportDescription(
            Urn,
            _topology.Address.ToString(),
            Name,
            Schema,
            nameof(KafkaMessagingTransport),
            receiveEndpoints,
            dispatchEndpoints,
            new TopologyDescription(_topology.Address.ToString(), entities, []));
    }

    /// <inheritdoc />
    public override bool TryGetDispatchEndpoint(Uri address, [NotNullWhen(true)] out DispatchEndpoint? endpoint)
    {
        if (KafkaDestinations.TryGetTopicName(Schema, _topology.Address, address, out var topicName))
        {
            foreach (var candidate in DispatchEndpoints)
            {
                if (candidate.IsCompleted && ((KafkaTopic)candidate.Destination).Name == topicName)
                {
                    endpoint = candidate;
                    return true;
                }
            }
        }

        endpoint = null;
        return false;
    }

    /// <inheritdoc />
    protected override ReceiveEndpoint CreateReceiveEndpoint() => new KafkaStreamEndpoint(this);

    /// <inheritdoc />
    protected override DispatchEndpoint CreateDispatchEndpoint() => new KafkaDispatchEndpoint(this);

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (Dispatcher is not null)
        {
            await Dispatcher.DisposeAsync().ConfigureAwait(false);
        }
    }
}
