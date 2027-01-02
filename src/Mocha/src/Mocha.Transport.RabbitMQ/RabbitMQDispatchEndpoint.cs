using Mocha.Middlewares;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using static System.StringSplitOptions;

namespace Mocha.Transport.RabbitMQ;

/// <summary>
/// RabbitMQ dispatch endpoint that publishes outbound messages to a target queue or exchange
/// and waits for the broker to confirm each message.
/// </summary>
/// <param name="transport">The owning RabbitMQ transport instance.</param>
public sealed class RabbitMQDispatchEndpoint(RabbitMQMessagingTransport transport)
    : DispatchEndpoint<RabbitMQDispatchEndpointConfiguration>(transport)
{
    private volatile bool _isProvisioned;

    /// <summary>
    /// Set while the exchange of the endpoint is known to be deleted. The broker deleted its bindings with it,
    /// so they are declared again together with the exchange.
    /// </summary>
    private volatile bool _isExchangeMissing;

    /// <summary>
    /// Gets the target queue for this endpoint, or <c>null</c> if the endpoint targets an exchange.
    /// </summary>
    public RabbitMQQueue? Queue { get; private set; }

    /// <summary>
    /// Gets the target exchange for this endpoint, or <c>null</c> if the endpoint targets a queue.
    /// </summary>
    public RabbitMQExchange? Exchange { get; private set; }

    protected override async ValueTask DispatchAsync(IDispatchContext context)
    {
        var envelope = context.Envelope ?? throw ThrowHelper.EnvelopeRequired();
        var dispatcher = transport.Dispatcher;
        var cancellationToken = context.CancellationToken;

        // The services of the caller's scope are read before the first wait, because the caller can dispose the
        // scope while the publish is in flight.
        var timeProvider = context.Services.GetTimeProvider();

        // Production messages carry no delivery id, and their dispatch works out no routing.
        var observers = transport.Observers;
        var deliveryId = observers is null ? null : Guid.NewGuid().ToString("D");

        // A request is published once its reply queue exists and is consumed, so the reply cannot be dropped.
        if (transport.ReplyReceiveEndpoint is RabbitMQReceiveEndpoint replyEndpoint
            && envelope.ResponseAddress == replyEndpoint.Source.Address.ToString())
        {
            await replyEndpoint.WaitUntilAttachedAsync(cancellationToken).ConfigureAwait(false);
        }

        using var lease = await dispatcher
            .RentChannelAsync(cancellationToken)
            .ConfigureAwait(false);

        try
        {
            await EnsureProvisionedAsync(lease, cancellationToken).ConfigureAwait(false);

            var properties = RabbitMQMessageEnvelopeFormatter.Format(envelope, timeProvider, deliveryId);
            properties.EnsureHeadersFit(lease.Connection);
            var target = GetPublishTarget(envelope);

            try
            {
                await PublishAsync(context, lease.Channel, target, properties, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (PublishException ex)
                when (ex.IsReturn && Queue is { Exclusive: false } queue && transport.Topology.ShouldProvision(queue))
            {
                // The queue of the endpoint does not exist. It is declared again with its bindings, and the
                // message is sent once more.
                await ProvisionQueueAsync(lease, queue, cancellationToken).ConfigureAwait(false);
                await PublishAsync(context, lease.Channel, target, properties, cancellationToken)
                    .ConfigureAwait(false);
            }

            // The channel is used again only when the broker answered the publish. A late answer must not
            // arrive during the next publish on the channel.
            lease.IsReusable = true;

            // The routing is read after the confirm. A binding that the broker had at the publish is in the
            // topology by then.
            if (observers is not null && deliveryId is not null)
            {
                ReportCopies(context, observers, target, properties.Headers, deliveryId);
            }
        }
        catch (PublishException ex)
        {
            // The broker answered with a rejection or a return.
            lease.IsReusable = true;
            if (ex.IsReturn && Queue is { } queue)
            {
                throw ThrowHelper.MessageReturned(queue.Name, ex);
            }

            throw;
        }
        catch (OperationInterruptedException ex)
            when (ex.ShutdownReason is { Initiator: ShutdownInitiator.Peer, ReplyCode: Constants.NotFound }
                && Exchange is { } exchange
                && transport.Topology.ShouldProvision(exchange))
        {
            // The exchange of the endpoint does not exist. The next publish declares it again, with the
            // bindings that the broker deleted together with it.
            _isExchangeMissing = true;
            _isProvisioned = false;
            throw;
        }
    }

    private async ValueTask EnsureProvisionedAsync(ChannelLease lease, CancellationToken cancellationToken)
    {
        if (_isProvisioned)
        {
            return;
        }

        var topology = transport.Topology;

        // An exclusive queue belongs to the connection that declares it, which must be the consumer's.
        if (Queue is { Exclusive: false } queue && topology.ShouldProvision(queue))
        {
            await ProvisionQueueAsync(lease, queue, cancellationToken).ConfigureAwait(false);
        }

        if (Exchange is { } exchange && topology.ShouldProvision(exchange))
        {
            await exchange
                .ProvisionAsync(lease.Channel, lease.Connection, cancellationToken)
                .WaitOrAbandonAsync(cancellationToken)
                .ConfigureAwait(false);

            if (_isExchangeMissing)
            {
                await ProvisionBindingsAsync(lease, exchange, cancellationToken)
                    .ConfigureAwait(false);
                _isExchangeMissing = false;
            }
        }

        _isProvisioned = true;
    }

    /// <summary>
    /// Declares the bindings that start or end at an exchange. A binding to an exclusive queue belongs to
    /// the connection of its consumer and is left to it.
    /// </summary>
    private async Task ProvisionBindingsAsync(
        ChannelLease lease,
        RabbitMQExchange exchange,
        CancellationToken cancellationToken)
    {
        foreach (var binding in exchange.Bindings)
        {
            if (binding is not RabbitMQQueueBinding { Destination.Exclusive: true }
                && transport.Topology.ShouldProvision(binding))
            {
                await binding
                    .ProvisionAsync(lease.Channel, lease.Connection, cancellationToken)
                    .WaitOrAbandonAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Declares a queue, its bindings and the exchanges they start at.
    /// </summary>
    private Task ProvisionQueueAsync(ChannelLease lease, RabbitMQQueue queue, CancellationToken cancellationToken)
    {
        var provisioner = new RabbitMQTopologyProvisioner(transport.Topology, lease.Connection);
        return provisioner
            .ProvisionQueueAsync(queue, lease.Channel, cancellationToken)
            .WaitOrAbandonAsync(cancellationToken);
    }

    private void ReportCopies(
        IDispatchContext context,
        MessageDeliveryObservers observers,
        PublishTarget target,
        IDictionary<string, object?>? headers,
        string deliveryId)
    {
        var sent = context.Features.GetOrSet<DispatchDeliveryFeature>();
        sent.Broker = transport.Broker;
        sent.DeliveryId = deliveryId;

        var topology = transport.Topology;
        var queues = RabbitMQDeliveryRouting.GetQueues(
            topology,
            target.Exchange.Value,
            target.RoutingKey.Value,
            headers);

        foreach (var queue in queues)
        {
            observers.Report(
                new(
                    MessageDeliveryKind.Enqueued,
                    Envelope: context.Envelope,
                    Address: RabbitMQQueue.CreateAddress(topology.Address, queue))
                {
                    DeliveryId = deliveryId,
                    Broker = transport.Broker
                });
        }
    }

    private PublishTarget GetPublishTarget(MessageEnvelope envelope)
    {
        var exchangeName = CachedString.Empty;
        var routingKey = CachedString.Empty;
        if (Kind == DispatchEndpointKind.Reply)
        {
            if (!Uri.TryCreate(envelope.DestinationAddress, UriKind.Absolute, out var destinationAddress))
            {
                throw new InvalidOperationException("Destination address is not a valid URI");
            }

            var path = destinationAddress.AbsolutePath.AsSpan();
            Span<Range> ranges = stackalloc Range[3];
            var segmentCount = path.Split(ranges, '/', RemoveEmptyEntries | TrimEntries);

            int kindIndex;
            int nameIndex;

            if (segmentCount == 3)
            {
                // vhost/kind/name - vhost adds an extra leading segment
                kindIndex = 1;
                nameIndex = 2;
            }
            else if (segmentCount == 2)
            {
                // kind/name - default vhost "/" disappears with RemoveEmptyEntries
                kindIndex = 0;
                nameIndex = 1;
            }
            else
            {
                throw new InvalidOperationException(
                    "Cannot determine exchange or queue name from destination address "
                    + $"'{destinationAddress}'");
            }

            var kind = path[ranges[kindIndex]];
            var name = path[ranges[nameIndex]];

            if (kind is "e" && name is var exchangeSegment)
            {
                exchangeName = new CachedString(new string(exchangeSegment));
                if (destinationAddress.TryGetRoutingKey(out var routingKeyValue))
                {
                    routingKey = new CachedString(routingKeyValue);
                }
            }
            else if (kind is "q" && name is var queueSegment)
            {
                routingKey = new CachedString(new string(queueSegment));
            }
            else
            {
                throw new InvalidOperationException(
                    "Cannot determine exchange or queue name from destination address "
                    + $"'{destinationAddress}'");
            }
        }
        else
        {
            if (Exchange is not null)
            {
                exchangeName = Exchange.CachedName;

                if (GetRoutingKey(envelope) is { } endpointRoutingKey)
                {
                    routingKey = new CachedString(endpointRoutingKey);
                }
            }
            else if (Queue is not null)
            {
                routingKey = Queue.CachedName;
            }
        }

        return new PublishTarget(exchangeName, routingKey);
    }

    private async ValueTask PublishAsync(
        IDispatchContext context,
        IChannel channel,
        PublishTarget target,
        BasicProperties properties,
        CancellationToken cancellationToken)
    {
        // A message sent to a missing queue is confirmed and dropped unless the broker is asked to return it.
        // A reply whose requester is gone has no queue, and is dropped.
        var mandatory = Queue is not null && Kind != DispatchEndpointKind.Reply;

        try
        {
            await channel
                .BasicPublishAsync(
                    target.Exchange,
                    target.RoutingKey,
                    mandatory,
                    properties,
                    context.Envelope!.Body,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (!IsRefusal(ex))
        {
            context.Features.GetOrSet<DispatchDeliveryFeature>().MayBeDelivered = true;
            throw;
        }
    }

    // The broker says that it did not take a message when it returns it or has no exchange for it.
    private static bool IsRefusal(Exception exception)
        => exception is PublishException { IsReturn: true }
            or OperationInterruptedException
        {
            ShutdownReason: { Initiator: ShutdownInitiator.Peer, ReplyCode: Constants.NotFound }
        };

    /// <summary>
    /// Gets the routing key that a message published to the exchange of an endpoint carries.
    /// </summary>
    internal static string? GetRoutingKey(MessageEnvelope envelope)
        => envelope.Headers is not null
            && envelope.Headers.TryGet(RabbitMQMessageHeaders.RoutingKey, out var routingKey)
                ? routingKey
                : null;

    protected override void OnInitialize(
        IMessagingConfigurationContext context,
        RabbitMQDispatchEndpointConfiguration configuration)
    {
        if (configuration.ExchangeName is null && configuration.QueueName is null)
        {
            throw new InvalidOperationException("Exchange name or queue name is required");
        }
    }

    protected override void OnComplete(
        IMessagingConfigurationContext context,
        RabbitMQDispatchEndpointConfiguration configuration)
    {
        var topology = (RabbitMQMessagingTopology)Transport.Topology;
        if (configuration.ExchangeName is not null)
        {
            Exchange =
                topology.Exchanges.FirstOrDefault(e => e.Name == configuration.ExchangeName)
                ?? throw new InvalidOperationException("Exchange not found");
        }
        else if (configuration.QueueName is not null)
        {
            Queue =
                topology.Queues.FirstOrDefault(q => q.Name == configuration.QueueName)
                ?? throw new InvalidOperationException("Queue not found");
        }

        Destination =
            Exchange as TopologyResource
            ?? Queue as TopologyResource
            ?? throw new InvalidOperationException("Destination is not set");
    }

    private readonly record struct PublishTarget(CachedString Exchange, CachedString RoutingKey);
}

file static class Extensions
{
    /// <summary>
    /// The bytes that a header frame holds in addition to the properties of the message: 20 bytes of framing,
    /// 29 bytes for the sequence number header and up to 600 bytes for the trace context that the client adds.
    /// </summary>
    private const int HeaderFrameReserve = 1024;

    /// <summary>
    /// Throws when the header frame of the message can exceed the frame size of the connection. The broker
    /// closes a connection that sends such a frame, which fails every publish in flight on it.
    /// </summary>
    public static void EnsureHeadersFit(this BasicProperties properties, IConnection connection)
    {
        // A frame size of zero means that the connection has no limit.
        var frameMax = connection.FrameMax;
        if (frameMax == 0)
        {
            return;
        }

        var size = ((IAmqpWriteable)properties).GetRequiredBufferSize();
        if (size + HeaderFrameReserve > frameMax)
        {
            throw ThrowHelper.MessageHeadersTooLarge(size, HeaderFrameReserve, frameMax);
        }
    }
}
