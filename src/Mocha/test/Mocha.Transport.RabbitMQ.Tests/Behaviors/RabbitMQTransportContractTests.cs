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

    private sealed class VirtualHostProvider(string virtualHost) : IRabbitMQConnectionProvider
    {
        public string Host => "localhost";

        public string VirtualHost => virtualHost;

        public int Port => 5672;

        public ValueTask<IConnection> CreateAsync(CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }
}
