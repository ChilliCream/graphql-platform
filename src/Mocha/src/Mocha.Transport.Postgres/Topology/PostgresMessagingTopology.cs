using System.Collections.Immutable;

namespace Mocha.Transport.Postgres;

/// <summary>
/// Manages the PostgreSQL messaging topology including topics, queues, and subscriptions.
/// Thread-safe for concurrent access during endpoint discovery and provisioning.
/// </summary>
public sealed class PostgresMessagingTopology(
    PostgresMessagingTransport transport,
    Uri address,
    PostgresBusDefaults defaults,
    bool autoProvision)
    : MessagingTopology<PostgresMessagingTransport>(transport, address)
{
    private readonly Lock _lock = new();
    // Immutable, because a consumer is added and removed while the topology is read.
    private ImmutableArray<PostgresTopic> _topics = [];
    private ImmutableArray<PostgresQueue> _queues = [];
    private ImmutableArray<PostgresSubscription> _subscriptions = [];

    // The queues and subscriptions that the endpoints added to the running bus need.
    private readonly Dictionary<TopologyResource, PostgresRuntimeResource> _runtimeResources = [];

    /// <summary>
    /// Gets a value indicating whether topology resources should be auto-provisioned by default.
    /// Individual resources may override this setting via their own <c>AutoProvision</c> property.
    /// </summary>
    public bool AutoProvision => autoProvision;

    /// <summary>
    /// Gets all topics in this topology.
    /// </summary>
    public IReadOnlyList<PostgresTopic> Topics => _topics;

    /// <summary>
    /// Gets all queues in this topology.
    /// </summary>
    public IReadOnlyList<PostgresQueue> Queues => _queues;

    /// <summary>
    /// Gets all subscriptions in this topology.
    /// </summary>
    public IReadOnlyList<PostgresSubscription> Subscriptions => _subscriptions;

    /// <summary>
    /// Gets the bus-level defaults applied to all auto-provisioned queues and topics.
    /// </summary>
    public PostgresBusDefaults Defaults => defaults;

    public PostgresTopic GetOrAddTopic(
        string name,
        Func<string, PostgresTopicConfiguration> factory)
    {
        lock (_lock)
        {
            var topic = _topics.FirstOrDefault(t => t.Name == name);
            if (topic is not null)
            {
                return topic;
            }

            var configuration = factory(name);
            configuration.Name = name;
            return CreateTopic(configuration);
        }
    }

    /// <summary>
    /// Adds a topic to the topology or returns the existing topic with the same name.
    /// </summary>
    /// <param name="configuration">The topic configuration specifying name and provisioning settings.</param>
    /// <returns>The created or updated topic resource.</returns>
    public PostgresTopic AddTopic(PostgresTopicConfiguration configuration)
    {
        lock (_lock)
        {
            var topic = _topics.FirstOrDefault(t => t.Name == configuration.Name);
            if (topic is not null)
            {
                return topic;
            }

            return CreateTopic(configuration);
        }
    }

    private PostgresTopic CreateTopic(PostgresTopicConfiguration configuration)
    {
        var topic = new PostgresTopic();

        configuration.Topology = this;
        defaults.Topic.ApplyTo(configuration);
        topic.Initialize(configuration);

        _topics = _topics.Add(topic);

        topic.Complete();

        return topic;
    }

    public PostgresQueue GetOrAddQueue(
        string name,
        Func<string, PostgresQueueConfiguration> factory)
    {
        lock (_lock)
        {
            var queue = _queues.FirstOrDefault(q => q.Name == name);
            if (queue is not null)
            {
                return queue;
            }

            var configuration = factory(name);
            configuration.Name = name;
            return CreateQueue(configuration);
        }
    }

    /// <summary>
    /// Gets or adds the queue of a receive endpoint. For an endpoint that is added to the running
    /// bus, it also records that the endpoint needs the queue.
    /// </summary>
    internal PostgresQueue GetOrAddQueue(
        string name,
        Func<string, PostgresQueueConfiguration> factory,
        ReceiveEndpoint? runtimeEndpoint)
    {
        lock (_lock)
        {
            var isNew = !_queues.Any(q => q.Name == name);
            var queue = GetOrAddQueue(name, factory);

            if (runtimeEndpoint is not null)
            {
                Use(queue, runtimeEndpoint, isNew);
            }

            return queue;
        }
    }

    /// <summary>
    /// Adds a queue to the topology or returns the existing queue with the same name.
    /// </summary>
    /// <param name="configuration">The queue configuration specifying name, auto-delete, and provisioning settings.</param>
    /// <returns>The created or updated queue resource.</returns>
    public PostgresQueue AddQueue(PostgresQueueConfiguration configuration)
    {
        lock (_lock)
        {
            var queue = _queues.FirstOrDefault(q => q.Name == configuration.Name);
            if (queue is not null)
            {
                return queue;
            }

            return CreateQueue(configuration);
        }
    }

    private PostgresQueue CreateQueue(PostgresQueueConfiguration configuration)
    {
        configuration.Topology = this;
        defaults.Queue.ApplyTo(configuration);

        var queue = new PostgresQueue();
        queue.Initialize(configuration);

        _queues = _queues.Add(queue);

        queue.Complete();

        return queue;
    }

    /// <summary>
    /// Adds a new subscription to the topology, connecting a source topic to a destination queue.
    /// </summary>
    /// <param name="configuration">The subscription configuration specifying source topic and destination queue.</param>
    /// <returns>The created and initialized subscription resource.</returns>
    /// <exception cref="InvalidOperationException">Thrown if the source topic or destination queue is not found in the topology.</exception>
    public PostgresSubscription AddSubscription(PostgresSubscriptionConfiguration configuration)
    {
        lock (_lock)
        {
            var source = _topics.FirstOrDefault(t => t.Name == configuration.Source) ??
                throw new InvalidOperationException($"Topic '{configuration.Source}' not found in topology");

            var destination = _queues.FirstOrDefault(q => q.Name == configuration.Destination) ??
                throw new InvalidOperationException($"Queue '{configuration.Destination}' not found in topology");

            if (_subscriptions.Any(s =>
                    s.Source.Name == configuration.Source && s.Destination.Name == configuration.Destination))
            {
                throw new InvalidOperationException(
                    $"Subscription from topic '{configuration.Source}' to queue '{configuration.Destination}' already exists");
            }

            configuration.Topology = this;

            var subscription = new PostgresSubscription();
            subscription.Initialize(configuration);
            subscription.SetSource(source);
            subscription.SetDestination(destination);

            source.AddSubscription(subscription);
            destination.AddSubscription(subscription);
            _subscriptions = _subscriptions.Add(subscription);

            subscription.Complete();

            return subscription;
        }
    }

    /// <summary>
    /// Adds the subscription unless it exists. For an endpoint that is added to the running bus,
    /// it also records that the endpoint needs the subscription.
    /// </summary>
    internal void EnsureSubscription(
        string source,
        string destination,
        ReceiveEndpoint? runtimeEndpoint)
    {
        lock (_lock)
        {
            var existing = _subscriptions.FirstOrDefault(s =>
                s.Source.Name == source && s.Destination.Name == destination);
            var subscription = existing
                ?? AddSubscription(
                    new PostgresSubscriptionConfiguration
                    {
                        Source = source,
                        Destination = destination
                    });

            if (runtimeEndpoint is not null)
            {
                Use(subscription, runtimeEndpoint, existing is null);
            }
        }
    }

    /// <summary>
    /// Records that an endpoint that is added to the running bus needs every subscription of its
    /// queue, also one that the bus did not derive from the routes of the endpoint.
    /// </summary>
    internal void UseSubscriptions(PostgresQueue queue, ReceiveEndpoint runtimeEndpoint)
    {
        lock (_lock)
        {
            foreach (var subscription in queue.Subscriptions)
            {
                Use(subscription, runtimeEndpoint, isNewEntry: false);
            }
        }
    }

    /// <summary>
    /// Gets what an added endpoint needs.
    /// </summary>
    internal PostgresRuntimeResource[] GetRuntimeResources(ReceiveEndpoint endpoint)
    {
        lock (_lock)
        {
            return [.. _runtimeResources.Values.Where(r => r.Endpoints.Contains(endpoint))];
        }
    }

    /// <summary>
    /// Gets what the added endpoints brought to the bus, as an entry of this topology or as a row
    /// in the database.
    /// </summary>
    internal PostgresRuntimeResource[] GetResourcesOfAddedEndpoints()
    {
        lock (_lock)
        {
            return [.. _runtimeResources.Values.Where(r => r.IsNewEntry || r.RowId is not null)];
        }
    }

    /// <summary>
    /// Forgets an added endpoint, and removes the entries that the adds created and that no other
    /// added endpoint needs.
    /// </summary>
    internal void RemoveRuntimeEndpoint(ReceiveEndpoint endpoint)
    {
        lock (_lock)
        {
            foreach (var resource in _runtimeResources.Values.ToArray())
            {
                if (!resource.Endpoints.Remove(endpoint) || resource.Endpoints.Count > 0)
                {
                    continue;
                }

                _runtimeResources.Remove(resource.Entry);

                if (!resource.IsNewEntry)
                {
                    continue;
                }

                switch (resource.Entry)
                {
                    case PostgresQueue queue:
                        _queues = _queues.Remove(queue);
                        break;

                    case PostgresSubscription subscription:
                        _subscriptions = _subscriptions.Remove(subscription);
                        subscription.Source.RemoveSubscription(subscription);
                        subscription.Destination.RemoveSubscription(subscription);
                        break;
                }
            }
        }
    }

    private void Use(TopologyResource entry, ReceiveEndpoint endpoint, bool isNewEntry)
    {
        if (!_runtimeResources.TryGetValue(entry, out var resource))
        {
            resource = new PostgresRuntimeResource(entry, isNewEntry);
            _runtimeResources.Add(entry, resource);
        }

        resource.Endpoints.Add(endpoint);
    }
}

/// <summary>
/// A queue or subscription that endpoints added to the running bus need.
/// </summary>
internal sealed class PostgresRuntimeResource(TopologyResource entry, bool isNewEntry)
{
    public TopologyResource Entry => entry;

    /// <summary>
    /// Gets a value indicating whether an add created the entry of the topology.
    /// </summary>
    public bool IsNewEntry => isNewEntry;

    public HashSet<ReceiveEndpoint> Endpoints { get; } = [];

    /// <summary>
    /// Gets or sets the id of the row that this host inserted for an added endpoint, or
    /// <c>null</c> when the host inserted none.
    /// </summary>
    public long? RowId { get; set; }
}
