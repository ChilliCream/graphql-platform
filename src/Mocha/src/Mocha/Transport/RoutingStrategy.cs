using System.Diagnostics.CodeAnalysis;
using static Mocha.InboundRouteKind;

namespace Mocha;

/// <summary>
/// Base implementation for transport routing strategies. It owns the shared endpoint layout
/// discovery algorithm and leaves transport-specific configuration and resource layout to derived
/// strategies.
/// </summary>
public abstract class RoutingStrategy
{
    private MessagingTransport? _transport;

    /// <summary>
    /// Gets the transport that owns this strategy.
    /// </summary>
    protected MessagingTransport Transport
        => _transport ?? throw new InvalidOperationException("Routing strategy is not initialized.");

    internal void Initialize(MessagingTransport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);

        if (_transport is not null)
        {
            throw new InvalidOperationException("Routing strategy is already initialized.");
        }

        _transport = transport;

        OnInitialize(transport);
    }

    protected virtual void OnInitialize(MessagingTransport transport) { }

    public abstract DispatchEndpointConfiguration? CreateEndpointConfiguration(
        IMessagingConfigurationContext context,
        OutboundRoute route);

    public abstract DispatchEndpointConfiguration? CreateEndpointConfiguration(
        IMessagingConfigurationContext context,
        Uri address);

    public abstract ReceiveEndpointConfiguration? CreateEndpointConfiguration(
        IMessagingConfigurationContext context,
        InboundRoute route);

    public virtual void ConfigureEndpoint(
        IMessagingConfigurationContext context,
        ReceiveEndpointConfiguration configuration)
    {
    }

    public virtual void ConfigureEndpoint(
        IMessagingConfigurationContext context,
        DispatchEndpointConfiguration configuration)
    {
    }

    public virtual void DiscoverEndpoints(IMessagingSetupContext context)
    {
        DiscoverReplyEndpoints(context);

        if (Transport.BindMode == MessagingBindMode.Implicit)
        {
            DiscoverImplicitEndpoints(context);
        }

        DiscoverOutboundEndpoints(context);
        DiscoverEndpointTopology(context);
    }

    public virtual void DiscoverTopology(
        IMessagingConfigurationContext context,
        ReceiveEndpoint endpoint,
        ReceiveEndpointConfiguration configuration)
    {
    }

    public virtual void DiscoverTopology(
        IMessagingConfigurationContext context,
        DispatchEndpoint endpoint,
        DispatchEndpointConfiguration configuration)
    {
    }

    protected virtual void DiscoverReplyEndpoints(IMessagingSetupContext context)
    {
        if (Transport.ReceiveEndpoints.FirstOrDefault(x => x.Kind == ReceiveEndpointKind.Reply) is null)
        {
            var replyConsumer = context.Consumers.OfType<ReplyConsumer>().FirstOrDefault();

            if (replyConsumer is null)
            {
                throw ThrowHelper.ReplyConsumerNotFound();
            }

            var route = new InboundRoute();
            var routeConfiguration = new InboundRouteConfiguration { Kind = Reply, Consumer = replyConsumer };

            route.Initialize(context, routeConfiguration);

            var endpointConfiguration = CreateEndpointConfiguration(context, route);
            if (endpointConfiguration is null)
            {
                throw ThrowHelper.EndpointConfigurationFailed();
            }

            var endpoint = Transport.AddEndpoint(context, endpointConfiguration);

            route.ConnectEndpoint(context, endpoint);
        }

        if (Transport.DispatchEndpoints.FirstOrDefault(x => x.Kind == DispatchEndpointKind.Reply) is null)
        {
            var uri = new UriBuilder
            {
                Host = "",
                Scheme = Transport.Schema,
                Path = "replies"
            }.Uri;

            var endpointConfiguration = CreateEndpointConfiguration(context, uri);
            if (endpointConfiguration is not null)
            {
                Transport.AddEndpoint(context, endpointConfiguration);
            }
        }

        Transport.ReplyDispatchEndpoint = Transport.DispatchEndpoints.FirstOrDefault(x => x.Kind == DispatchEndpointKind.Reply);
        Transport.ReplyReceiveEndpoint = Transport.ReceiveEndpoints.FirstOrDefault(x => x.Kind == ReceiveEndpointKind.Reply);

        // A consumer receives the replies to its own requests on its endpoint, which all instances
        // share and which outlives the instance that sent the request.
        foreach (var route in context.Router.InboundRoutes.Where(static route => route.Kind == Reply).ToArray())
        {
            if (route.Endpoint?.Transport != Transport
                && CreateEndpointConfiguration(context, route) is { } configuration)
            {
                var endpoint =
                    Transport.ReceiveEndpoints.FirstOrDefault(x => x.Name == configuration.Name)
                    ?? Transport.AddEndpoint(context, configuration);

                context.BindRouteToEndpoint(route, endpoint);
            }
        }
    }

    protected virtual void DiscoverImplicitEndpoints(IMessagingSetupContext context)
    {
        var claimedTypeEndpoints = new Dictionary<Type, List<ReceiveEndpoint>>();
        foreach (var route in context.Router.InboundRoutes)
        {
            // A reply route receives only the replies to its consumer's requests, so its endpoint
            // is no destination for other consumers of the message type.
            if (route.Kind != Reply
                && route.Endpoint is { Transport: { } endpointTransport } endpoint
                && endpointTransport == Transport
                && route.MessageType is { RuntimeType: { } runtimeType })
            {
                if (!claimedTypeEndpoints.TryGetValue(runtimeType, out var endpoints))
                {
                    endpoints = [];
                    claimedTypeEndpoints[runtimeType] = endpoints;
                }

                if (!endpoints.Contains(endpoint))
                {
                    endpoints.Add(endpoint);
                }
            }
        }

        foreach (var route in context.Router.InboundRoutes)
        {
            if (route.Endpoint is null)
            {
                if (route.MessageType is { RuntimeType: { } runtimeType }
                    && claimedTypeEndpoints.TryGetValue(runtimeType, out var claimingEndpoints))
                {
                    foreach (var claimingEndpoint in claimingEndpoints)
                    {
                        context.BindRouteToEndpoint(route, claimingEndpoint);
                    }
                }
                else
                {
                    Transport.ConnectRoute(context, route);
                }
            }

            if (route.Endpoint?.Transport == Transport)
            {
                CreateMatchingOutboundRoute(context, route);
            }
        }
    }

    private void CreateMatchingOutboundRoute(IMessagingSetupContext context, InboundRoute route)
    {
        if (route.Kind is Send or Request or Subscribe)
        {
            var outboundRouteKind = route.Kind is Send or Request ? OutboundRouteKind.Send : OutboundRouteKind.Publish;

            var outboundRoute = context.Router.OutboundRoutes.FirstOrDefault(x =>
                x.Kind == outboundRouteKind && x.MessageType == route.MessageType
            );

            if (outboundRoute is null)
            {
                outboundRoute = new OutboundRoute();
                var outboundRouteConfiguration = new OutboundRouteConfiguration
                {
                    MessageType = route.MessageType,
                    Kind = outboundRouteKind
                };
                outboundRoute.Initialize(context, outboundRouteConfiguration);
            }

            if (outboundRoute.Endpoint is null
                && outboundRoute.Destination is null)
            {
                Transport.ConnectRoute(context, outboundRoute);
            }
        }
    }

    private void DiscoverOutboundEndpoints(IMessagingSetupContext context)
    {
        foreach (var route in context.Router.OutboundRoutes)
        {
            if (route.Endpoint is null
                && route.Destination is null
                && ShouldConnectOutboundRoute(context, route))
            {
                Transport.ConnectRoute(context, route);
            }
        }
    }

    private bool ShouldConnectOutboundRoute(IMessagingSetupContext context, OutboundRoute route)
    {
        foreach (var inboundRoute in context.Router.InboundRoutes)
        {
            if (Handles(inboundRoute, route) && DecidesDestination(inboundRoute, out var owner))
            {
                return owner == Transport;
            }
        }

        return context.Transports.Length == 0 || SelectTransport(context, route) == Transport;
    }

    /// <summary>
    /// Gets whether unbound handlers can be bound to this transport.
    /// </summary>
    internal virtual bool BindsHandlers => true;

    /// <summary>
    /// Gets whether the transport takes an outbound route that has no destination.
    /// </summary>
    internal virtual bool TakesRouteWithoutDestination(
        IMessagingConfigurationContext context,
        OutboundRoute route)
        => true;

    /// <summary>
    /// Selects the transport of an outbound route that no transport has claimed: the default or first
    /// transport, unless it does not take the route.
    /// </summary>
    internal static MessagingTransport SelectTransport(
        IMessagingConfigurationContext context,
        OutboundRoute route)
    {
        var selected = context.Transports.FirstOrDefault(static t => t.IsDefaultTransport)
            ?? context.Transports[0];

        if (route.Destination is not null || selected.Routing.TakesRouteWithoutDestination(context, route))
        {
            return selected;
        }

        foreach (var inboundRoute in context.Router.InboundRoutes)
        {
            if (Handles(inboundRoute, route) && DecidesDestination(inboundRoute, out var owner))
            {
                return owner;
            }
        }

        return context.Transports.FirstOrDefault(t => t.Routing.TakesRouteWithoutDestination(context, route))
            ?? selected;
    }

    // A handler on a stream endpoint only reads, so it says nothing about where its message is published.
    private static bool DecidesDestination(
        InboundRoute inboundRoute,
        [NotNullWhen(true)] out MessagingTransport? owner)
    {
        owner = inboundRoute.Endpoint is StreamEndpoint ? null : inboundRoute.Endpoint?.Transport;

        return owner is not null;
    }

    /// <summary>
    /// Gets whether the inbound route handles the messages of the outbound route.
    /// </summary>
    internal static bool Handles(InboundRoute inboundRoute, OutboundRoute outboundRoute)
    {
        OutboundRouteKind? kind = inboundRoute.Kind switch
        {
            Send or Request => OutboundRouteKind.Send,
            Subscribe => OutboundRouteKind.Publish,
            _ => null
        };

        return kind == outboundRoute.Kind && inboundRoute.MessageType == outboundRoute.MessageType;
    }

    private void DiscoverEndpointTopology(IMessagingSetupContext context)
    {
        foreach (var endpoint in Transport.ReceiveEndpoints)
        {
            endpoint.DiscoverTopology(context);
        }

        foreach (var endpoint in Transport.DispatchEndpoints)
        {
            endpoint.DiscoverTopology(context);
        }
    }
}

public abstract class RoutingStrategy<TTransport> : RoutingStrategy
    where TTransport : MessagingTransport
{
    private TTransport? _transport;

    protected new TTransport Transport
        => _transport ?? throw new InvalidOperationException("Routing strategy is not initialized.");

    protected sealed override void OnInitialize(MessagingTransport transport)
    {
        if (transport is not TTransport typedTransport)
        {
            throw new InvalidOperationException(
                $"Routing strategy '{GetType().Name}' requires transport '{typeof(TTransport).Name}'.");
        }

        _transport = typedTransport;
        OnInitialize(typedTransport);
    }

    protected virtual void OnInitialize(TTransport transport) { }
}
