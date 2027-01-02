using System.Diagnostics.CodeAnalysis;

namespace Mocha.Transport.Kafka;

/// <summary>
/// The endpoint and topology layout of the Kafka transport. A handler is never bound to a topic by
/// convention, and there are no reply endpoints.
/// </summary>
internal sealed class KafkaRoutingStrategy : RoutingStrategy<KafkaMessagingTransport>
{
    public override DispatchEndpointConfiguration? CreateEndpointConfiguration(
        IMessagingConfigurationContext context,
        OutboundRoute route)
    {
        if (route.Kind is not (OutboundRouteKind.Send or OutboundRouteKind.Publish))
        {
            return null;
        }

        if (!route.HasExplicitDestination
            || route.Destination is not { } destination
            || !TryGetTopicName(destination, out var topicName))
        {
            topicName = route.Kind is OutboundRouteKind.Send
                ? context.Naming.GetSendEndpointName(route.MessageType.RuntimeType)
                : context.Naming.GetPublishEndpointName(route.MessageType.RuntimeType);
        }

        return CreateTopicEndpointConfiguration(topicName);
    }

    public override DispatchEndpointConfiguration? CreateEndpointConfiguration(
        IMessagingConfigurationContext context,
        Uri address)
        => TryGetTopicName(address, out var topicName) ? CreateTopicEndpointConfiguration(topicName) : null;

    public override ReceiveEndpointConfiguration? CreateEndpointConfiguration(
        IMessagingConfigurationContext context,
        InboundRoute route)
        => null;

    public override void DiscoverTopology(
        IMessagingConfigurationContext context,
        DispatchEndpoint endpoint,
        DispatchEndpointConfiguration configuration)
    {
        if (configuration is not KafkaDispatchEndpointConfiguration { TopicName: { } topicName })
        {
            return;
        }

        // Under explicit binding, a topic that is not declared is never created. The sender does not
        // own it.
        var bindImplicitly = Transport.BindMode == MessagingBindMode.Implicit;

        Transport.Topology.AddTopic(
            new KafkaTopicConfiguration
            {
                Name = topicName,
                AutoProvision = bindImplicitly ? null : false,
                Origin = bindImplicitly ? TopologyOrigin.Convention : TopologyOrigin.Endpoint
            });
    }

    internal override bool BindsHandlers => false;

    // A message type with a handler on another transport is published there, whichever transport was
    // registered first. A handler on a stream only reads.
    internal override bool TakesRouteWithoutDestination(
        IMessagingConfigurationContext context,
        OutboundRoute route)
    {
        foreach (var inboundRoute in context.Router.InboundRoutes)
        {
            if (Handles(inboundRoute, route)
                && inboundRoute.Endpoint is not StreamEndpoint
                && inboundRoute.Endpoint?.Transport != Transport)
            {
                return false;
            }
        }

        return true;
    }

    protected override void DiscoverReplyEndpoints(IMessagingSetupContext context)
    {
    }

    protected override void DiscoverImplicitEndpoints(IMessagingSetupContext context)
    {
    }

    private bool TryGetTopicName(Uri address, [NotNullWhen(true)] out string? name)
        => KafkaDestinations.TryGetTopicName(Transport.Schema, Transport.Topology.Address, address, out name);

    private static KafkaDispatchEndpointConfiguration CreateTopicEndpointConfiguration(string topicName)
    {
        // Before the endpoint exists, so that a rejected name leaves nothing behind.
        KafkaTopicName.EnsureValid(topicName);

        return new() { TopicName = topicName, Name = "t/" + topicName };
    }
}
