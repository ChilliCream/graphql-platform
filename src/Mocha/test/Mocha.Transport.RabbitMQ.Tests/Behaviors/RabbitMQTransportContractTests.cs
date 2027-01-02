using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.RabbitMQ.Tests.Helpers;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using static Mocha.MessageDeliveryKind;

namespace Mocha.Transport.RabbitMQ.Tests.Behaviors;

[Collection(RabbitMQCollections.Messaging)]
public sealed class RabbitMQTransportContractTests(RabbitMQFixture fixture) : TransportContractTests
{
    private const string DeliveryIdHeader = "x-mocha-delivery-id";
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(60);
    private int _buses;

    protected override bool CopiesShareDeliveryId => true;

    protected override string? MissingRedelivery
        => "The RabbitMQ transport does not implement ReceiveEndpoint.RedeliverAsync.";

    protected override async Task<ContractBus> CreateBusAsync(
        ContractTopology topology,
        Action<IMessageBusHostBuilder> configure)
    {
        // Each bus of a test has a virtual host of its own.
        var vhost = await fixture.CreateVhostAsync($"contract{++_buses}");
        var builder = new ServiceCollection()
            .AddSingleton(vhost.ConnectionFactory)
            .AddMessageBus();
        configure(builder);
        builder.AddRabbitMQ(t => Configure(t, topology));

        return new ContractBus(builder.Services.BuildServiceProvider(), vhost.DisposeAsync);
    }

    [Theory]
    [InlineData("x-consistent-hash", null)]
    [InlineData(RabbitMQExchangeType.Topic, "unrouted")]
    public void ReportsQueueDeliveries_Should_BeFalse_When_TheQueuesOfAnExchangeCannotBeTold(
        string type,
        string? alternateExchange)
    {
        // arrange
        var builder = new ServiceCollection()
            .AddMessageBus()
            .AddRabbitMQ(
                t =>
                {
                    t.ConnectionProvider(_ => new VirtualHostProvider("/"));
                    var exchange = t.DeclareExchange("orders").Type(type);
                    if (alternateExchange is not null)
                    {
                        exchange.AlternateExchange(alternateExchange);
                    }
                });

        // act
        var runtime = builder.BuildRuntime();

        // assert
        var transport = runtime.Transports.OfType<RabbitMQMessagingTransport>().Single();
        Assert.False(transport.ReportsQueueDeliveries);
    }

    [Fact]
    public async Task PublishAsync_Should_ReportOneIdAtTwoQueues_When_TwoQueuesSubscribe()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        await using var vhost = await fixture.CreateVhostAsync();
        await using var bus = await StartAsync(
            vhost,
            b => b
                .AddDiagnosticEventListener(recorder)
                .AddEventHandler<FirstOrderHandler>()
                .AddEventHandler<SecondOrderHandler>());

        // act
        await DispatchAsync(
            bus,
            b => b.PublishAsync(new OrderCreated { OrderId = "fan-out" }, TestToken));

        // assert
        var enqueued = recorder.Of(Enqueued);
        var sent = recorder.Of(TransportSent).Single();
        Assert.Equal(2, enqueued.Select(f => f.Address).Distinct().Count());
        Assert.Equal(
            [(sent.DeliveryId, sent.Broker)],
            enqueued.Select(f => (f.DeliveryId, f.Broker)).Distinct());
        Assert.True(Guid.TryParseExact(sent.DeliveryId, "D", out _));
        Assert.Null(sent.Address);
        Assert.True(enqueued.Max(f => f.Sequence) < sent.Sequence);
    }

    [Fact]
    public async Task SendAsync_Should_CarryTheIdOfItsReport_When_SomebodyObserves()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        await using var vhost = await fixture.CreateVhostAsync();
        await using var bus = await StartAsync(vhost, b => b.AddDiagnosticEventListener(recorder));

        // act
        await SendAsync(bus);

        // assert
        var enqueued = Assert.Single(recorder.Of(Enqueued));
        Assert.Equal($"/q/{UnconsumedQueue}", enqueued.Queue);
        Assert.Equal(enqueued.DeliveryId, await TakeDeliveryIdAsync(vhost));
    }

    [Fact]
    public async Task SendAsync_Should_SendNoDeliveryIdHeader_When_NobodyObserves()
    {
        // arrange
        await using var vhost = await fixture.CreateVhostAsync();
        await using var bus = await StartAsync(vhost, _ => { });

        // act
        await SendAsync(bus);

        // assert
        Assert.Null(await TakeDeliveryIdAsync(vhost));
    }

    [Fact]
    public async Task SendAsync_Should_ReportOneCopyPerSend_When_ADeletedQueueIsDeclaredAgain()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        await using var vhost = await fixture.CreateVhostAsync();
        await using var bus = await StartAsync(vhost, b => b.AddDiagnosticEventListener(recorder));
        await SendAsync(bus);
        await using (var connection = await vhost.ConnectionFactory.CreateConnectionAsync(TestToken))
        {
            await using var channel = await connection.CreateChannelAsync(
                cancellationToken: TestToken);
            await channel.QueueDeleteAsync(UnconsumedQueue, cancellationToken: TestToken);
        }

        // act
        // The broker returns the first publish of this send, and takes the second one.
        await SendAsync(bus);

        // assert
        var enqueued = recorder.Of(Enqueued);
        Assert.Equal(2, enqueued.Count);
        Assert.Equal(enqueued[1].DeliveryId, await TakeDeliveryIdAsync(vhost));
        Assert.Empty(recorder.Of(TransportFailed));
    }

    [Fact]
    public async Task SendAsync_Should_ReportNoEnqueued_When_TheBrokerReturnsTheMessage()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        await using var vhost = await fixture.CreateVhostAsync();
        await using var bus = await StartAsync(
            vhost,
            b => b.AddDiagnosticEventListener(recorder),
            t => t.DeclareQueue("missing").AutoProvision(false));

        // act
        var send = () => DispatchAsync(
            bus,
            b => b.SendAsync(
                new ProcessPayment { OrderId = "returned", Amount = 1 },
                new SendOptions { Endpoint = new Uri("queue:missing") },
                TestToken));

        // assert
        await Assert.ThrowsAsync<InvalidOperationException>(send);
        Assert.False(Assert.Single(recorder.Of(TransportFailed)).MayBeDelivered);
        Assert.Empty(recorder.Of(Enqueued, TransportSent));
    }

    [Fact]
    public async Task SendAsync_Should_NameOneCopyOnBothHosts_When_TheAckComesBeforeTheConfirm()
    {
        // arrange
        var publisherFacts = new DeliveryRecorder();
        var consumerFacts = new DeliveryRecorder();
        await using var vhost = await fixture.CreateVhostAsync();
        await using var proxy = new TcpProxy(
            vhost.ConnectionSettings.HostName,
            vhost.ConnectionSettings.Port);
        await using var consumer = await StartConsumerAsync(vhost, consumerFacts);
        await using var publisher = await StartProxiedAsync(vhost, proxy, publisherFacts);
        // The first send opens the channel and declares the queue, which need answers of the broker.
        await SendOrderAsync(publisher);

        // act
        proxy.HoldReplies();
        var send = SendOrderAsync(publisher);
        await consumerFacts.WaitAsync(Acknowledged, 2, TestToken);
        var whileRunning = (
            publisherFacts.Of(TransportSending).Count,
            publisherFacts.Of(Enqueued).Count,
            publisherFacts.Of(TransportSent).Count);
        proxy.ReleaseReplies();
        await send;

        // assert
        var enqueued = publisherFacts.Of(Enqueued);
        Assert.Equal((2, 1, 1), whileRunning);
        // The consumer can settle the second message before the first.
        Assert.Equal(
            enqueued.OrderBy(f => f.DeliveryId).Select(f => (f.Broker, f.Address, f.DeliveryId)),
            consumerFacts
                .Of(Acknowledged)
                .OrderBy(f => f.DeliveryId)
                .Select(f => (f.Broker, f.Address, f.DeliveryId)));
        Assert.Contains(consumerFacts.Of(ReceiverStarted), f => f.Address == enqueued[0].Address);
    }

    [Fact]
    public async Task Receive_Should_ReportOneCopyTwice_When_TheConnectionClosesWhileTheHandlerRuns()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var held = new HeldHandler(recorder);
        await using var vhost = await fixture.CreateVhostAsync();
        await using var bus = await StartAsync(
            vhost,
            b =>
            {
                b.Services.AddSingleton(held);
                b.AddDiagnosticEventListener(recorder).AddEventHandler<HeldOrderHandler>();
            });
        var started = recorder.Of(ReceiverStarted).Count;
        await DispatchAsync(
            bus,
            b => b.PublishAsync(new OrderCreated { OrderId = "held" }, TestToken));
        await held.Entered.Task.WaitAsync(s_timeout, TestToken);

        // act
        await vhost.Faults.CloseConnectionsAsync();
        await recorder.WaitAsync(Acknowledged, 1, TestToken);

        // assert
        var copy = Assert.Single(recorder.Of(Enqueued));
        Assert.Equal(
            [(Released, copy.Address, copy.DeliveryId), (Acknowledged, copy.Address, copy.DeliveryId)],
            recorder.Of(Released, Acknowledged).Select(f => (f.Kind, f.Address, f.DeliveryId)));
        Assert.Equal(started, recorder.Of(ReceiverStarted).Count);
        Assert.Empty(recorder.Of(ReceiverStopped));
    }

    [Fact]
    public async Task SendAsync_Should_SayTheMessageWasNotDelivered_When_TheExchangeIsMissing()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        await using var vhost = await fixture.CreateVhostAsync();
        await using var bus = await StartAsync(
            vhost,
            b => b.AddDiagnosticEventListener(recorder),
            t => t.DeclareExchange("missing").AutoProvision(false));

        // act
        var send = () => DispatchAsync(
            bus,
            b => b.SendAsync(
                new ProcessPayment { OrderId = "missing", Amount = 1 },
                new SendOptions { Endpoint = new Uri("exchange:missing") },
                TestToken));

        // assert
        await Assert.ThrowsAnyAsync<OperationInterruptedException>(send);
        Assert.False(Assert.Single(recorder.Of(TransportFailed)).MayBeDelivered);
    }

    [Fact]
    public async Task SendAsync_Should_SayTheMessageWasNotDelivered_When_ItsHeadersAreTooLarge()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        await using var vhost = await fixture.CreateVhostAsync();
        await using var bus = await StartAsync(vhost, b => b.AddDiagnosticEventListener(recorder));

        // act
        var send = () => DispatchAsync(
            bus,
            b => b.SendAsync(
                new ProcessPayment { OrderId = "large", Amount = 1 },
                new SendOptions
                {
                    Endpoint = new Uri($"queue:{UnconsumedQueue}"),
                    Headers = new() { ["x-big"] = new string('x', 200_000) }
                },
                TestToken));

        // assert
        await Assert.ThrowsAsync<InvalidOperationException>(send);
        Assert.False(Assert.Single(recorder.Of(TransportFailed)).MayBeDelivered);
    }

    [Fact]
    public async Task SendAsync_Should_SayTheMessageMayBeDelivered_When_TheBrokerRefusesIt()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        await using var vhost = await fixture.CreateVhostAsync();
        // A full classic queue refuses the next publish.
        await using var bus = await StartAsync(
            vhost,
            b => b.AddDiagnosticEventListener(recorder),
            t => t
                .DeclareQueue(UnconsumedQueue)
                .WithArgument("x-queue-type", "classic")
                .WithArgument("x-max-length", 1)
                .WithArgument("x-overflow", "reject-publish"));
        await SendAsync(bus);

        // act
        var send = () => SendAsync(bus);

        // assert
        await Assert.ThrowsAsync<PublishException>(send);
        Assert.True(Assert.Single(recorder.Of(TransportFailed)).MayBeDelivered);
        Assert.Single(recorder.Of(Enqueued));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SendAsync_Should_SayTheMessageMayBeDelivered_When_TheConfirmIsLost(
        bool isCancelled)
    {
        // arrange
        var publisherFacts = new DeliveryRecorder();
        var consumerFacts = new DeliveryRecorder();
        await using var vhost = await fixture.CreateVhostAsync();
        await using var proxy = new TcpProxy(
            vhost.ConnectionSettings.HostName,
            vhost.ConnectionSettings.Port);
        await using var consumer = await StartConsumerAsync(vhost, consumerFacts);
        await using var publisher = await StartProxiedAsync(vhost, proxy, publisherFacts);
        await SendOrderAsync(publisher);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);

        // act
        proxy.HoldReplies();
        var send = SendOrderAsync(publisher, cancellation.Token);
        await consumerFacts.WaitAsync(Acknowledged, 2, TestToken);
        if (isCancelled)
        {
            await cancellation.CancelAsync();
        }
        else
        {
            proxy.DropConnections();
        }

        proxy.ReleaseReplies();
        var error = await Record.ExceptionAsync(() => send);

        // assert
        Assert.NotNull(error);
        Assert.True(Assert.Single(publisherFacts.Of(TransportFailed)).MayBeDelivered);
    }

    [Fact]
    public async Task Receive_Should_SayTheIdWasCreatedOnReceive_When_TheMessageCameWithoutOne()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        await using var vhost = await fixture.CreateVhostAsync();
        await using var consumer = await StartConsumerAsync(vhost, recorder);
        await using var unobserved = await StartAsync(vhost, _ => { });
        await using var observed = await StartAsync(
            vhost,
            b => b.AddDiagnosticEventListener(new DeliveryRecorder()));

        // act
        await SendOrderAsync(unobserved);
        await recorder.WaitAsync(Acknowledged, 1, TestToken);
        await SendOrderAsync(observed);
        await recorder.WaitAsync(Acknowledged, 2, TestToken);

        // assert
        var reports = recorder.Of(HandlerStarted, Acknowledged);
        Assert.Equal(
            [(HandlerStarted, true), (Acknowledged, true), (HandlerStarted, false), (Acknowledged, false)],
            reports.Select(f => (f.Kind, f.IsDeliveryIdCreatedOnReceive)));
        Assert.True(Guid.TryParseExact(reports[0].DeliveryId, "D", out _));
        Assert.Equal(reports[0].DeliveryId, reports[1].DeliveryId);
    }

    [Theory]
    [InlineData("/", "rabbitmq://localhost:5672/%2F")]
    [InlineData("orders", "rabbitmq://localhost:5672/orders")]
    [InlineData("a/b", "rabbitmq://localhost:5672/a%2Fb")]
    [InlineData("a%2Fb", "rabbitmq://localhost:5672/a%252Fb")]
    [InlineData("user:secret@b?c#d", "rabbitmq://localhost:5672/user%3Asecret%40b%3Fc%23d")]
    public void Broker_Should_EscapeTheVirtualHost_When_ItHoldsSpecialCharacters(
        string virtualHost,
        string expected)
    {
        // arrange
        var builder = new ServiceCollection()
            .AddMessageBus()
            .AddRabbitMQ(t => t.ConnectionProvider(_ => new VirtualHostProvider(virtualHost)));

        // act
        var runtime = builder.BuildRuntime();

        // assert
        var transport = runtime.Transports.OfType<RabbitMQMessagingTransport>().Single();
        Assert.Equal(expected, transport.Broker);
    }

    private static void Configure(
        IRabbitMQMessagingTransportDescriptor transport,
        ContractTopology topology)
    {
        switch (topology)
        {
            case ContractTopology.Conventions:
                break;

            case ContractTopology.UnconsumedQueue:
                transport.DeclareQueue(UnconsumedQueue);
                transport
                    .DispatchEndpoint("contract-unconsumed-dispatch")
                    .ToQueue(UnconsumedQueue)
                    .Send<ProcessPayment>();
                break;

            case ContractTopology.UnhandledMessage:
                transport.Endpoint(OrdersQueue).Handler<FirstOrderHandler>();
                transport
                    .DispatchEndpoint("contract-unhandled-dispatch")
                    .ToQueue(OrdersQueue)
                    .Send<ProcessPayment>();
                break;

            case ContractTopology.NoErrorQueue:
                transport.Endpoint(OrdersQueue).Handler<FailingOrderHandler>().DisableFaultEndpoint();
                break;

            case ContractTopology.UnconsumedErrorQueue:
                transport.Endpoint(OrdersQueue).Handler<FailingOrderHandler>();
                break;

            case ContractTopology.ConsumedErrorQueue:
                transport.Endpoint(OrdersQueue).Handler<FailingOrderHandler>();
                transport
                    .Queue(OrdersErrorQueue)
                    .Kind(ReceiveEndpointKind.Error)
                    .Consumer<OrderErrorConsumer>();
                break;

            case ContractTopology.SharedQueue:
                transport
                    .Endpoint(OrdersQueue)
                    .Handler<FirstOrderHandler>()
                    .Handler<OutageOrderHandler>();
                transport
                    .Queue(OrdersErrorQueue)
                    .Kind(ReceiveEndpointKind.Error)
                    .Consumer<OrderErrorConsumer>();
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(topology), topology, null);
        }
    }

    private static Task<TestBus> StartAsync(
        VhostContext vhost,
        Action<IMessageBusHostBuilder> configure,
        Action<IRabbitMQMessagingTransportDescriptor>? configureTransport = null)
    {
        var builder = new ServiceCollection()
            .AddSingleton(vhost.ConnectionFactory)
            .AddMessageBus();
        configure(builder);

        return builder.AddRabbitMQ(configureTransport ?? (_ => { })).BuildTestBusAsync();
    }

    private static Task<TestBus> StartConsumerAsync(VhostContext vhost, DeliveryRecorder recorder)
        => StartAsync(
            vhost,
            b => b.AddDiagnosticEventListener(recorder).AddEventHandler<FirstOrderHandler>(),
            t => t.Endpoint(OrdersQueue).Handler<FirstOrderHandler>());

    private static Task<TestBus> StartProxiedAsync(
        VhostContext vhost,
        TcpProxy proxy,
        DeliveryRecorder recorder)
        => StartAsync(
            vhost,
            b => b.AddDiagnosticEventListener(recorder),
            t => t.ConnectionProvider(_ => new ProxiedConnectionProvider(vhost, proxy)));

    private static async Task DispatchAsync(TestBus bus, Func<IMessageBus, ValueTask> dispatch)
    {
        await using var scope = bus.Provider.CreateAsyncScope();
        await dispatch(scope.ServiceProvider.GetRequiredService<IMessageBus>());
    }

    private static Task SendAsync(TestBus bus)
        => DispatchAsync(
            bus,
            b => b.SendAsync(
                new ProcessPayment { OrderId = "unconsumed", Amount = 1 },
                new SendOptions { Endpoint = new Uri($"queue:{UnconsumedQueue}") },
                TestToken));

    private static Task SendOrderAsync(TestBus bus, CancellationToken? cancellationToken = null)
        => DispatchAsync(
            bus,
            b => b.SendAsync(
                new OrderCreated { OrderId = "sent" },
                new SendOptions { Endpoint = new Uri($"queue:{OrdersQueue}") },
                cancellationToken ?? TestToken));

    // Takes one message off the queue that nobody consumes.
    private static async Task<string?> TakeDeliveryIdAsync(VhostContext vhost)
    {
        await using var connection = await vhost.ConnectionFactory.CreateConnectionAsync(TestToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: TestToken);
        var message = await channel.BasicGetAsync(UnconsumedQueue, autoAck: true, TestToken);

        return message!.BasicProperties.Headers!.TryGetValue(DeliveryIdHeader, out var id)
            ? Encoding.UTF8.GetString((byte[])id!)
            : null;
    }

    public sealed class HeldHandler(DeliveryRecorder recorder)
    {
        private int _runs;

        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask HandleAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _runs) == 1)
            {
                // The token is cancelled when the channel of the delivery is lost.
                Entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            await recorder.WaitAsync(Released, 1, cancellationToken);
        }
    }

    public sealed class HeldOrderHandler(HeldHandler held) : IEventHandler<OrderCreated>
    {
        public ValueTask HandleAsync(OrderCreated message, CancellationToken cancellationToken)
            => held.HandleAsync(cancellationToken);
    }

    // Connects through the proxy and names the broker itself, so that both hosts report the same broker.
    private sealed class ProxiedConnectionProvider(VhostContext vhost, TcpProxy proxy)
        : IRabbitMQConnectionProvider
    {
        public string Host => vhost.ConnectionSettings.HostName;

        public string VirtualHost => vhost.VhostName;

        public int Port => vhost.ConnectionSettings.Port;

        public async ValueTask<IConnection> CreateAsync(CancellationToken cancellationToken)
        {
            var factory = new ConnectionFactory
            {
                Uri = vhost.ConnectionSettings.Uri,
                VirtualHost = vhost.VhostName,
                HostName = IPAddress.Loopback.ToString(),
                Port = proxy.Port
            };

            return await factory.CreateConnectionAsync(cancellationToken);
        }
    }

    private sealed class VirtualHostProvider(string virtualHost) : IRabbitMQConnectionProvider
    {
        public string Host => "localhost";

        public string VirtualHost => virtualHost;

        public int Port => 5672;

        public ValueTask<IConnection> CreateAsync(CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }
}
