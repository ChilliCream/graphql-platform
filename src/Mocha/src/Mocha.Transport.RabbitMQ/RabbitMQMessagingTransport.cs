using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;
using RabbitMQ.Client;

namespace Mocha.Transport.RabbitMQ;

/// <summary>
/// RabbitMQ implementation of <see cref="MessagingTransport"/> that manages connections, topology provisioning,
/// and the lifecycle of receive and dispatch endpoints backed by RabbitMQ queues and exchanges.
/// </summary>
public sealed class RabbitMQMessagingTransport : MessagingTransport
{
    private readonly Action<IRabbitMQMessagingTransportDescriptor> _configure;

    /// <summary>
    /// Creates a new RabbitMQ transport with the specified configuration delegate.
    /// </summary>
    /// <param name="configure">A delegate that configures the transport descriptor with endpoints, topology, and connection settings.</param>
    public RabbitMQMessagingTransport(Action<IRabbitMQMessagingTransportDescriptor> configure)
    {
        _configure = configure;
    }

    private RabbitMQMessagingTopology _topology = null!;

    /// <inheritdoc />
    public override RabbitMQMessagingTopology Topology => _topology;

    /// <summary>
    /// Gets the consumer manager responsible for registering and maintaining queue consumers with automatic reconnection.
    /// </summary>
    public RabbitMQConsumerManager ConsumerManager { get; private set; } = null!;

    /// <summary>
    /// Gets the dispatcher that provides pooled channels for publishing messages to RabbitMQ.
    /// </summary>
    public RabbitMQDispatcher Dispatcher { get; private set; } = null!;

    /// <summary>
    /// Gets the connection provider used to create RabbitMQ connections.
    /// </summary>
    public IRabbitMQConnectionProvider Connection { get; private set; } = null!;

    /// <summary>
    /// Gets the observers of delivery events, or <c>null</c> when nobody observes.
    /// </summary>
    internal MessageDeliveryObservers? Observers { get; private set; }

    /// <summary>
    /// Gets the broker of the delivery events: its host, port and virtual host, without credentials.
    /// </summary>
    internal string Broker { get; private set; } = null!;

    /// <summary>
    /// Resolves the RabbitMQ connection provider, builds the transport topology URI, and creates
    /// the owners of the two connections used for the lifetime of this transport.
    /// </summary>
    /// <remarks>
    /// Called once during the messaging host initialization phase, after the base transport has
    /// been initialized. If no custom <see cref="IRabbitMQConnectionProvider"/> was registered in
    /// configuration, a default provider backed by <see cref="IConnectionFactory"/> from DI is used.
    /// The topology URI is constructed from the connection host, port, and virtual host so that
    /// every endpoint address can be resolved relative to this transport.
    /// </remarks>
    /// <param name="context">The setup context providing access to the service provider and host configuration.</param>
    protected override void OnAfterInitialized(IMessagingSetupContext context)
    {
        var configuration = (RabbitMQTransportConfiguration)Configuration;

        configuration.ValidateStartTimeout();

        Connection =
            configuration.ConnectionProvider?.Invoke(context.Services)
            ?? new ConnectionFactoryRabbitMQConnectionProvider(
                context.Services.GetApplicationServices().GetRequiredService<IConnectionFactory>());

        Observers = context.Services.GetService<MessageDeliveryObservers>();

        var builder = new UriBuilder
        {
            Scheme = Schema,
            Host = Connection.Host,
            Port = Connection.Port,
            Path = Connection.VirtualHost
        };
        // The virtual host is escaped, so that no two virtual hosts give the same value.
        Broker = new UriBuilder { Scheme = Schema, Host = Connection.Host, Port = Connection.Port }
            .Uri.GetLeftPart(UriPartial.Authority)
            + "/"
            + Uri.EscapeDataString(Connection.VirtualHost);

        _topology = new RabbitMQMessagingTopology(
            this,
            builder.Uri,
            configuration.Defaults,
            configuration.AutoProvision ?? true);

        foreach (var exchange in configuration.Exchanges)
        {
            _topology.AddExchange(exchange);
        }

        foreach (var queue in configuration.Queues)
        {
            _topology.AddQueue(queue);
        }

        foreach (var binding in configuration.Bindings)
        {
            _topology.AddBinding(binding);
        }

        Dispatcher = CreateDispatcher(context, configuration);
        ConsumerManager = CreateConsumerManager(context, configuration);
    }

    private RabbitMQDispatcher CreateDispatcher(
        IMessagingSetupContext context,
        RabbitMQTransportConfiguration configuration)
    {
        var timeProvider = context.Services.GetTimeProvider();
        var logger = RabbitMQConnectionScopedLogger.Create(context, Name, Connection, RabbitMQConnectionRole.Dispatcher);

        return new RabbitMQDispatcher(
            new RabbitMQDispatcherOptions(),
            new RabbitMQConnectionManager(
                new RabbitMQConnectionLogger(logger, RabbitMQConnectionRole.Dispatcher),
                timeProvider,
                CreateConnectionManagerOptions(context, configuration),
                cancellationToken => Connection.CreateAsync(logger.ConnectionName, cancellationToken),
                ProvisionTopologyAsync));

        async Task ProvisionTopologyAsync(IConnection connection, CancellationToken cancellationToken)
        {
            var channel = await connection
                .CreateChannelAsync(cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            await using var channelDisposal = channel.ConfigureAwait(false);
            await new RabbitMQTopologyProvisioner(_topology, connection)
                .ProvisionAsync(channel, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private RabbitMQConsumerManager CreateConsumerManager(
        IMessagingSetupContext context,
        RabbitMQTransportConfiguration configuration)
    {
        var timeProvider = context.Services.GetTimeProvider();
        var logger = RabbitMQConnectionScopedLogger.Create(context, Name, Connection, RabbitMQConnectionRole.Consumer);

        return new RabbitMQConsumerManager(
            new RabbitMQConsumerLogger(logger, timeProvider),
            timeProvider,
            new RabbitMQConsumerManagerOptions(),
            new RabbitMQConnectionManager(
                new RabbitMQConnectionLogger(logger, RabbitMQConnectionRole.Consumer),
                timeProvider,
                CreateConnectionManagerOptions(context, configuration),
                cancellationToken => Connection.CreateAsync(logger.ConnectionName, cancellationToken),
                static (connection, cancellationToken) => connection.ProbeAsync(cancellationToken)));
    }

    private static RabbitMQConnectionManagerOptions CreateConnectionManagerOptions(
        IMessagingSetupContext context,
        RabbitMQTransportConfiguration configuration)
    {
        var options = context.Services.GetApplicationServices().GetService<RabbitMQConnectionManagerOptions>() ?? new();

        return configuration.StartTimeout is { } startTimeout
            ? options with { StartTimeout = startTimeout }
            : options;
    }

    /// <inheritdoc />
    public override TransportDescription Describe()
    {
        var receiveEndpoints = ReceiveEndpoints.Select(e => e.Describe()).ToList();

        var dispatchEndpoints = DispatchEndpoints.Select(e => e.Describe()).ToList();

        var entities = new List<TopologyEntityDescription>();
        var links = new List<TopologyLinkDescription>();

        foreach (var exchange in _topology.Exchanges)
        {
            entities.Add(
                new TopologyEntityDescription(
                    MochaUrn.TopologyEntity(exchange.Address?.ToString(), "exchange", exchange.Name),
                    "exchange",
                    exchange.Name,
                    exchange.Address?.ToString(),
                    "inbound",
                    new Dictionary<string, object?>
                    {
                        ["type"] = exchange.Type,
                        ["durable"] = exchange.Durable,
                        ["autoDelete"] = exchange.AutoDelete,
                        ["autoProvision"] = _topology.ShouldProvision(exchange),
                        ["origin"] = exchange.Origin
                    }));
        }

        foreach (var queue in _topology.Queues)
        {
            entities.Add(
                new TopologyEntityDescription(
                    MochaUrn.TopologyEntity(queue.Address?.ToString(), "queue", queue.Name),
                    "queue",
                    queue.Name,
                    queue.Address?.ToString(),
                    "outbound",
                    new Dictionary<string, object?>
                    {
                        ["durable"] = queue.Durable,
                        ["exclusive"] = queue.Exclusive,
                        ["autoDelete"] = queue.AutoDelete,
                        ["autoProvision"] = _topology.ShouldProvision(queue),
                        ["origin"] = queue.Origin
                    }));
        }

        foreach (var binding in _topology.Bindings)
        {
            var source = binding.Source.Address?.ToString();
            var target = binding switch
            {
                RabbitMQQueueBinding qb => qb.Destination.Address?.ToString(),
                RabbitMQExchangeBinding eb => eb.Destination.Address?.ToString(),
                _ => null
            };

            links.Add(
                new TopologyLinkDescription(
                    MochaUrn.TopologyLink(binding.Address?.ToString(), "bind", source, target),
                    "bind",
                    binding.Address?.ToString(),
                    source,
                    target,
                    "forward",
                    new Dictionary<string, object?>
                    {
                        ["routingKey"] = string.IsNullOrEmpty(binding.RoutingKey) ? null : binding.RoutingKey,
                        ["autoProvision"] = _topology.ShouldProvision(binding),
                        ["origin"] = binding.Origin
                    }));
        }

        var topology = new TopologyDescription(_topology.Address.ToString(), entities, links);

        return new TransportDescription(
            Urn,
            _topology.Address.ToString(),
            Name,
            Schema,
            nameof(RabbitMQMessagingTransport),
            receiveEndpoints,
            dispatchEndpoints,
            topology);
    }

    /// <inheritdoc />
    public override bool TryGetDispatchEndpoint(Uri address, [NotNullWhen(true)] out DispatchEndpoint? endpoint)
    {
        if (TryGetReplyDispatchEndpoint(address, out endpoint))
        {
            return true;
        }

        if (address.Scheme == Schema)
        {
            foreach (var candidate in DispatchEndpoints)
            {
                if (!candidate.IsCompleted)
                {
                    continue;
                }

                if (candidate.Address == address)
                {
                    endpoint = candidate;
                    return true;
                }
            }
        }

        if (Topology.Address.IsBaseOf(address))
        {
            foreach (var candidate in DispatchEndpoints)
            {
                if (!candidate.IsCompleted)
                {
                    continue;
                }

                if (candidate.Destination.Address == address)
                {
                    endpoint = candidate;
                    return true;
                }
            }
        }

        if (TryGetResourceName(address, "queue", out var queueName))
        {
            foreach (var candidate in DispatchEndpoints)
            {
                if (!candidate.IsCompleted)
                {
                    continue;
                }

                if (candidate.Destination is RabbitMQQueue queue && queue.Name == queueName)
                {
                    endpoint = candidate;
                    return true;
                }
            }
        }

        if (TryGetResourceName(address, "exchange", out var exchangeName))
        {
            foreach (var candidate in DispatchEndpoints)
            {
                if (!candidate.IsCompleted)
                {
                    continue;
                }

                if (candidate.Destination is RabbitMQExchange exchange
                    && exchange.Name == exchangeName)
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
    public override bool ReportsQueueDeliveries => _topology.CanTellReceivingQueues();

    /// <inheritdoc />
    public override IReadOnlyList<Uri> GetReceivingQueues(Uri destination, MessageEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(envelope);

        string exchange;
        string routingKey;

        if (!_topology.TryParseAddress(destination, out var kind, out var name))
        {
            // An address without a host, such as 'queue:orders', names a resource of this transport.
            if (destination.Host.Length > 0
                || !RabbitMQDestinations.TryResolveExplicit(Schema, destination, out var resource))
            {
                return [];
            }

            kind = resource.Kind == RabbitMQDestinationKind.Queue ? 'q' : 'e';
            name = resource.Name;
        }

        if (kind is 'q')
        {
            exchange = string.Empty;
            routingKey = name;
        }
        else if (kind is 'e')
        {
            exchange = name;
            routingKey = destination.TryGetRoutingKey(out var addressRoutingKey)
                ? addressRoutingKey
                : RabbitMQDispatchEndpoint.GetRoutingKey(envelope) ?? string.Empty;
        }
        else
        {
            return [];
        }

        var headers = RabbitMQMessageEnvelopeFormatter.Format(envelope, TimeProvider.System, deliveryId: null).Headers;

        return
        [
            .. RabbitMQDeliveryRouting
                .GetQueues(_topology, exchange, routingKey, headers)
                .Select(queue => _topology.FindQueue(queue)?.Address)
                .OfType<Uri>()
        ];
    }

    /// <summary>
    /// Connects the consumer and dispatcher RabbitMQ connections before the transport's endpoints start.
    /// </summary>
    /// <remarks>
    /// While the broker cannot be reached, both connections keep retrying for up to the start timeout, two minutes
    /// by default, before the start fails. Refused credentials, refused virtual host access, and topology the broker
    /// rejects fail the start at once.
    /// </remarks>
    /// <param name="context">The configuration context for the current startup phase.</param>
    /// <param name="cancellationToken">A token to cancel the connection establishment.</param>
    protected override async ValueTask OnBeforeStartAsync(
        IMessagingConfigurationContext context,
        CancellationToken cancellationToken)
    {
        await Task
            .WhenAll(
                ConsumerManager.StartAsync(cancellationToken),
                Dispatcher.StartAsync(cancellationToken))
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Builds the RabbitMQ-specific transport configuration by invoking the user-supplied
    /// configuration delegate on a <see cref="RabbitMQMessagingTransportDescriptor"/>.
    /// </summary>
    /// <remarks>
    /// The descriptor collects endpoint definitions, topology declarations, middleware, and
    /// conventions, then produces a <see cref="MessagingTransportConfiguration"/> that the base
    /// class uses to wire up receive and dispatch pipelines.
    /// </remarks>
    /// <param name="context">The setup context providing access to the service provider and host configuration.</param>
    /// <returns>A <see cref="MessagingTransportConfiguration"/> containing all RabbitMQ endpoint and pipeline definitions.</returns>
    protected override MessagingTransportConfiguration CreateConfiguration(IMessagingSetupContext context)
    {
        var descriptor = new RabbitMQMessagingTransportDescriptor(context);

        _configure(descriptor);

        return descriptor.CreateConfiguration();
    }

    /// <summary>
    /// Creates a new <see cref="RabbitMQReceiveEndpoint"/> bound to this transport, which will
    /// consume messages from a RabbitMQ queue on the transport's consumer connection.
    /// </summary>
    /// <returns>A new, uninitialized <see cref="RabbitMQReceiveEndpoint"/> for this transport.</returns>
    protected override ReceiveEndpoint CreateReceiveEndpoint()
    {
        return new RabbitMQReceiveEndpoint(this);
    }

    /// <summary>
    /// Creates a new <see cref="RabbitMQDispatchEndpoint"/> bound to this transport, which will
    /// publish messages to RabbitMQ exchanges or queues on the transport's dispatcher connection.
    /// </summary>
    /// <returns>A new, uninitialized <see cref="RabbitMQDispatchEndpoint"/> for this transport.</returns>
    protected override DispatchEndpoint CreateDispatchEndpoint()
    {
        return new RabbitMQDispatchEndpoint(this);
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        List<Exception>? exceptions = null;

        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (ConsumerManager is not null)
        {
            try
            {
                await ConsumerManager.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                (exceptions ??= []).Add(ex);
            }
        }

        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (Dispatcher is not null)
        {
            try
            {
                await Dispatcher.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                (exceptions ??= []).Add(ex);
            }
        }

        if (exceptions is not null)
        {
            throw new AggregateException(exceptions);
        }
    }
}
