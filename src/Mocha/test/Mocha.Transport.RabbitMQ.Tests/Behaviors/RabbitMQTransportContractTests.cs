using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.RabbitMQ.Tests.Helpers;
using RabbitMQ.Client;
using static Mocha.MessageDeliveryKind;
using static Mocha.TestHelpers.TransportContractTests;

namespace Mocha.Transport.RabbitMQ.Tests.Behaviors;

[Collection(RabbitMQCollections.Messaging)]
public sealed class RabbitMQTransportContractTests(RabbitMQFixture fixture)
{
    private const string DeliveryIdHeader = "x-mocha-delivery-id";
    private const string Queue = "contract-unconsumed";
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(60);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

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
        Assert.Equal($"/{vhost.VhostName}/q/{Queue}", enqueued.Queue);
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
            await channel.QueueDeleteAsync(Queue, cancellationToken: TestToken);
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
        Assert.Single(recorder.Of(TransportFailed));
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
        await using var consumer = await StartAsync(
            vhost,
            b => b.AddDiagnosticEventListener(consumerFacts).AddEventHandler<FirstOrderHandler>(),
            t => t.Endpoint(OrdersQueue).Handler<FirstOrderHandler>());
        await using var publisher = await StartAsync(
            vhost,
            b => b.AddDiagnosticEventListener(publisherFacts),
            t => t.ConnectionProvider(_ => new ProxiedConnectionProvider(vhost, proxy)));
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
        Assert.Equal(
            enqueued.Select(f => (f.Broker, f.Address, f.DeliveryId)),
            consumerFacts.Of(Acknowledged).Select(f => (f.Broker, f.Address, f.DeliveryId)));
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
                new SendOptions { Endpoint = new Uri($"queue:{Queue}") },
                TestToken));

    private static Task SendOrderAsync(TestBus bus)
        => DispatchAsync(
            bus,
            b => b.SendAsync(
                new OrderCreated { OrderId = "sent" },
                new SendOptions { Endpoint = new Uri($"queue:{OrdersQueue}") },
                TestToken));

    // Takes one message off the queue that nobody consumes.
    private static async Task<string?> TakeDeliveryIdAsync(VhostContext vhost)
    {
        await using var connection = await vhost.ConnectionFactory.CreateConnectionAsync(TestToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: TestToken);
        var message = await channel.BasicGetAsync(Queue, autoAck: true, TestToken);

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
