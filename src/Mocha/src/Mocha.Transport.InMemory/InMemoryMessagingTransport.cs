using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Features;
using Mocha.Middlewares;
using Mocha.Transport.InMemory.Scheduling;

namespace Mocha.Transport.InMemory;

/// <summary>
/// An in-memory messaging transport that routes messages through in-process topics and queues.
/// </summary>
/// <remarks>
/// Intended for development, testing, and single-process scenarios where no external broker is needed.
/// The topology (topics, queues, bindings) is built lazily during initialization and lives entirely
/// in the current application domain. Messages are never persisted to disk and are lost on process exit.
/// </remarks>
public sealed class InMemoryMessagingTransport : MessagingTransport
{
    private readonly Action<IInMemoryMessagingTransportDescriptor> _configure;

    /// <summary>
    /// Creates a new in-memory transport configured by the supplied delegate.
    /// </summary>
    /// <param name="configure">
    /// A delegate that receives an <see cref="IInMemoryMessagingTransportDescriptor"/> to declare
    /// endpoints, topology, middleware, and conventions for this transport.
    /// </param>
    public InMemoryMessagingTransport(Action<IInMemoryMessagingTransportDescriptor> configure)
    {
        _configure = configure;
    }

    private InMemoryMessagingTopology _topology = null!;
    private FaultTargets? _faultTargets;
    private InMemoryTransportScheduledMessageStore? _scheduledMessages;

    /// <inheritdoc />
    public override MessagingTopology Topology => _topology;

    public override bool ReportsQueueDeliveries => true;

    public override bool CanClearMessages => true;

    public override bool CanAddReceiveEndpoints => true;

    internal MessageDeliveryObservers? Observers { get; private set; }

    internal string Broker { get; } = $"in-memory:{Guid.NewGuid():D}";

    /// <summary>
    /// Builds the in-memory topology URI from the host's service name and creates the
    /// <see cref="InMemoryMessagingTopology"/> that holds all topics, queues, and bindings for
    /// this transport.
    /// </summary>
    /// <remarks>
    /// Called once during the messaging host initialization phase, after the base transport has
    /// been initialized. The topology address uses the transport schema and the service name as
    /// the host component, ensuring that endpoint addresses are scoped to this application.
    /// No network connections are established because all messaging is in-process.
    /// </remarks>
    /// <param name="context">The setup context providing access to the service provider and host configuration.</param>
    protected override void OnAfterInitialized(IMessagingSetupContext context)
    {
        var builder = new UriBuilder
        {
            Scheme = Schema,
            Host = context.Host.EffectiveServiceName,
            Path = "/"
        };
        _topology = new InMemoryMessagingTopology(this, builder.Uri);
        Observers = context.Services.GetService<MessageDeliveryObservers>();
        _scheduledMessages = context.Services
            .GetRequiredService<IRootServiceProviderAccessor>()
            .ServiceProvider
            .GetService<InMemoryTransportScheduledMessageStore>();

        var config = (InMemoryTransportConfiguration)Configuration;

        foreach (var topic in config.Topics)
        {
            _topology.AddTopic(topic);
        }

        foreach (var queue in config.Queues)
        {
            _topology.AddQueue(queue);
        }

        foreach (var binding in config.Bindings)
        {
            _topology.AddBinding(binding);
        }
    }

    /// <inheritdoc />
    public override TransportDescription Describe()
    {
        var receiveEndpoints = ReceiveEndpoints.Select(e => e.Describe()).ToList();

        var dispatchEndpoints = DispatchEndpoints.Select(e => e.Describe()).ToList();

        var entities = new List<TopologyEntityDescription>();
        var links = new List<TopologyLinkDescription>();

        foreach (var topic in _topology.Topics)
        {
            entities.Add(
                new TopologyEntityDescription(
                    MochaUrn.TopologyEntity(topic.Address?.ToString(), "topic", topic.Name),
                    "topic",
                    topic.Name,
                    topic.Address?.ToString(),
                    "inbound",
                    new Dictionary<string, object?> { ["origin"] = topic.Origin }));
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
                    new Dictionary<string, object?> { ["origin"] = queue.Origin }));
        }

        foreach (var binding in _topology.Bindings)
        {
            var source = binding.Source.Address?.ToString();
            var target = binding switch
            {
                InMemoryQueueBinding qb => qb.Destination.Address?.ToString(),
                InMemoryTopicBinding tb => tb.Destination.Address?.ToString(),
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
                    new Dictionary<string, object?> { ["origin"] = binding.Origin }));
        }

        var topology = new TopologyDescription(_topology.Address.ToString(), entities, links);

        return new TransportDescription(
            Urn,
            _topology.Address.ToString(),
            Name,
            Schema,
            GetType().Name,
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

                if (candidate.Destination is InMemoryQueue queue
                    && queue.Name == queueName)
                {
                    endpoint = candidate;
                    return true;
                }
            }
        }

        if (TryGetResourceName(address, "topic", out var topicName))
        {
            foreach (var candidate in DispatchEndpoints)
            {
                if (!candidate.IsCompleted)
                {
                    continue;
                }

                if (candidate.Destination is InMemoryTopic topic
                    && topic.Name == topicName)
                {
                    endpoint = candidate;
                    return true;
                }
            }
        }

        endpoint = null;
        return false;
    }

    /// <summary>
    /// Builds the in-memory transport configuration by invoking the user-supplied configuration
    /// delegate on an <see cref="InMemoryMessagingTransportDescriptor"/>.
    /// </summary>
    /// <remarks>
    /// The descriptor collects endpoint definitions, topology declarations, middleware, and
    /// conventions, then produces a <see cref="MessagingTransportConfiguration"/> that the base
    /// class uses to wire up receive and dispatch pipelines. No broker-specific settings are
    /// needed since all messaging happens in-process.
    /// </remarks>
    /// <param name="context">The setup context providing access to the service provider and host configuration.</param>
    /// <returns>A <see cref="MessagingTransportConfiguration"/> containing all in-memory endpoint and pipeline definitions.</returns>
    protected override MessagingTransportConfiguration CreateConfiguration(IMessagingSetupContext context)
    {
        var descriptor = new InMemoryMessagingTransportDescriptor(context);

        _configure(descriptor);

        return descriptor.CreateConfiguration();
    }

    /// <summary>
    /// Creates a new <see cref="InMemoryReceiveEndpoint"/> bound to this transport, which will
    /// receive messages from an in-memory queue without any network I/O.
    /// </summary>
    /// <returns>A new, uninitialized <see cref="InMemoryReceiveEndpoint"/> for this transport.</returns>
    protected override ReceiveEndpoint CreateReceiveEndpoint()
    {
        return new InMemoryReceiveEndpoint(this);
    }

    /// <summary>
    /// Creates a new <see cref="InMemoryDispatchEndpoint"/> bound to this transport, which will
    /// dispatch messages to in-memory topics or queues without any network I/O.
    /// </summary>
    /// <returns>A new, uninitialized <see cref="InMemoryDispatchEndpoint"/> for this transport.</returns>
    protected override DispatchEndpoint CreateDispatchEndpoint()
    {
        return new InMemoryDispatchEndpoint(this);
    }

    /// <inheritdoc />
    protected override ValueTask ProvisionEndpointAsync(
        ReceiveEndpoint endpoint,
        CancellationToken cancellationToken)
        => ValueTask.CompletedTask;

    /// <summary>
    /// Removes the bindings that were created for the endpoint and, when it runs, drops what is
    /// left in its queue. The queue and the topics stay.
    /// </summary>
    /// <inheritdoc />
    protected override ValueTask DeprovisionEndpointAsync(
        ReceiveEndpoint endpoint,
        CancellationToken cancellationToken)
    {
        _topology.RemoveRuntimeBindings(endpoint);

        // An endpoint that never started took nothing over, so what waits in its queue stays.
        if (endpoint is InMemoryReceiveEndpoint { IsStarted: true, Queue: { } queue })
        {
            // The items that a handler still holds are not waited for.
            _ = queue.DropQueuedItems(Observers);
        }

        return ValueTask.CompletedTask;
    }

    internal override string? UseDestinationQueue(
        OutboundRoute route,
        ReceiveEndpointConfiguration configuration)
    {
        var inMemoryConfiguration = (InMemoryReceiveEndpointConfiguration)configuration;

        if (route.Endpoint is InMemoryDispatchEndpoint { Queue: { } queue })
        {
            inMemoryConfiguration.QueueName = queue.Name;
        }

        return inMemoryConfiguration.QueueName;
    }

    internal override (ReceiveEndpoint Endpoint, string QueueName)? FindQueueReader(
        ReceiveEndpointConfiguration configuration)
    {
        // The queue has the name of the endpoint unless the configuration names one.
        var queueName =
            (configuration as InMemoryReceiveEndpointConfiguration)?.QueueName
            ?? configuration.Name;
        var reader = ReceiveEndpoints
            .OfType<InMemoryReceiveEndpoint>()
            .FirstOrDefault(e => e.Queue.Name == queueName);

        return reader is null ? null : (reader, reader.Queue.Name);
    }

    /// <summary>
    /// Removes the scheduled messages and every message from every queue of the topology of this
    /// transport, including the queues that it only sends to. The call also waits for the messages
    /// that were already taken from a queue or from the scheduled messages.
    /// </summary>
    /// <inheritdoc />
    public override async ValueTask ClearMessagesAsync(CancellationToken cancellationToken)
    {
        // The scheduled messages go first, because they are sent into the queues.
        if (_scheduledMessages is not null)
        {
            await _scheduledMessages
                .ClearAsync()
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        await _topology
            .DropQueuedItems(Observers)
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        // A message that was already taken can be copied to an error queue until it is disposed.
        await _topology
            .DropQueuedItems(Observers)
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public override ValueTask DisposeAsync()
    {
        // Disposal does not wait for the items that a consumer still holds.
        _ = _topology?.DropQueuedItems(Observers);
        return ValueTask.CompletedTask;
    }

    internal bool ReportsEnqueued(InMemoryQueue queue)
        => queue.HasReceiver || !IsFaultTarget(queue);

    private bool IsFaultTarget(InMemoryQueue queue)
    {
        var endpoints = ReceiveEndpoints;
        var targets = Volatile.Read(ref _faultTargets);

        if (targets is null || !ReferenceEquals(targets.Endpoints, endpoints))
        {
            targets = FaultTargets.Create(endpoints, out var isComplete);

            if (isComplete)
            {
                Volatile.Write(ref _faultTargets, targets);
            }
        }

        return targets.Queues.Contains(queue);
    }

    private sealed class FaultTargets(
        IReadOnlySet<ReceiveEndpoint> endpoints,
        HashSet<InMemoryQueue> queues)
    {
        public IReadOnlySet<ReceiveEndpoint> Endpoints => endpoints;

        public HashSet<InMemoryQueue> Queues => queues;

        public static FaultTargets Create(
            IReadOnlySet<ReceiveEndpoint> endpoints,
            out bool isComplete)
        {
            var queues = new HashSet<InMemoryQueue>();
            isComplete = true;

            foreach (var endpoint in endpoints)
            {
                isComplete &= endpoint.IsCompleted;
                Add(queues, endpoint.Features.Get<ReceiveFaultEndpointFeature>()?.Endpoint);
                Add(queues, endpoint.Features.Get<ReceiveSkippedEndpointFeature>()?.Endpoint);
            }

            return new FaultTargets(endpoints, queues);
        }

        private static void Add(HashSet<InMemoryQueue> queues, DispatchEndpoint? endpoint)
        {
            if (endpoint is InMemoryDispatchEndpoint { Queue: { } queue })
            {
                queues.Add(queue);
            }
        }
    }
}
