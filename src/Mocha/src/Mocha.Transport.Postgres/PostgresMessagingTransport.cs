using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mocha.Features;
using Mocha.Middlewares;
using Mocha.Transport.Postgres.Tasks;
using Npgsql;

namespace Mocha.Transport.Postgres;

/// <summary>
/// PostgreSQL implementation of <see cref="MessagingTransport"/> that manages connections, topology provisioning,
/// and the lifecycle of receive and dispatch endpoints backed by PostgreSQL tables and LISTEN/NOTIFY signaling.
/// </summary>
public sealed class PostgresMessagingTransport : MessagingTransport
{
    private static readonly TimeSpan s_unregisterTimeout = TimeSpan.FromSeconds(5);

    private readonly Action<IPostgresMessagingTransportDescriptor> _configure;
    private readonly PostgresBackgroundTaskScheduler _backgroundTasks = new();
    private IReadOnlyPostgresSchemaOptions _schemaOptions = null!;
    private bool _autoMigrate;
    private readonly ConcurrentDictionary<string, int> _receivers = new(StringComparer.Ordinal);
    private FaultTargets? _faultTargets;

    // Held while rows of added endpoints are written or deleted, and during a recovery, so that
    // a recovery does not create a row again that is being removed.
    private readonly SemaphoreSlim _provisioningLock = new(1, 1);

    /// <summary>
    /// Creates a new PostgreSQL transport with the specified configuration delegate.
    /// </summary>
    /// <param name="configure">A delegate that configures the transport descriptor with endpoints, topology, and connection settings.</param>
    public PostgresMessagingTransport(Action<IPostgresMessagingTransportDescriptor> configure)
    {
        _configure = configure;
    }

    private PostgresMessagingTopology _topology = null!;

    /// <inheritdoc />
    public override MessagingTopology Topology => _topology;

    public override bool ReportsQueueDeliveries => true;

    /// <inheritdoc />
    public override bool CanClearMessages => true;

    /// <inheritdoc />
    public override bool CanAddReceiveEndpoints => true;

    internal MessageDeliveryObservers? Observers { get; private set; }

    internal string Broker { get; private set; } = null!;

    internal TimeProvider TimeProvider { get; private set; } = null!;

    /// <summary>
    /// Gets the connection manager responsible for providing PostgreSQL connections.
    /// </summary>
    public PostgresConnectionManager ConnectionManager { get; private set; } = null!;

    /// <summary>
    /// Gets the notification listener that subscribes to PostgreSQL LISTEN/NOTIFY events.
    /// </summary>
    public PostgresNotificationListener NotificationListener { get; private set; } = null!;

    /// <summary>
    /// Gets the message store that handles database operations for storing and retrieving messages.
    /// </summary>
    public PostgresMessageStore MessageStore { get; private set; } = null!;

    /// <summary>
    /// Gets the consumer manager responsible for consumer lifecycle (registration, heartbeat, cleanup).
    /// </summary>
    public PostgresConsumerManager ConsumerManager { get; private set; } = null!;

    /// <summary>
    /// Resolves the PostgreSQL connection string from configuration, creates the connection manager,
    /// notification listener, and message store instances, and builds the topology.
    /// </summary>
    /// <param name="context">The setup context providing access to the service provider and host configuration.</param>
    protected override void OnAfterInitialized(IMessagingSetupContext context)
    {
        var configuration = (PostgresTransportConfiguration)Configuration;

        if (string.IsNullOrEmpty(configuration.ConnectionString))
        {
            throw new InvalidOperationException("PostgreSQL connection string is required");
        }

        _schemaOptions = configuration.SchemaOptions;
        _autoMigrate = configuration.AutoMigrate;
        Observers = context.Services.GetService<MessageDeliveryObservers>();

        var connectionManagerLogger = context.Services.GetRequiredService<ILogger<PostgresConnectionManager>>();
        ConnectionManager = new PostgresConnectionManager(
            configuration.ConnectionString,
            configuration.SchemaOptions,
            connectionManagerLogger);

        var listenerLogger = context.Services.GetRequiredService<ILogger<PostgresNotificationListener>>();
        NotificationListener = new PostgresNotificationListener(
            ConnectionManager,
            configuration.SchemaOptions,
            listenerLogger);

        Broker = CreateBroker(configuration.ConnectionString, configuration.SchemaOptions);
        TimeProvider = context.Services.GetTimeProvider();
        MessageStore = new PostgresMessageStore(ConnectionManager, configuration.SchemaOptions, TimeProvider);
        ConsumerManager = new PostgresConsumerManager(
            configuration.Name ?? PostgresTransportConfiguration.DefaultName,
            ConnectionManager,
            _schemaOptions);

        var builder = new UriBuilder
        {
            Scheme = Schema,
            Host = configuration.Host,
            Port = configuration.Port,
            Path = "/"
        };
        _topology = new PostgresMessagingTopology(
            this,
            builder.Uri,
            configuration.Defaults,
            configuration.AutoProvision ?? true);

        foreach (var topic in configuration.Topics)
        {
            _topology.AddTopic(topic);
        }

        foreach (var queue in configuration.Queues)
        {
            _topology.AddQueue(queue);
        }

        foreach (var subscription in configuration.Subscriptions)
        {
            _topology.AddSubscription(subscription);
        }
    }

    private static string CreateBroker(
        string connectionString,
        IReadOnlyPostgresSchemaOptions schemaOptions)
    {
        // Only these parts of the connection string are read, so no credential gets into the value.
        var connection = new NpgsqlConnectionStringBuilder(connectionString);

        return $"postgres://{connection.Host}:{connection.Port}/{connection.Database}"
            + $"?schema={schemaOptions.Schema}&prefix={schemaOptions.TablePrefix}";
    }

    /// <summary>
    /// Prepares the configured schema and topology and registers the consumer before
    /// the transport's endpoints begin processing messages.
    /// </summary>
    /// <param name="context">The configuration context for the current startup phase.</param>
    /// <param name="cancellationToken">A token to cancel the startup.</param>
    protected override async ValueTask OnBeforeStartAsync(
        IMessagingConfigurationContext context,
        CancellationToken cancellationToken)
    {
        if (_autoMigrate)
        {
            await ConnectionManager.EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        }

        await ConsumerManager.RegisterAsync(cancellationToken).ConfigureAwait(false);
        await NotificationListener.StartAsync(cancellationToken).ConfigureAwait(false);

        // Provision topology resources
        var autoProvision = _topology.AutoProvision;

        foreach (var topic in _topology.Topics)
        {
            if (topic.AutoProvision ?? autoProvision)
            {
                await topic
                    .ProvisionAsync(ConnectionManager, _schemaOptions, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        foreach (var queue in _topology.Queues)
        {
            if (queue.AutoProvision ?? autoProvision)
            {
                await queue
                    .ProvisionAsync(
                        ConnectionManager,
                        _schemaOptions,
                        GetQueueOwner(queue),
                        cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        foreach (var subscription in _topology.Subscriptions)
        {
            if (subscription.AutoProvision ?? autoProvision)
            {
                await subscription
                    .ProvisionAsync(ConnectionManager, _schemaOptions, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        var reporter = Observers is null
            ? null
            : new PostgresDroppedMessageReporter(this, Observers);

        // Register and start background tasks
        _backgroundTasks.Add(
            new ConsumerHeartbeatTask(
                ConsumerManager,
                ConnectionManager,
                _schemaOptions,
                context.Services.GetRequiredService<ILogger<ConsumerHeartbeatTask>>(),
                RecoverFromEvictionAsync));
        _backgroundTasks.Add(
            new ExpiredConsumerCleanupTask(
                ConsumerManager,
                ConnectionManager,
                _schemaOptions,
                context.Services.GetRequiredService<ILogger<ExpiredConsumerCleanupTask>>()));
        _backgroundTasks.Add(
            new OrphanedMessageCleanupTask(
                ConnectionManager,
                _schemaOptions,
                context.Services.GetRequiredService<ILogger<OrphanedMessageCleanupTask>>()));
        _backgroundTasks.Add(
            new QueueOverflowCleanupTask(
                ConnectionManager,
                _schemaOptions,
                context.Services.GetRequiredService<ILogger<QueueOverflowCleanupTask>>(),
                reporter));
        _backgroundTasks.Add(
            new QueueMonitoringTask(
                ConnectionManager,
                _schemaOptions,
                context.Services.GetRequiredService<ILogger<QueueMonitoringTask>>()));
        _backgroundTasks.Add(
            new TopicMonitoringTask(
                ConnectionManager,
                _schemaOptions,
                context.Services.GetRequiredService<ILogger<TopicMonitoringTask>>()));
        _backgroundTasks.Add(
            new MessageCleanupTask(
                ConnectionManager,
                _schemaOptions,
                context.Services.GetRequiredService<ILogger<MessageCleanupTask>>(),
                reporter));

        _backgroundTasks.Start();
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
                    MochaUrn.TopologyEntity(topic.Address.ToString(), "topic", topic.Name),
                    "topic",
                    topic.Name,
                    topic.Address.ToString(),
                    "inbound",
                    new Dictionary<string, object?>
                    {
                        ["autoProvision"] = topic.AutoProvision,
                        ["origin"] = topic.Origin
                    }));
        }

        foreach (var queue in _topology.Queues)
        {
            entities.Add(
                new TopologyEntityDescription(
                    MochaUrn.TopologyEntity(queue.Address.ToString(), "queue", queue.Name),
                    "queue",
                    queue.Name,
                    queue.Address.ToString(),
                    "outbound",
                    new Dictionary<string, object?>
                    {
                        ["autoDelete"] = queue.AutoDelete,
                        ["autoProvision"] = queue.AutoProvision,
                        ["origin"] = queue.Origin
                    }));
        }

        foreach (var subscription in _topology.Subscriptions)
        {
            links.Add(
                new TopologyLinkDescription(
                    MochaUrn.TopologyLink(
                        subscription.Address.ToString(),
                        "subscription",
                        subscription.Source.Address.ToString(),
                        subscription.Destination.Address.ToString()),
                    "subscription",
                    subscription.Address.ToString(),
                    subscription.Source.Address.ToString(),
                    subscription.Destination.Address.ToString(),
                    "forward",
                    new Dictionary<string, object?>
                    {
                        ["autoProvision"] = subscription.AutoProvision,
                        ["origin"] = subscription.Origin
                    }));
        }

        var topology = new TopologyDescription(_topology.Address.ToString(), entities, links);

        return new TransportDescription(
            Urn,
            _topology.Address.ToString(),
            Name,
            Schema,
            nameof(PostgresMessagingTransport),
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

                if (candidate.Destination is PostgresQueue queue && queue.Name == queueName)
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

                if (candidate.Destination is PostgresTopic topic && topic.Name == topicName)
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
    /// Removes every message from every queue of the topology of this transport, including the
    /// queues that it only sends to. The call also waits for the messages that the receive
    /// endpoints of this transport had already read.
    /// </summary>
    /// <inheritdoc />
    public override async ValueTask ClearMessagesAsync(CancellationToken cancellationToken)
    {
        var endpoints = ReceiveEndpoints.OfType<PostgresReceiveEndpoint>().ToArray();
        var held = 0;

        try
        {
            // A message that was read is also in memory, so no endpoint may have one.
            foreach (var endpoint in endpoints)
            {
                await endpoint.QueueGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                held++;
                await endpoint.WaitForRunningMessagesAsync(cancellationToken).ConfigureAwait(false);
            }

            var queueNames = _topology.Queues.Select(static queue => queue.Name).ToArray();
            var deleted = await MessageStore
                .DeleteQueueMessagesAsync(queueNames, cancellationToken)
                .ConfigureAwait(false);

            ReportDiscarded(deleted);
        }
        finally
        {
            for (var i = 0; i < held; i++)
            {
                endpoints[i].QueueGate.Release();
            }
        }
    }

    /// <summary>
    /// Builds the PostgreSQL-specific transport configuration by invoking the user-supplied
    /// configuration delegate on a <see cref="PostgresMessagingTransportDescriptor"/>.
    /// </summary>
    /// <param name="context">The setup context providing access to the service provider and host configuration.</param>
    /// <returns>A <see cref="MessagingTransportConfiguration"/> containing all PostgreSQL endpoint and pipeline definitions.</returns>
    protected override MessagingTransportConfiguration CreateConfiguration(IMessagingSetupContext context)
    {
        var descriptor = new PostgresMessagingTransportDescriptor(context);

        _configure(descriptor);

        return descriptor.CreateConfiguration();
    }

    /// <summary>
    /// Creates a new <see cref="PostgresReceiveEndpoint"/> bound to this transport.
    /// </summary>
    /// <returns>A new, uninitialized <see cref="PostgresReceiveEndpoint"/> for this transport.</returns>
    protected override ReceiveEndpoint CreateReceiveEndpoint()
    {
        return new PostgresReceiveEndpoint(this);
    }

    /// <summary>
    /// Creates a new <see cref="PostgresDispatchEndpoint"/> bound to this transport.
    /// </summary>
    /// <returns>A new, uninitialized <see cref="PostgresDispatchEndpoint"/> for this transport.</returns>
    protected override DispatchEndpoint CreateDispatchEndpoint()
    {
        return new PostgresDispatchEndpoint(this);
    }

    /// <summary>
    /// Inserts the rows that an endpoint added to the running bus needs, also when the transport
    /// does not auto-provision. An existing row is not changed.
    /// </summary>
    /// <inheritdoc />
    protected override async ValueTask ProvisionEndpointAsync(
        ReceiveEndpoint endpoint,
        CancellationToken cancellationToken)
    {
        await _provisioningLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await InsertRowsAsync(_topology.GetRuntimeResources(endpoint), cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _provisioningLock.Release();
        }
    }

    /// <summary>
    /// Deletes the rows that were inserted for the added endpoint and, when it runs, the messages
    /// of its queue. A row that existed before stays, and so do the topics.
    /// </summary>
    /// <inheritdoc />
    protected override async ValueTask DeprovisionEndpointAsync(
        ReceiveEndpoint endpoint,
        CancellationToken cancellationToken)
    {
        await _provisioningLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await DeleteRowsAsync(endpoint, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Also on failure, so that a recovery does not create the rows again.
            _topology.RemoveRuntimeEndpoint(endpoint);
            _provisioningLock.Release();
        }
    }

    internal override string? UseDestinationQueue(
        OutboundRoute route,
        ReceiveEndpointConfiguration configuration)
    {
        var postgresConfiguration = (PostgresReceiveEndpointConfiguration)configuration;

        if (route.Endpoint is PostgresDispatchEndpoint { Queue: { } queue })
        {
            postgresConfiguration.QueueName = queue.Name;
        }

        return postgresConfiguration.QueueName;
    }

    internal override (ReceiveEndpoint Endpoint, string QueueName)? FindQueueReader(
        ReceiveEndpointConfiguration configuration)
    {
        // The queue has the name of the endpoint unless the configuration names one.
        var queueName =
            (configuration as PostgresReceiveEndpointConfiguration)?.QueueName
            ?? configuration.Name;
        var reader = ReceiveEndpoints
            .OfType<PostgresReceiveEndpoint>()
            .FirstOrDefault(e => e.Queue.Name == queueName);

        return reader is null ? null : (reader, reader.Queue.Name);
    }

    private async Task InsertRowsAsync(
        PostgresRuntimeResource[] resources,
        CancellationToken cancellationToken)
    {
        if (resources.Length == 0)
        {
            return;
        }

        // The order is the same on every host, so that two hosts cannot deadlock.
        var queues = resources
            .Where(static r => r.Entry is PostgresQueue)
            .OrderBy(static r => ((PostgresQueue)r.Entry).Name, StringComparer.Ordinal)
            .ToArray();
        var subscriptions = resources
            .Where(static r => r.Entry is PostgresSubscription)
            .OrderBy(
                static r => ((PostgresSubscription)r.Entry).Source.Name,
                StringComparer.Ordinal)
            .ThenBy(
                static r => ((PostgresSubscription)r.Entry).Destination.Name,
                StringComparer.Ordinal)
            .ToArray();
        var topics = subscriptions
            .Select(static r => ((PostgresSubscription)r.Entry).Source)
            .Distinct();
        var inserted = new List<(PostgresRuntimeResource Resource, long RowId)>();

        var connection = await ConnectionManager
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var connectionDisposal = connection.ConfigureAwait(false);
        var transaction = await connection
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var transactionDisposal = transaction.ConfigureAwait(false);

        foreach (var topic in topics)
        {
            await topic
                .TryInsertAsync(connection, _schemaOptions, cancellationToken)
                .ConfigureAwait(false);
        }

        foreach (var resource in queues)
        {
            var queue = (PostgresQueue)resource.Entry;
            Guid? owner = queue.AutoDelete == true ? ConsumerManager.ConsumerId : null;

            if (await queue
                    .TryInsertAsync(connection, _schemaOptions, owner, cancellationToken)
                    .ConfigureAwait(false) is { } rowId)
            {
                inserted.Add((resource, rowId));
            }
        }

        foreach (var resource in subscriptions)
        {
            var subscription = (PostgresSubscription)resource.Entry;

            if (await subscription
                    .TryInsertAsync(connection, _schemaOptions, cancellationToken)
                    .ConfigureAwait(false) is { } rowId)
            {
                inserted.Add((resource, rowId));
            }
        }

        // A commit that is cancelled can have written the rows, which would then stay.
        await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);

        foreach (var (resource, rowId) in inserted)
        {
            resource.RowId = rowId;
        }
    }

    private async Task DeleteRowsAsync(
        ReceiveEndpoint endpoint,
        CancellationToken cancellationToken)
    {
        var unused = _topology
            .GetRuntimeResources(endpoint)
            .Where(static r => r.Endpoints.Count == 1 && r.RowId is not null)
            .ToArray();
        var subscriptionIds = unused
            .Where(static r => r.Entry is PostgresSubscription)
            .Select(static r => r.RowId!.Value)
            .ToArray();
        var queueIds = unused
            .Where(static r => r.Entry is PostgresQueue)
            .Select(static r => r.RowId!.Value)
            .ToArray();

        var connection = await ConnectionManager
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var connectionDisposal = connection.ConfigureAwait(false);

        // The subscriptions go first, so that a later publish does not reach the queue.
        await PostgresSubscription
            .DeleteRowsAsync(connection, _schemaOptions, subscriptionIds, cancellationToken)
            .ConfigureAwait(false);

        // An endpoint that never started took nothing over, so what waits in its queue stays.
        if (endpoint is PostgresReceiveEndpoint { IsStarted: true, Queue: { } queue })
        {
            // Deleting the row of the queue would remove the messages without reporting them.
            var deleted = await MessageStore
                .DeleteQueueMessagesAsync([queue.Name], cancellationToken)
                .ConfigureAwait(false);

            ReportDiscarded(deleted);
        }

        await PostgresQueue
            .DeleteRowsAsync(connection, _schemaOptions, queueIds, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Recovers from consumer eviction by re-registering the consumer, re-provisioning
    /// all queues (idempotent via ON CONFLICT DO UPDATE), and re-provisioning all
    /// subscriptions (CASCADE-deleted temp queue subs need to be restored). What added endpoints
    /// brought is inserted where it is missing.
    /// </summary>
    internal async Task RecoverFromEvictionAsync(CancellationToken cancellationToken)
    {
        await _provisioningLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var queues = _topology.Queues;
            var subscriptions = _topology.Subscriptions;
            var added = _topology.GetResourcesOfAddedEndpoints();
            var addedEntries = added.Select(static r => r.Entry).ToHashSet();
            var autoProvision = _topology.AutoProvision;

            await ConsumerManager.RegisterAsync(cancellationToken).ConfigureAwait(false);

            foreach (var queue in queues)
            {
                if (!addedEntries.Contains(queue) && (queue.AutoProvision ?? autoProvision))
                {
                    await queue
                        .ProvisionAsync(
                            ConnectionManager,
                            _schemaOptions,
                            GetQueueOwner(queue),
                            cancellationToken)
                        .ConfigureAwait(false);
                }
            }

            foreach (var subscription in subscriptions)
            {
                if (!addedEntries.Contains(subscription)
                    && (subscription.AutoProvision ?? autoProvision))
                {
                    await subscription
                        .ProvisionAsync(ConnectionManager, _schemaOptions, cancellationToken)
                        .ConfigureAwait(false);
                }
            }

            await InsertRowsAsync(added, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _provisioningLock.Release();
        }
    }

    internal Uri GetQueueAddress(string queueName)
        => PostgresQueue.CreateAddress(_topology.Address, queueName);

    internal void AddReceiver(string queueName)
        => _receivers.AddOrUpdate(queueName, 1, static (_, count) => count + 1);

    internal void RemoveReceiver(string queueName)
        => _receivers.AddOrUpdate(queueName, 0, static (_, count) => Math.Max(0, count - 1));

    internal void ReportEnqueued(
        IReadOnlyList<PostgresMessageCopy> copies,
        MessageEnvelope envelope,
        string? token)
    {
        if (Observers is not { } observers)
        {
            return;
        }

        foreach (var copy in copies)
        {
            if (ReportsEnqueued(copy.QueueName))
            {
                observers.Report(
                    new(
                        MessageDeliveryKind.Enqueued,
                        Envelope: envelope,
                        Token: token,
                        Address: GetQueueAddress(copy.QueueName))
                    {
                        DeliveryId = copy.TransportMessageId.ToString("D"),
                        Broker = Broker
                    });
            }
        }
    }

    private void ReportDiscarded(IReadOnlyList<PostgresMessageCopy> copies)
    {
        if (Observers is not { } observers)
        {
            return;
        }

        foreach (var copy in copies)
        {
            observers.Report(
                new(MessageDeliveryKind.Discarded, Address: GetQueueAddress(copy.QueueName))
                {
                    DeliveryId = copy.TransportMessageId.ToString("D"),
                    Broker = Broker
                });
        }
    }

    internal bool ReportsEnqueued(string queueName)
        => (_receivers.TryGetValue(queueName, out var count) && count > 0)
            || !IsFaultTarget(queueName);

    private bool IsFaultTarget(string queueName)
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

        return targets.Queues.Contains(queueName);
    }

    private PostgresConsumerManager? GetQueueOwner(PostgresQueue queue)
    {
        if (RuntimeMode != MessagingRuntimeMode.DispatchOnly)
        {
            return ConsumerManager;
        }

        // Provisioning an auto-delete queue with an owner replaces its current owner, and the queue is
        // deleted with its messages when the owner unregisters. A dispatch-only host does not consume the
        // application queues, so it must not take them from the hosts that do. It owns only its reply queues.
        foreach (var endpoint in ReceiveEndpoints)
        {
            if (endpoint is PostgresReceiveEndpoint { Kind: ReceiveEndpointKind.Reply } replyEndpoint
                && replyEndpoint.Queue == queue)
            {
                return ConsumerManager;
            }
        }

        return null;
    }

    /// <inheritdoc />
    protected override async ValueTask OnAfterStopAsync(CancellationToken cancellationToken)
    {
        await _backgroundTasks.DisposeAsync().ConfigureAwait(false);

        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (ConsumerManager is not null)
        {
            try
            {
                // Unregistering is cleanup, so it does not observe the stop token.
                using var timeout = new CancellationTokenSource(s_unregisterTimeout);
                await ConsumerManager.UnregisterAsync(timeout.Token).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort unregistration during shutdown
            }
        }
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        await _backgroundTasks.DisposeAsync().ConfigureAwait(false);

        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (NotificationListener is not null)
        {
            await NotificationListener.DisposeAsync().ConfigureAwait(false);
        }

        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (ConnectionManager is not null)
        {
            await ConnectionManager.DisposeAsync().ConfigureAwait(false);
        }
    }

    private sealed class FaultTargets(
        IReadOnlySet<ReceiveEndpoint> endpoints,
        HashSet<string> queues)
    {
        public IReadOnlySet<ReceiveEndpoint> Endpoints => endpoints;

        public HashSet<string> Queues => queues;

        public static FaultTargets Create(
            IReadOnlySet<ReceiveEndpoint> endpoints,
            out bool isComplete)
        {
            var queues = new HashSet<string>(StringComparer.Ordinal);
            isComplete = true;

            foreach (var endpoint in endpoints)
            {
                isComplete &= endpoint.IsCompleted;
                Add(queues, endpoint.Features.Get<ReceiveFaultEndpointFeature>()?.Endpoint);
                Add(queues, endpoint.Features.Get<ReceiveSkippedEndpointFeature>()?.Endpoint);
            }

            return new FaultTargets(endpoints, queues);
        }

        private static void Add(HashSet<string> queues, DispatchEndpoint? endpoint)
        {
            if (endpoint is PostgresDispatchEndpoint { Queue: { } queue })
            {
                queues.Add(queue.Name);
            }
        }
    }
}
