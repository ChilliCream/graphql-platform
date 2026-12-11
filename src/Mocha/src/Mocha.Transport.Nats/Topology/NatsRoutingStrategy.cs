using Mocha.Features;
using Mocha.Middlewares;

namespace Mocha.Transport.Nats;

/// <summary>
/// Resolves Mocha routes into JetStream subjects and durable consumers.
/// </summary>
public sealed class NatsRoutingStrategy : RoutingStrategy<NatsMessagingTransport>
{
    private NatsMessagingTopology Topology => (NatsMessagingTopology)Transport.Topology;

    /// <inheritdoc />
    public override DispatchEndpointConfiguration? CreateEndpointConfiguration(
        IMessagingConfigurationContext context,
        OutboundRoute route)
    {
        if (route.Kind is not (OutboundRouteKind.Send or OutboundRouteKind.Publish))
        {
            return null;
        }

        var subject = NatsDestinations.Resolve(Transport.Schema, context.Naming, route);

        return new NatsDispatchEndpointConfiguration
        {
            Subject = subject,
            Name = NatsAddress.SubjectSegment + "/" + subject
        };
    }

    /// <inheritdoc />
    public override DispatchEndpointConfiguration? CreateEndpointConfiguration(
        IMessagingConfigurationContext context,
        Uri address)
    {
        var segments = address.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (address.Scheme == Transport.Schema
            && address.Host is ""
            && segments is ["replies"])
        {
            return new NatsDispatchEndpointConfiguration
            {
                Kind = DispatchEndpointKind.Reply,
                Subject = context.Naming.GetInstanceEndpoint(context.Host.InstanceId),
                Name = "Replies"
            };
        }

        if (NatsDestinations.TryResolveExplicit(Transport.Schema, address, out var subject))
        {
            return new NatsDispatchEndpointConfiguration
            {
                Subject = subject,
                Name = NatsAddress.SubjectSegment + "/" + subject
            };
        }

        return null;
    }

    /// <inheritdoc />
    public override ReceiveEndpointConfiguration CreateEndpointConfiguration(
        IMessagingConfigurationContext context,
        InboundRoute route)
    {
        if (route is { Kind: InboundRouteKind.Reply, Consumer: ReplyConsumer })
        {
            var instanceEndpointName = context.Naming.GetInstanceEndpoint(context.Host.InstanceId);

            return new NatsReceiveEndpointConfiguration
            {
                Name = "Replies",
                ConsumerName = NatsNaming.ToDurableName(instanceEndpointName),
                FilterSubjects = [instanceEndpointName],
                IsTemporary = true,
                Kind = ReceiveEndpointKind.Reply,
                AutoProvision = true,
                ReceiveMiddlewares = [ReplyReceiveMiddleware.Create()]
            };
        }

        var endpointName = context.Naming.GetReceiveEndpointName(route, ReceiveEndpointKind.Default);

        if (route.Kind == InboundRouteKind.Reply)
        {
            return CreateConsumerReplyConfiguration(context, endpointName);
        }

        return new NatsReceiveEndpointConfiguration
        {
            Name = endpointName,
            ConsumerName = NatsNaming.ToDurableName(endpointName)
        };
    }

    /// <inheritdoc />
    public override void ConfigureEndpoint(
        IMessagingConfigurationContext context,
        ReceiveEndpointConfiguration configuration)
    {
        if (configuration is not NatsReceiveEndpointConfiguration natsConfiguration)
        {
            return;
        }

        natsConfiguration.ConsumerName ??= NatsNaming.ToDurableName(natsConfiguration.Name!);

        if (natsConfiguration is not { Kind: ReceiveEndpointKind.Default, Name: { } endpointName })
        {
            return;
        }

        var fault = natsConfiguration.Features.GetOrSet<ReceiveFaultEndpointFeature>();

        if (!fault.IsDisabled && fault.Address is null)
        {
            fault.Address = FaultAddress(context, endpointName, ReceiveEndpointKind.Error);
        }

        var skipped = natsConfiguration.Features.GetOrSet<ReceiveSkippedEndpointFeature>();

        if (!skipped.IsDisabled && skipped.Address is null)
        {
            skipped.Address = FaultAddress(context, endpointName, ReceiveEndpointKind.Skipped);
        }
    }

    /// <summary>
    /// Creates the durable endpoint that receives the replies and faults to the requests a consumer
    /// sends. It reads only its own subject, and every instance of the service shares it.
    /// </summary>
    private NatsReceiveEndpointConfiguration CreateConsumerReplyConfiguration(
        IMessagingConfigurationContext context,
        string endpointName)
    {
        var subject = ScopedSubject(context, endpointName, ReceiveEndpointKind.Reply);

        var configuration = new NatsReceiveEndpointConfiguration
        {
            Name = subject,
            ConsumerName = NatsNaming.ToDurableName(subject),
            FilterSubjects = [subject],
            SourceSubject = subject
        };

        configuration.Features.GetOrSet<ReceiveFaultEndpointFeature>().Address =
            FaultAddress(context, endpointName, ReceiveEndpointKind.Error);
        configuration.Features.GetOrSet<ReceiveSkippedEndpointFeature>().Address =
            FaultAddress(context, endpointName, ReceiveEndpointKind.Skipped);

        return configuration;
    }

    /// <summary>
    /// Builds the address faults or skipped messages are forwarded to, scoped to this service.
    /// </summary>
    private Uri FaultAddress(
        IMessagingConfigurationContext context,
        string endpointName,
        ReceiveEndpointKind kind)
        => new($"{Transport.Schema}:{NatsAddress.SubjectSegment}/{ScopedSubject(context, endpointName, kind)}");

    /// <summary>
    /// Builds the subject for an endpoint name and kind, scoped to this service.
    /// </summary>
    private static string ScopedSubject(
        IMessagingConfigurationContext context,
        string endpointName,
        ReceiveEndpointKind kind)
    {
        var name = context.Naming.GetReceiveEndpointName(endpointName, kind);

        if (!name.Contains('.') && context.Host is { } host)
        {
            // The same prefix a handler-derived endpoint name carries.
            var scope = context.Naming.GetReceiveEndpointName(
                host.EffectiveServiceName,
                ReceiveEndpointKind.Default);

            name = scope + "." + name;
        }

        return name;
    }

    /// <inheritdoc />
    public override void DiscoverTopology(
        IMessagingConfigurationContext context,
        ReceiveEndpoint endpoint,
        ReceiveEndpointConfiguration configuration)
    {
        if (configuration is not NatsReceiveEndpointConfiguration natsConfiguration)
        {
            return;
        }

        if (natsConfiguration.ConsumerName is null)
        {
            throw ThrowHelper.ConsumerNameRequired();
        }

        if (endpoint.Kind is ReceiveEndpointKind.Reply)
        {
            if (natsConfiguration.FilterSubjects.FirstOrDefault() is { } replySubject)
            {
                Topology.AddSubject(new NatsSubjectConfiguration
                {
                    Subject = replySubject,
                    IsCore = true,
                    Origin = TopologyOrigin.Endpoint
                });
            }

            return;
        }

        // Under explicit binding the consumer reads only the subjects Subject() named.
        if (ResolveBindMode(natsConfiguration) is MessagingBindMode.Implicit)
        {
            CollectFilterSubjects(context, endpoint, natsConfiguration);
        }

        // A consumer can only read subjects its stream captures.
        foreach (var subject in natsConfiguration.FilterSubjects)
        {
            Topology.AddSubject(new NatsSubjectConfiguration
            {
                Subject = subject,
                StreamName = natsConfiguration.StreamName ?? Topology.FindStreamForSubject(subject)?.Name,
                Origin = TopologyOrigin.Endpoint
            });
        }

        EnsureFaultSubject(natsConfiguration.Features.Get<ReceiveFaultEndpointFeature>()?.Address);
        EnsureFaultSubject(natsConfiguration.Features.Get<ReceiveSkippedEndpointFeature>()?.Address);

        if (natsConfiguration.IsTemporary)
        {
            EnsureNoPersistentConsumerConflict(natsConfiguration);
        }

        // MaxConcurrency bounds this process; MaxAckPending is shared by every instance.
        Topology.AddConsumer(new NatsConsumerConfiguration
        {
            InactiveThreshold = natsConfiguration.IsTemporary
                ? natsConfiguration.TemporaryInactiveThreshold ?? NatsConsumer.DefaultTemporaryInactiveThreshold
                : null,
            Name = natsConfiguration.ConsumerName,
            StreamName = natsConfiguration.StreamName,
            FilterSubjects = natsConfiguration.FilterSubjects,
            AutoProvision = natsConfiguration.AutoProvision,
            AckWait = natsConfiguration.AckWait,
            MaxDeliver = natsConfiguration.MaxDeliver,
            Backoff = natsConfiguration.Backoff,
            MaxAckPending = natsConfiguration.MaxAckPending,
            AckProgressInterval = natsConfiguration.AckProgressInterval,
            DeliverPolicy = natsConfiguration.DeliverPolicy,
            Origin = TopologyOrigin.Endpoint
        });
    }

    /// <inheritdoc />
    public override void DiscoverTopology(
        IMessagingConfigurationContext context,
        DispatchEndpoint endpoint,
        DispatchEndpointConfiguration configuration)
    {
        if (configuration is not NatsDispatchEndpointConfiguration { Subject: { } subject })
        {
            return;
        }

        var isReply = endpoint.Kind is DispatchEndpointKind.Reply;

        // Registered whatever the bind mode: the endpoint resolves its destination from the subject.
        Topology.AddSubject(new NatsSubjectConfiguration
        {
            Subject = subject,
            StreamName = isReply
                ? null
                : Topology.FindStreamForSubject(subject)?.Name,
            IsCore = isReply,
            Origin = TopologyOrigin.Endpoint
        });
    }

    /// <summary>
    /// Resolves the bind mode for an endpoint, which may override the transport's.
    /// </summary>
    private MessagingBindMode ResolveBindMode(NatsReceiveEndpointConfiguration configuration)
        => configuration.BindMode ?? Transport.BindMode;

    private void EnsureNoPersistentConsumerConflict(NatsReceiveEndpointConfiguration configuration)
    {
        if (Topology.Consumers.FirstOrDefault(c => c.Name == configuration.ConsumerName)
            is { Origin: TopologyOrigin.Declared, IsTemporary: false })
        {
            throw ThrowHelper.TemporaryEndpointConsumerDeclaredPersistent(
                configuration.Name,
                configuration.ConsumerName!);
        }
    }

    private void EnsureFaultSubject(Uri? address)
    {
        if (address is null
            || !NatsDestinations.TryResolveExplicit(Transport.Schema, address, out var subject))
        {
            return;
        }

        Topology.AddSubject(new NatsSubjectConfiguration
        {
            Subject = subject,
            StreamName = Topology.FindStreamForSubject(subject)?.Name,
            Origin = TopologyOrigin.Convention
        });
    }

    private void CollectFilterSubjects(
        IMessagingConfigurationContext context,
        ReceiveEndpoint endpoint,
        NatsReceiveEndpointConfiguration configuration)
    {
        foreach (var route in context.Router.GetInboundByEndpoint(endpoint))
        {
            if (route.Kind is InboundRouteKind.Reply || route.MessageType is not { } messageType)
            {
                continue;
            }

            // Independent of the route kind, which records how the handler was registered. An
            // interface-bound handler needs Subject(): message types are completed after this runs.
            var subject = NatsDestinations.ResolveConvention(
                context.Naming,
                OutboundRouteKind.Publish,
                messageType);

            if (!configuration.FilterSubjects.Contains(subject))
            {
                configuration.FilterSubjects.Add(subject);
            }
        }
    }
}
