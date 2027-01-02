using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.RabbitMQ.Tests.Helpers;
using RabbitMQ.Client;

namespace Mocha.Transport.RabbitMQ.Tests.Behaviors;

[Collection(RabbitMQCollections.Topology)]
public sealed class DeliveryLimitTests(RabbitMQFixture fixture)
{
    public enum LimitSource
    {
        MaxDeliveryLimit,
        QueueArgument,
        TransportDefault
    }

    [Theory]
    [InlineData(LimitSource.MaxDeliveryLimit)]
    [InlineData(LimitSource.QueueArgument)]
    [InlineData(LimitSource.TransportDefault)]
    public async Task Receive_Should_DeadLetterTheMessage_When_ReturnsReachTheLimitOfTheQueue(
        LimitSource source)
    {
        // arrange
        var deliveries = 0;
        await using var vhost = await fixture.CreateVhostAsync();
        await using var bus = await StartBusAsync(
            vhost,
            () =>
            {
                Interlocked.Increment(ref deliveries);
                return true;
            },
            t =>
            {
                t.DeclareExchange("dlx").Type(RabbitMQExchangeType.Fanout);
                t.DeclareQueue("dead");
                t.DeclareBinding("dlx", "dead");
                var queue = t.DeclareQueue("orders").WithArgument("x-dead-letter-exchange", "dlx");

                if (source is LimitSource.TransportDefault)
                {
                    t.ConfigureDefaults(d =>
                    {
                        d.Queue.QueueType = RabbitMQQueueType.Quorum;
                        d.Queue.Arguments["x-delivery-limit"] = 3;
                    });
                    return;
                }

                queue.QueueType(RabbitMQQueueType.Quorum);
                if (source is LimitSource.MaxDeliveryLimit)
                {
                    queue.MaxDeliveryLimit(3);
                }
                else
                {
                    queue.WithArgument("x-delivery-limit", 3);
                }
            });
        await using var connection = await vhost.ConnectionFactory.CreateConnectionAsync(
            TestContext.Current.CancellationToken);
        await using var channel = await connection.CreateChannelAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        // act
        await channel.BasicPublishAsync(
            "",
            "orders",
            "order"u8.ToArray(),
            TestContext.Current.CancellationToken);
        await Wait.UntilAsync(
            async () => Volatile.Read(ref deliveries) > 4
                || (await vhost.Broker.GetQueueAsync("dead"))?.Ready == 1);

        // assert
        Assert.Equal(4, Volatile.Read(ref deliveries));
        var dead = await channel.BasicGetAsync("dead", true, TestContext.Current.CancellationToken);
        Assert.Equal("order", Encoding.UTF8.GetString(dead!.Body.Span));
    }

    [Theory]
    [InlineData(RabbitMQQueueType.Classic, null, null, 1, 2)]
    [InlineData(RabbitMQQueueType.Quorum, null, null, 25, 26)]
#if RABBITMQ_3
    // RabbitMQ 3 counts every return, so the limit of the policy drops the message.
    [InlineData(RabbitMQQueueType.Quorum, null, 3, 6, 4)]
    [InlineData(RabbitMQQueueType.Quorum, -1, 3, 6, 4)]
#else
    [InlineData(RabbitMQQueueType.Quorum, null, 3, 6, 7)]
    [InlineData(RabbitMQQueueType.Quorum, -1, 3, 6, 7)]
#endif
    public async Task Receive_Should_ReturnTheMessage_When_TheQueueHasNoLimitInMocha(
        string queueType,
        int? argumentLimit,
        int? policyLimit,
        int failures,
        int expectedDeliveries)
    {
        // arrange
        var deliveries = 0;
        await using var vhost = await fixture.CreateVhostAsync();
        if (policyLimit is { } limit)
        {
            await fixture.PutAsync(
                $"policies/{Uri.EscapeDataString(vhost.VhostName)}/limit",
                new Dictionary<string, object>
                {
                    ["pattern"] = "^orders$",
                    ["apply-to"] = "queues",
                    ["definition"] = new Dictionary<string, int> { ["delivery-limit"] = limit }
                });
        }

        await using var bus = await StartBusAsync(
            vhost,
            () => Interlocked.Increment(ref deliveries) <= failures,
            t =>
            {
                var queue = t.DeclareQueue("orders").QueueType(queueType);
                if (argumentLimit is { } deliveryLimit)
                {
                    queue.MaxDeliveryLimit(deliveryLimit);
                }
            });
        await using var connection = await vhost.ConnectionFactory.CreateConnectionAsync(
            TestContext.Current.CancellationToken);
        await using var channel = await connection.CreateChannelAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        // act
        await channel.BasicPublishAsync(
            "",
            "orders",
            "order"u8.ToArray(),
            TestContext.Current.CancellationToken);
        await Wait.UntilAsync(
            async () => (
                Deliveries: Volatile.Read(ref deliveries),
                (await vhost.Broker.GetQueueAsync("orders"))?.Messages),
            state => state.Deliveries >= expectedDeliveries && state.Messages == 0,
            $"{expectedDeliveries} deliveries and an empty queue");

        // assert
        Assert.Equal(expectedDeliveries, Volatile.Read(ref deliveries));
    }

    // Starts a bus that consumes the queue 'orders'. A delivery throws out of the receive pipeline
    // when fails returns true, and is acknowledged without reaching the handler otherwise.
    private static async Task<TestBus> StartBusAsync(
        VhostContext vhost,
        Func<bool> fails,
        Action<IRabbitMQMessagingTransportDescriptor> configure)
        => await new ServiceCollection()
            .AddSingleton(vhost.ConnectionFactory)
            .AddSingleton(new MessageRecorder())
            .AddMessageBus()
            .AddEventHandler<OrderCreatedHandler>()
            .AddRabbitMQ(
                t =>
                {
                    // The transport circuit breaker would pause a queue that keeps failing.
                    t.ModifyOptions(o => o.CircuitBreaker.MinimumThroughput = 100);
                    t.UseReceive(
                        new ReceiveMiddlewareConfiguration(
                            (_, _) => _ => fails()
                                ? throw new InvalidOperationException("The receive pipeline failed.")
                                : default,
                            "failing-receive"),
                        after: "RabbitMQAcknowledgement");
                    configure(t);
                    t.Queue("orders").Handler<OrderCreatedHandler>();
                })
            .BuildTestBusAsync();
}
