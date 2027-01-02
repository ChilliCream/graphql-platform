using System.Runtime.ExceptionServices;
using Mocha.Features;

namespace Mocha;

public sealed partial class MessagingRuntime
{
    // The fault and skipped dispatch endpoints that added consumers created. Guarded by
    // _endpointsLock.
    private readonly HashSet<DispatchEndpoint> _addedErrorEndpoints = [];

    /// <inheritdoc />
    public async ValueTask<RuntimeConsumer> AddConsumerAsync(
        Consumer consumer,
        Action<ReceiveEndpointConfiguration>? configure,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(consumer);

        await _endpointsLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (!IsStarted || _stopped)
            {
                throw ThrowHelper.ConsumerAddedToStoppedRuntime();
            }

            var context = CreateSetupContext();
            var previousRoutes = router.GetInboundByConsumer(consumer);
            var isInitialized = false;
            ReceiveEndpoint? endpoint = null;

            try
            {
                consumer.Initialize(context);
                isInitialized = true;

                var (transport, configuration) = CreateEndpointConfiguration(context, consumer);
                var routes = router.GetInboundByConsumer(consumer);

                configuration.AutoProvision = true;
                configuration.BindMode = MessagingBindMode.Implicit;
                configure?.Invoke(configuration);

                if (transport.ReceiveEndpoints.Any(e => e.Name == configuration.Name))
                {
                    throw ThrowHelper.ReceiveEndpointAlreadyExists(
                        configuration.Name!,
                        transport.Name);
                }

                if (transport.FindQueueReader(configuration) is var (reader, queueName))
                {
                    throw ThrowHelper.QueueAlreadyRead(queueName, reader.Name, transport.Name);
                }

                context.Transport = transport;
                endpoint = transport.AddEndpoint(context, configuration);

                foreach (var route in routes)
                {
                    route.ConnectEndpoint(context, endpoint);
                }

                endpoint.DiscoverTopology(context);
                consumer.Complete(context);

                foreach (var route in routes)
                {
                    route.Complete(context);
                }

                var dispatchEndpoints = transports.SelectMany(t => t.DispatchEndpoints).ToHashSet();

                try
                {
                    endpoint.Complete(context);
                }
                finally
                {
                    // Also on failure, because the error endpoints are created before the
                    // pipeline is compiled.
                    _addedErrorEndpoints.UnionWith(
                        GetErrorEndpoints(endpoint).Where(e => !dispatchEndpoints.Contains(e)));
                }

                await transport.ProvisionAsync(endpoint, cancellationToken).ConfigureAwait(false);
                await endpoint.StartAsync(this, cancellationToken).ConfigureAwait(false);

                // The runtime can be stopped while the endpoint is added. A stop that began before
                // the endpoint was started has not stopped it.
                if (_stopped)
                {
                    throw ThrowHelper.ConsumerAddedToStoppedRuntime();
                }

                transport.NotifyEndpointsChanged();

                return new RuntimeConsumer(this, consumer, endpoint);
            }
            catch
            {
                // A failure while undoing is dropped, so that the caller sees why the add failed.
                await RemoveConsumerCoreAsync(
                        router.GetInboundByConsumer(consumer).Except(previousRoutes),
                        endpoint,
                        isInitialized ? consumer : null)
                    .ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _endpointsLock.Release();
        }
    }

    internal async ValueTask RemoveConsumerAsync(RuntimeConsumer runtimeConsumer)
    {
        await _endpointsLock.WaitAsync().ConfigureAwait(false);

        try
        {
            var failure = await RemoveConsumerCoreAsync(
                    router.GetInboundByConsumer(runtimeConsumer.Consumer),
                    runtimeConsumer.Endpoint,
                    runtimeConsumer.Consumer)
                .ConfigureAwait(false);

            failure?.Throw();
        }
        finally
        {
            _endpointsLock.Release();
        }
    }

    /// <summary>
    /// Removes what an add created. All steps are attempted and the first failure is returned.
    /// </summary>
    private async ValueTask<ExceptionDispatchInfo?> RemoveConsumerCoreAsync(
        IEnumerable<InboundRoute> routes,
        ReceiveEndpoint? endpoint,
        Consumer? consumer)
    {
        ExceptionDispatchInfo? failure = null;

        if (endpoint is not null)
        {
            // Deprovisioning comes first, so that nothing new arrives for a running endpoint.
            try
            {
                await endpoint.Transport
                    .DeprovisionAsync(endpoint, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }

            try
            {
                await endpoint.StopAsync(this, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failure ??= ExceptionDispatchInfo.Capture(ex);
            }
        }

        foreach (var route in routes)
        {
            router.Remove(route);
        }

        endpoint?.Transport.RemoveEndpoint(endpoint);
        RemoveUnusedErrorEndpoints();

        if (consumer is not null)
        {
            try
            {
                await consumer.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failure ??= ExceptionDispatchInfo.Capture(ex);
            }
        }

        return failure;
    }

    /// <summary>
    /// Removes the error endpoints of added consumers that no receive endpoint uses anymore.
    /// </summary>
    private void RemoveUnusedErrorEndpoints()
    {
        var used = transports
            .SelectMany(t => t.ReceiveEndpoints)
            .SelectMany(GetErrorEndpoints)
            .ToHashSet();

        foreach (var endpoint in _addedErrorEndpoints.Where(e => !used.Contains(e)).ToArray())
        {
            endpointRouter.Remove(endpoint);
            endpoint.Transport.RemoveEndpoint(endpoint);
            _addedErrorEndpoints.Remove(endpoint);
        }
    }

    private static IEnumerable<DispatchEndpoint> GetErrorEndpoints(ReceiveEndpoint endpoint)
    {
        if (endpoint.Features.Get<ReceiveFaultEndpointFeature>()?.Endpoint is { } fault)
        {
            yield return fault;
        }

        if (endpoint.Features.Get<ReceiveSkippedEndpointFeature>()?.Endpoint is { } skipped)
        {
            yield return skipped;
        }
    }

    private MessagingSetupContext CreateSetupContext()
        => new()
        {
            Services = services,
            Consumers = consumers,
            Transports = transports,
            Naming = naming,
            Host = host,
            Features = features,
            Router = router,
            Endpoints = endpointRouter,
            Messages = messages,
            Conventions = conventions
        };

    /// <summary>
    /// Creates the configuration of the one receive endpoint that serves all routes of the
    /// consumer, on the transport that sends or publishes their message types.
    /// </summary>
    private (MessagingTransport, ReceiveEndpointConfiguration) CreateEndpointConfiguration(
        MessagingSetupContext context,
        Consumer consumer)
    {
        var routes = router.GetInboundByConsumer(consumer);
        var kind = routes.FirstOrDefault()?.Kind;

        if (kind is not (InboundRouteKind.Subscribe
                or InboundRouteKind.Send
                or InboundRouteKind.Request)
            || routes.Any(r => r.Kind != kind))
        {
            throw ThrowHelper.ConsumerRoutesNotOfOneKind(consumer.Name);
        }

        var outboundKind = kind is InboundRouteKind.Subscribe
            ? OutboundRouteKind.Publish
            : OutboundRouteKind.Send;
        MessagingTransport? transport = null;
        ReceiveEndpointConfiguration? configuration = null;
        string? queueName = null;

        foreach (var route in routes)
        {
            var outboundRoute = GetOrCreateOutboundRoute(context, route.MessageType!, outboundKind);
            var routeTransport = outboundRoute.Endpoint?.Transport
                ?? MessageRouter.ResolveTransport(transports, outboundRoute);

            if (!routeTransport.CanAddReceiveEndpoints)
            {
                throw ThrowHelper.TransportCannotAddReceiveEndpoint(routeTransport.Name);
            }

            context.Transport = routeTransport;
            var routeConfiguration = routeTransport.CreateEndpointConfiguration(context, route)
                ?? throw ThrowHelper.EndpointConfigurationFailed();

            var routeQueueName =
                routeTransport.UseDestinationQueue(outboundRoute, routeConfiguration);

            if (configuration is null)
            {
                transport = routeTransport;
                configuration = routeConfiguration;
                queueName = routeQueueName;
            }
            else if (transport != routeTransport
                || configuration.Name != routeConfiguration.Name
                || queueName != routeQueueName)
            {
                throw ThrowHelper.ConsumerNeedsMultipleEndpoints(consumer.Name);
            }
        }

        return (transport!, configuration!);
    }

    /// <summary>
    /// Gets the outbound route of the message type, or a route that is not added to the router, so
    /// that looking up the transport leaves the bus unchanged.
    /// </summary>
    private OutboundRoute GetOrCreateOutboundRoute(
        MessagingSetupContext context,
        MessageType messageType,
        OutboundRouteKind kind)
    {
        if (router.GetOutboundByMessageType(messageType).FirstOrDefault(r => r.Kind == kind)
            is { } existing)
        {
            return existing;
        }

        var route = new OutboundRoute();
        route.Initialize(
            context,
            new OutboundRouteConfiguration { MessageType = messageType, Kind = kind });

        return route;
    }
}
