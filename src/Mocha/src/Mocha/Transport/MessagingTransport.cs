using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Primitives;
using Mocha.Middlewares;

namespace Mocha;

/// <summary>
/// Base class for all messaging transports, managing the lifecycle of receive and dispatch endpoints,
/// topology, and connection to the underlying messaging infrastructure (e.g., RabbitMQ, in-memory).
/// </summary>
public abstract partial class MessagingTransport : IAsyncDisposable, IFeatureProvider
{
    /// <summary>
    /// The human-readable name of this transport instance, typically set during configuration.
    /// </summary>
    public string Name { get; set; } = null!;

    /// <summary>
    /// The URI scheme (e.g., "rabbitmq", "memory") used to match addresses to this transport.
    /// </summary>
    public string Schema { get; protected set; } = null!;

    /// <summary>
    /// Gets the stable URN identity of this transport.
    /// </summary>
    public string Urn { get; private set; } = null!;

    /// <summary>
    /// Read-only transport-level options such as concurrency limits and prefetch settings.
    /// </summary>
    public IReadOnlyTransportOptions Options { get; private set; } = null!;

    private ImmutableHashSet<ReceiveEndpoint> _receiveEndpoints = [];
    private ImmutableHashSet<DispatchEndpoint> _dispatchEndpoints = [];
    private readonly ChangeTokenSource _changeTokens = new();

    /// <summary>
    /// The set of receive endpoints registered on this transport, each consuming messages from a source.
    /// </summary>
    public IReadOnlySet<ReceiveEndpoint> ReceiveEndpoints => _receiveEndpoints;

    /// <summary>
    /// The set of dispatch endpoints registered on this transport, each sending messages to a destination.
    /// </summary>
    public IReadOnlySet<DispatchEndpoint> DispatchEndpoints => _dispatchEndpoints;

    /// <summary>
    /// The receive endpoint used to accept reply messages for request/response flows, or
    /// <see langword="null"/> if the transport does not support replies.
    /// </summary>
    public ReceiveEndpoint? ReplyReceiveEndpoint { get; protected internal set; }

    /// <summary>
    /// The dispatch endpoint used to send reply messages back to requestors, or
    /// <see langword="null"/> if the transport does not support replies.
    /// </summary>
    public DispatchEndpoint? ReplyDispatchEndpoint { get; protected internal set; }

    private IFeatureCollection? _features;

    /// <summary>
    /// The feature collection for this transport, providing access to transport-scoped features.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown if accessed before the transport is initialized.</exception>
    public IFeatureCollection Features => _features ?? throw ThrowHelper.FeaturesNotInitialized();

    /// <summary>
    /// The messaging topology that describes the transport's addressing structure (exchanges, queues, topics).
    /// </summary>
    public abstract MessagingTopology Topology { get; }

    /// <summary>
    /// Naming conventions used to derive endpoint, queue, and exchange names from message types and consumers.
    /// </summary>
    public IBusNamingConventions Naming { get; protected set; } = null!;

    /// <summary>
    /// The configuration object that was used to initialize this transport, containing middleware pipelines,
    /// endpoint definitions, and transport-specific settings.
    /// </summary>
    protected internal MessagingTransportConfiguration Configuration { get; protected set; } = null!;

    /// <summary>
    /// Gets the bind mode that determines whether this transport derives missing
    /// endpoints and routes from conventions or requires them to be configured explicitly.
    /// When <see cref="MessagingBindMode.Implicit"/>, convention-based discovery and binds are enabled.
    /// When <see cref="MessagingBindMode.Explicit"/>, discovery and convention binds are suppressed by default.
    /// </summary>
    public MessagingBindMode BindMode { get; private set; } = MessagingBindMode.Implicit;

    /// <summary>
    /// Gets a value indicating whether this transport is the designated default for routing when
    /// multiple transports are registered and no explicit transport is specified for a message type.
    /// </summary>
    public bool IsDefaultTransport { get; private set; }

    public virtual bool ReportsQueueDeliveries => false;

    /// <summary>
    /// Gets the queues of the topology of this transport that get a copy of a message sent to the
    /// destination. The list is empty for a transport that reports each copy itself.
    /// </summary>
    /// <param name="destination">The address the message is sent to.</param>
    /// <param name="envelope">The envelope of the message.</param>
    public virtual IReadOnlyList<Uri> GetReceivingQueues(Uri destination, MessageEnvelope envelope)
        => [];

    /// <summary>
    /// Gets a value indicating whether <see cref="ClearMessagesAsync"/> of this transport empties
    /// its queues.
    /// </summary>
    public virtual bool CanClearMessages => false;

    /// <summary>
    /// Gets a value indicating whether a receive endpoint can be added to this transport while the
    /// bus is running.
    /// </summary>
    public virtual bool CanAddReceiveEndpoints => false;

    /// <summary>
    /// The convention registry scoped to this transport, applied during routing and endpoint configuration.
    /// </summary>
    public IConventionRegistry Conventions { get; protected set; } = null!;

    /// <summary>
    /// The routing strategy that resolves the transport's message routes and addresses into receive
    /// and dispatch endpoint configurations and discovers the endpoints the transport exposes.
    /// </summary>
    public RoutingStrategy Routing { get; private set; } = null!;

    /// <summary>
    /// Produces a structural description of this transport including its endpoints, topology entities,
    /// and inbound/outbound resource bindings, suitable for visualization or diagnostics.
    /// </summary>
    /// <returns>A <see cref="TransportDescription"/> capturing the current transport topology and endpoint state.</returns>
    public virtual TransportDescription Describe()
    {
        var receiveEndpoints = ReceiveEndpoints.Select(e => e.Describe()).ToList();

        var dispatchEndpoints = DispatchEndpoints.Select(e => e.Describe()).ToList();

        var entities = new List<TopologyEntityDescription>();
        var outboundResources = new HashSet<TopologyResource>();
        var inboundResources = new HashSet<TopologyResource>();

        foreach (var endpoint in ReceiveEndpoints)
        {
            // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
            if (endpoint.Source is not null)
            {
                outboundResources.Add(endpoint.Source);
            }
        }

        foreach (var endpoint in DispatchEndpoints)
        {
            // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
            if (endpoint.Destination is not null)
            {
                inboundResources.Add(endpoint.Destination);
            }
        }

        foreach (var resource in outboundResources)
        {
            var address = resource.Address.ToString();
            entities.Add(
                new TopologyEntityDescription(
                    MochaUrn.TopologyEntity(address, resource.GetType().Name.ToLowerInvariant(), null),
                    resource.GetType().Name.ToLowerInvariant(),
                    null,
                    address,
                    "outbound",
                    null));
        }

        foreach (var resource in inboundResources)
        {
            if (outboundResources.Contains(resource))
            {
                continue;
            }

            var address = resource.Address.ToString();
            entities.Add(
                new TopologyEntityDescription(
                    MochaUrn.TopologyEntity(address, resource.GetType().Name.ToLowerInvariant(), null),
                    resource.GetType().Name.ToLowerInvariant(),
                    null,
                    address,
                    "inbound",
                    null));
        }

        var topology = new TopologyDescription(Topology.Address.ToString(), entities, []);

        return new TransportDescription(
            Urn,
            Topology.Address.ToString(),
            Name,
            Schema,
            GetType().Name,
            receiveEndpoints,
            dispatchEndpoints,
            topology);
    }

    /// <summary>
    /// Gets a change token that fires when the transport topology may have changed.
    /// </summary>
    public virtual IChangeToken GetChangeToken() => _changeTokens.Current;

    /// <summary>
    /// Attempts to retrieve an existing dispatch endpoint for the specified address.
    /// </summary>
    /// <param name="address">The destination URI to look up.</param>
    /// <param name="endpoint">
    /// When this method returns <see langword="true"/>, contains the dispatch endpoint for
    /// <paramref name="address"/>; otherwise <see langword="null"/>.
    /// </param>
    /// <returns><see langword="true"/> if a dispatch endpoint exists for the address; otherwise <see langword="false"/>.</returns>
    public abstract bool TryGetDispatchEndpoint(Uri address, [NotNullWhen(true)] out DispatchEndpoint? endpoint);

    /// <summary>
    /// Indicates whether this transport has been started and runs the receive endpoints that its
    /// <see cref="RuntimeMode"/> requires.
    /// </summary>
    public bool IsStarted { get; private set; }

    /// <summary>
    /// Gets the runtime mode of this transport: the mode of its <see cref="Options"/>, or the mode of the
    /// message bus when the transport sets none.
    /// </summary>
    public MessagingRuntimeMode RuntimeMode { get; private set; }

    /// <summary>
    /// Starts the transport by invoking pre-start hooks and starting the reply endpoints, then all other
    /// receive endpoints unless <see cref="RuntimeMode"/> is <see cref="MessagingRuntimeMode.DispatchOnly"/>.
    /// When a pre-start hook or an endpoint fails, the transport is stopped again without
    /// waiting for running handlers, and the failure is rethrown.
    /// </summary>
    /// <param name="context">The runtime context providing access to services and configuration.</param>
    /// <param name="cancellationToken">A token to cancel the startup sequence.</param>
    /// <exception cref="InvalidOperationException">Thrown if the transport is already started or not initialized.</exception>
    public async ValueTask StartAsync(IMessagingRuntimeContext context, CancellationToken cancellationToken)
    {
        AssertInitialized();
        if (IsStarted)
        {
            throw ThrowHelper.TransportAlreadyStarted();
        }

        try
        {
            await OnBeforeStartAsync(context, cancellationToken).ConfigureAwait(false);

            foreach (var endpoint in ReceiveEndpoints)
            {
                if (endpoint.Kind == ReceiveEndpointKind.Reply)
                {
                    await endpoint.StartAsync(context, cancellationToken).ConfigureAwait(false);
                }
            }

            if (RuntimeMode == MessagingRuntimeMode.DispatchAndReceive)
            {
                foreach (var endpoint in ReceiveEndpoints)
                {
                    if (endpoint.Kind != ReceiveEndpointKind.Reply)
                    {
                        await endpoint.StartAsync(context, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }
        catch
        {
            // A failure while stopping is dropped, so that the caller sees why the start failed.
            await StopCoreAsync(context, new CancellationToken(canceled: true))
                .ConfigureAwait(false);
            throw;
        }

        IsStarted = true;
    }

    /// <summary>
    /// Stops application endpoints concurrently, then reply endpoints, between the pre-stop and post-stop hooks.
    /// All steps are attempted; the first failure is rethrown and the transport stays started.
    /// </summary>
    /// <param name="context">The runtime context providing access to services and configuration.</param>
    /// <param name="cancellationToken">A token to cancel the shutdown sequence.</param>
    /// <exception cref="InvalidOperationException">Thrown if the transport is not currently started.</exception>
    public async ValueTask StopAsync(IMessagingRuntimeContext context, CancellationToken cancellationToken)
    {
        if (!IsStarted)
        {
            throw ThrowHelper.TransportNotStarted();
        }

        var failure = await StopCoreAsync(context, cancellationToken).ConfigureAwait(false);
        failure?.Throw();

        IsStarted = false;
    }

    private async ValueTask<ExceptionDispatchInfo?> StopCoreAsync(
        IMessagingRuntimeContext context,
        CancellationToken cancellationToken)
    {
        ExceptionDispatchInfo? failure = null;

        try
        {
            await OnBeforeStopAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            failure = ExceptionDispatchInfo.Capture(ex);
        }

        await Task
            .WhenAll(
                ReceiveEndpoints
                    .Where(static endpoint => endpoint.Kind != ReceiveEndpointKind.Reply)
                    .Select(StopEndpointAsync))
            .ConfigureAwait(false);

        await Task
            .WhenAll(
                ReceiveEndpoints
                    .Where(static endpoint => endpoint.Kind == ReceiveEndpointKind.Reply)
                    .Select(StopEndpointAsync))
            .ConfigureAwait(false);

        try
        {
            await OnAfterStopAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            failure ??= ExceptionDispatchInfo.Capture(ex);
        }

        return failure;

        async Task StopEndpointAsync(ReceiveEndpoint endpoint)
        {
            try
            {
                await endpoint.StopAsync(context, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Interlocked.CompareExchange(ref failure, ExceptionDispatchInfo.Capture(ex), null);
            }
        }
    }

    /// <summary>
    /// Removes every message from every queue of the topology of this transport, including the
    /// queues that it only sends to. On a broker that hosts share, this also removes what the host
    /// sent to a queue of another host.
    /// </summary>
    /// <remarks>
    /// An override also returns <c>true</c> from <see cref="CanClearMessages"/>.
    /// </remarks>
    /// <param name="cancellationToken">
    /// A token to stop waiting. What was not yet removed stays.
    /// </param>
    /// <exception cref="NotSupportedException">The transport cannot empty its queues.</exception>
    public virtual ValueTask ClearMessagesAsync(CancellationToken cancellationToken)
        => ValueTask.FromException(ThrowHelper.TransportCannotClearMessages(Name));

    /// <summary>
    /// Called before receive endpoints are started, allowing derived transports to perform
    /// connection setup or topology declaration.
    /// </summary>
    /// <param name="context">The configuration context for the current startup phase.</param>
    /// <param name="cancellationToken">A token to cancel the pre-start operation.</param>
    protected virtual ValueTask OnBeforeStartAsync(
        IMessagingConfigurationContext context,
        CancellationToken cancellationToken)
        => ValueTask.CompletedTask;

    /// <summary>
    /// Called before receive endpoints are stopped, allowing derived transports to perform
    /// graceful connection teardown or resource cleanup.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the pre-stop operation.</param>
    protected virtual ValueTask OnBeforeStopAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

    /// <summary>
    /// Called after receive endpoints are stopped, allowing derived transports to release resources
    /// that the endpoints use while stopping. Releasing them must not depend on
    /// <paramref name="cancellationToken"/>.
    /// </summary>
    /// <param name="cancellationToken">
    /// A token that bounds the wait for running handlers. It can already be canceled.
    /// </param>
    protected virtual ValueTask OnAfterStopAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

    /// <summary>
    /// Creates the transport-specific configuration from the setup context during the bus build phase.
    /// </summary>
    /// <param name="context">The setup context providing access to registered options and services.</param>
    /// <returns>A <see cref="MessagingTransportConfiguration"/> describing this transport's endpoints and pipelines.</returns>
    protected abstract MessagingTransportConfiguration CreateConfiguration(IMessagingSetupContext context);

    /// <summary>
    /// Connects an outbound route to a dispatch endpoint, creating the endpoint if one does not already
    /// exist for the route's resolved configuration name.
    /// </summary>
    /// <param name="context">The configuration context used to initialize new endpoints.</param>
    /// <param name="route">The outbound route to bind to a dispatch endpoint.</param>
    /// <returns>The dispatch endpoint that the route was connected to.</returns>
    /// <exception cref="InvalidOperationException">Thrown when endpoint configuration cannot be created for the route.</exception>
    public DispatchEndpoint ConnectRoute(IMessagingConfigurationContext context, OutboundRoute route)
    {
        if (CreateEndpointConfiguration(context, route) is not { } configuration)
        {
            throw ThrowHelper.EndpointConfigurationFailed();
        }

        var endpoint =
            DispatchEndpoints.FirstOrDefault(x => x.Name == configuration.Name) ?? AddEndpoint(context, configuration);

        route.ConnectEndpoint(context, endpoint);

        return endpoint;
    }

    /// <summary>
    /// Connects an inbound route to a receive endpoint, creating the endpoint if one does not already
    /// exist for the route's resolved configuration name.
    /// </summary>
    /// <param name="context">The configuration context used to initialize new endpoints.</param>
    /// <param name="route">The inbound route to bind to a receive endpoint.</param>
    /// <returns>The receive endpoint that the route was connected to.</returns>
    /// <exception cref="InvalidOperationException">Thrown when endpoint configuration cannot be created for the route.</exception>
    public ReceiveEndpoint ConnectRoute(IMessagingConfigurationContext context, InboundRoute route)
    {
        if (CreateEndpointConfiguration(context, route) is not { } configuration)
        {
            throw ThrowHelper.EndpointConfigurationFailed();
        }

        var endpoint =
            ReceiveEndpoints.FirstOrDefault(x => x.Name == configuration.Name) ?? AddEndpoint(context, configuration);

        route.ConnectEndpoint(context, endpoint);

        return endpoint;
    }

    /// <summary>
    /// Creates and registers a new dispatch endpoint from the given configuration.
    /// </summary>
    /// <param name="context">The configuration context used to initialize the endpoint.</param>
    /// <param name="configuration">The dispatch endpoint configuration specifying name, destination, and pipeline.</param>
    /// <returns>The newly created and registered dispatch endpoint.</returns>
    public DispatchEndpoint AddEndpoint(
        IMessagingConfigurationContext context,
        DispatchEndpointConfiguration configuration)
    {
        var endpoint = CreateDispatchEndpoint();

        endpoint.Initialize(context, configuration);

        ImmutableInterlocked.Update(ref _dispatchEndpoints, static (set, e) => set.Add(e), endpoint);

        return endpoint;
    }

    /// <summary>
    /// Creates and registers a new receive endpoint from the given configuration.
    /// </summary>
    /// <param name="context">The configuration context used to initialize the endpoint.</param>
    /// <param name="configuration">The receive endpoint configuration specifying name, source, consumers, and pipeline.</param>
    /// <returns>The newly created and registered receive endpoint.</returns>
    public ReceiveEndpoint AddEndpoint(
        IMessagingConfigurationContext context,
        ReceiveEndpointConfiguration configuration)
    {
        var endpoint = CreateReceiveEndpoint();

        endpoint.Initialize(context, configuration);

        ImmutableInterlocked.Update(ref _receiveEndpoints, static (set, e) => set.Add(e), endpoint);

        return endpoint;
    }

    /// <summary>
    /// Removes a receive endpoint from this transport. It does not stop the endpoint, and removing
    /// an unknown endpoint does nothing.
    /// </summary>
    /// <param name="endpoint">The receive endpoint to remove.</param>
    public void RemoveEndpoint(ReceiveEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);

        if (ImmutableInterlocked.Update(
            ref _receiveEndpoints,
            static (set, e) => set.Remove(e),
            endpoint))
        {
            NotifyEndpointsChanged();
        }
    }

    /// <summary>
    /// Removes a dispatch endpoint from this transport.
    /// </summary>
    internal void RemoveEndpoint(DispatchEndpoint endpoint)
    {
        if (ImmutableInterlocked.Update(
            ref _dispatchEndpoints,
            static (set, e) => set.Remove(e),
            endpoint))
        {
            NotifyEndpointsChanged();
        }
    }

    internal void NotifyEndpointsChanged() => _changeTokens.Rotate();

    /// <summary>
    /// Makes the configuration of a receive endpoint read the queue that the outbound route sends
    /// to, when the route is connected to a dispatch endpoint of a queue. Returns the queue that
    /// the configuration then reads.
    /// </summary>
    internal virtual string? UseDestinationQueue(
        OutboundRoute route,
        ReceiveEndpointConfiguration configuration)
        => null;

    /// <summary>
    /// Gets the receive endpoint that already reads the queue of the configuration, with the name
    /// of that queue.
    /// </summary>
    internal virtual (ReceiveEndpoint Endpoint, string QueueName)? FindQueueReader(
        ReceiveEndpointConfiguration configuration)
        => null;

    internal ValueTask ProvisionAsync(ReceiveEndpoint endpoint, CancellationToken cancellationToken)
        => ProvisionEndpointAsync(endpoint, cancellationToken);

    internal ValueTask DeprovisionAsync(
        ReceiveEndpoint endpoint,
        CancellationToken cancellationToken)
        => DeprovisionEndpointAsync(endpoint, cancellationToken);

    /// <summary>
    /// Creates what a receive endpoint that is added to a running bus needs, before it starts.
    /// </summary>
    /// <param name="endpoint">The completed endpoint that is added.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <remarks>
    /// An override also returns <c>true</c> from <see cref="CanAddReceiveEndpoints"/>.
    /// </remarks>
    /// <exception cref="NotSupportedException">
    /// The transport cannot add a receive endpoint to a running bus.
    /// </exception>
    protected virtual ValueTask ProvisionEndpointAsync(
        ReceiveEndpoint endpoint,
        CancellationToken cancellationToken)
        => ValueTask.FromException(ThrowHelper.TransportCannotAddReceiveEndpoint(Name));

    /// <summary>
    /// Removes what was created for a receive endpoint that was added to a running bus. It is also
    /// called, with an endpoint that is not started, when the add fails.
    /// </summary>
    /// <param name="endpoint">The endpoint that is removed.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    protected virtual ValueTask DeprovisionEndpointAsync(
        ReceiveEndpoint endpoint,
        CancellationToken cancellationToken)
        => ValueTask.CompletedTask;

    // TODO can we consolidate this as EndpointId?
    /// <summary>
    /// Creates the dispatch endpoint configuration for the given outbound route, or returns
    /// <see langword="null"/> if the route cannot be mapped by this transport.
    /// </summary>
    /// <param name="context">The configuration context for endpoint creation.</param>
    /// <param name="route">The outbound route describing the message type and routing kind.</param>
    /// <returns>
    /// A <see cref="DispatchEndpointConfiguration"/> if the route can be served by this transport;
    /// otherwise <see langword="null"/>.
    /// </returns>
    public virtual DispatchEndpointConfiguration? CreateEndpointConfiguration(
        IMessagingConfigurationContext context,
        OutboundRoute route)
        => Routing.CreateEndpointConfiguration(context, route);

    /// <summary>
    /// Creates the dispatch endpoint configuration for the given destination address, or returns
    /// <see langword="null"/> if the address cannot be mapped by this transport.
    /// </summary>
    /// <param name="context">The configuration context for endpoint creation.</param>
    /// <param name="address">The destination URI to create an endpoint for.</param>
    /// <returns>
    /// A <see cref="DispatchEndpointConfiguration"/> if the address can be served by this transport;
    /// otherwise <see langword="null"/>.
    /// </returns>
    public virtual DispatchEndpointConfiguration? CreateEndpointConfiguration(
        IMessagingConfigurationContext context,
        Uri address)
        => Routing.CreateEndpointConfiguration(context, address);

    /// <summary>
    /// Creates the receive endpoint configuration for the given inbound route, or returns
    /// <see langword="null"/> if the route cannot be mapped by this transport.
    /// </summary>
    /// <param name="context">The configuration context for endpoint creation.</param>
    /// <param name="route">The inbound route describing the consumer bindings and source.</param>
    /// <returns>
    /// A <see cref="ReceiveEndpointConfiguration"/> if the route can be served by this transport;
    /// otherwise <see langword="null"/>.
    /// </returns>
    public virtual ReceiveEndpointConfiguration? CreateEndpointConfiguration(
        IMessagingConfigurationContext context,
        InboundRoute route)
        => Routing.CreateEndpointConfiguration(context, route);

    /// <summary>
    /// Factory method to create a transport-specific receive endpoint instance.
    /// </summary>
    /// <returns>A new, uninitialized <see cref="ReceiveEndpoint"/> appropriate for this transport.</returns>
    protected abstract ReceiveEndpoint CreateReceiveEndpoint();

    /// <summary>
    /// Factory method to create a transport-specific dispatch endpoint instance.
    /// </summary>
    /// <returns>A new, uninitialized <see cref="DispatchEndpoint"/> appropriate for this transport.</returns>
    protected abstract DispatchEndpoint CreateDispatchEndpoint();

    /// <summary>
    /// Attempts to read a resource name from URI forms such as <c>queue:name</c> and <c>queue://name</c>.
    /// </summary>
    /// <param name="address">The address to inspect.</param>
    /// <param name="scheme">The expected resource scheme.</param>
    /// <param name="name">The resource name when the address matches the scheme and contains one segment.</param>
    /// <returns><c>true</c> if the address contains a resource name for the expected scheme.</returns>
    protected static bool TryGetResourceName(Uri address, string scheme, [NotNullWhen(true)] out string? name)
    {
        if (address.Scheme != scheme)
        {
            name = null;
            return false;
        }

        if (!string.IsNullOrEmpty(address.Host))
        {
            name = address.Host;
            return true;
        }

        name = address.AbsolutePath;
        return name.Length > 0 && !name.Contains('/');
    }

    /// <summary>
    /// Attempts to resolve the stable reply alias for this transport.
    /// </summary>
    /// <remarks>
    /// The completed reply dispatch endpoint uses an instance-specific destination, so the
    /// <c>{Schema}:replies</c> alias has to resolve to the existing endpoint instead of
    /// creating another reply dispatch endpoint.
    /// </remarks>
    /// <param name="address">The address to inspect.</param>
    /// <param name="endpoint">The reply dispatch endpoint when the address is a reply alias.</param>
    /// <returns><c>true</c> if the address is this transport's reply alias.</returns>
    protected bool TryGetReplyDispatchEndpoint(Uri address, [NotNullWhen(true)] out DispatchEndpoint? endpoint)
    {
        if (address.Scheme == Schema
            && address.Host.Length == 0
            && address.AbsolutePath == "replies"
            && ReplyDispatchEndpoint is { IsCompleted: true } reply)
        {
            endpoint = reply;
            return true;
        }

        endpoint = null;
        return false;
    }

    /// <inheritdoc />
    public virtual ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
