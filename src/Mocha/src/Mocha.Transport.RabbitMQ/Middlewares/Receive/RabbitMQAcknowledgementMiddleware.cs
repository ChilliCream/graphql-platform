using Mocha.Middlewares;
using Mocha.Transport.RabbitMQ.Features;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace Mocha.Transport.RabbitMQ.Middlewares;

/// <summary>
/// Receive middleware that acknowledges a handled message and returns any other one to its queue.
/// When the topology sets a delivery limit on the queue, the return of a failed message counts against it.
/// </summary>
/// <param name="logger">The logger for a settlement that was skipped.</param>
/// <param name="queueName">The name of the queue the endpoint consumes.</param>
/// <param name="queueAddress">The address of the queue the endpoint consumes.</param>
/// <param name="broker">The broker that holds the queue.</param>
/// <param name="hasDeliveryLimit">Whether the topology sets a delivery limit on the queue.</param>
internal sealed class RabbitMQAcknowledgementMiddleware(
    RabbitMQConsumerLogger logger,
    string queueName,
    Uri queueAddress,
    string broker,
    bool hasDeliveryLimit)
{
    /// <summary>
    /// Invokes the next middleware in the pipeline and acknowledges or returns the message based on the
    /// outcome.
    /// </summary>
    /// <param name="context">The receive context containing the current message and features.</param>
    /// <param name="next">The next middleware delegate in the pipeline.</param>
    public async ValueTask InvokeAsync(IReceiveContext context, ReceiveDelegate next)
    {
        var feature = context.Features.GetOrSet<RabbitMQReceiveFeature>();
        var channel = feature.Channel;
        var eventArgs = feature.EventArgs;
        try
        {
            await next(context).ConfigureAwait(false);
        }
        catch
        {
            await TrySettleAsync(context, channel, eventArgs, ack: false).ConfigureAwait(false);
            throw;
        }

        // Once next returns the handler's work is committed, so the ack is sent without the shutdown token.
        await TrySettleAsync(context, channel, eventArgs, ack: true).ConfigureAwait(false);
    }

    private async ValueTask TrySettleAsync(
        IReceiveContext context,
        IChannel channel,
        BasicDeliverEventArgs eventArgs,
        bool ack)
    {
        if (channel.IsOpen)
        {
            try
            {
                if (ack)
                {
                    await channel
                        .BasicAckAsync(eventArgs.DeliveryTag, false, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                else if (hasDeliveryLimit && !context.CancellationToken.IsCancellationRequested)
                {
                    // RabbitMQ 4 counts a reject against the delivery limit, not a negative
                    // acknowledgement. A cancelled delivery, for example by a stopping host, did not fail.
                    await channel
                        .BasicRejectAsync(eventArgs.DeliveryTag, true, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                else
                {
                    await channel
                        .BasicNackAsync(eventArgs.DeliveryTag, false, true, CancellationToken.None)
                        .ConfigureAwait(false);
                }

                Report(context, ack ? MessageDeliveryKind.Acknowledged : MessageDeliveryKind.Released);
                return;
            }
            catch (Exception ex) when (ex is AlreadyClosedException or ObjectDisposedException)
            {
                // The channel closed after the check above.
            }
            catch (Exception ex)
            {
                Report(context, MessageDeliveryKind.SettlementFailed, ex);
                throw;
            }
        }

        // The broker delivers the message again, because the channel that held it is closed.
        Report(context, MessageDeliveryKind.Released);
        logger.SettlementSkipped(context, queueName, ack, eventArgs);
    }

    private void Report(IReceiveContext context, MessageDeliveryKind kind, Exception? error = null)
        => context.Runtime
            .GetDeliveryObservers()
            ?.Report(new(kind, context, context.Envelope, error, Address: queueAddress) { Broker = broker });

    /// <summary>
    /// Creates middleware that acknowledges handled deliveries and requeues failed deliveries.
    /// </summary>
    public static ReceiveMiddlewareConfiguration Create()
        => new(
            static (context, next) =>
            {
                var transport = (RabbitMQMessagingTransport)context.Transport;
                var endpoint = (RabbitMQReceiveEndpoint)context.Endpoint;
                var middleware = new RabbitMQAcknowledgementMiddleware(
                    transport.ConsumerManager.Logger,
                    endpoint.Queue.Name,
                    endpoint.Queue.Address,
                    transport.Broker,
                    endpoint.Queue.HasDeliveryLimit);
                return ctx => middleware.InvokeAsync(ctx, next);
            },
            "RabbitMQAcknowledgement");
}
