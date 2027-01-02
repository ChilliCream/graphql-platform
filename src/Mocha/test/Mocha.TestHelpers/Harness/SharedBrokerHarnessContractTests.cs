using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Testing;
using Xunit;
using static Mocha.TestHelpers.HarnessContractTests;

namespace Mocha.TestHelpers;

/// <summary>
/// The tests of the harness for two hosts that share a broker. A transport runs them through a
/// derived class that creates the broker.
/// </summary>
public abstract class SharedBrokerHarnessContractTests
{
    protected static CancellationToken TestToken => TestContext.Current.CancellationToken;

    /// <summary>
    /// Creates a broker that no other test and no other broker shares.
    /// </summary>
    protected abstract Task<ContractBroker> CreateBrokerAsync();

    protected static Task<HarnessHost> StartHostAsync(
        ContractBroker broker,
        string service,
        Action<IMessageBusHostBuilder> configure)
        => StartHostAsync(service, configure, broker.AddTransport);

    private static async Task<HarnessHost> StartHostAsync(
        string service,
        Action<IMessageBusHostBuilder> configure,
        Action<IMessageBusHostBuilder> addTransport)
    {
        var builder = new ServiceCollection().AddMessageBusTestHarness().AddMessageBus();
        builder.Host(info => info.ServiceName(service));
        configure(builder);
        addTransport(builder);
        var host = new HarnessHost(builder.Services.BuildServiceProvider(), static () => default);

        try
        {
            await host.Harness.StartAsync(TestToken).ConfigureAwait(false);
            return host;
        }
        catch
        {
            await host.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    protected static Task WaitForBothAsync(HarnessHost first, HarnessHost second)
        => MessageBusTestHarness.WaitUntilIdleAsync([first.Harness, second.Harness], TestToken);

    protected static Task PublishOrderAsync(HarnessHost host, string orderId)
        => host.RunAsync(bus => bus.PublishAsync(new OrderPlaced(orderId), TestToken));

    [Fact]
    public async Task WaitUntilIdleAsync_Should_CoverBothHops_When_TheSecondHostPublishesBack()
    {
        // arrange
        var gates = new Gates();
        var recorder = new DeliveryRecorder();
        var broker = await CreateBrokerAsync().ConfigureAwait(false);
        await using var brokerDisposal = broker.ConfigureAwait(false);
        var orders = await StartHostAsync(
                broker,
                "orders",
                builder => Handle<OrderShippedHandler>(builder, gates))
            .ConfigureAwait(false);
        await using var ordersDisposal = orders.ConfigureAwait(false);
        var payments = await StartHostAsync(
                broker,
                "payments",
                builder =>
                {
                    Handle<ShippingOrderHandler>(builder, gates);
                    builder.AddDiagnosticEventListener(recorder);
                })
            .ConfigureAwait(false);
        await using var paymentsDisposal = payments.ConfigureAwait(false);
        await PublishOrderAsync(orders, "o1").ConfigureAwait(false);
        await gates.Started("o1").WaitAsync(TestToken).ConfigureAwait(false);

        // act
        var wait = WaitForBothAsync(orders, payments);
        var completedOnTheWayThere = wait.IsCompleted;
        gates.Release("o1");
        await gates.Started("shipped o1").WaitAsync(TestToken).ConfigureAwait(false);
        await recorder
            .WaitAsync(MessageDeliveryKind.Acknowledged, 1, TestToken)
            .ConfigureAwait(false);
        var completedAfterTheWayBack = wait.IsCompleted;
        gates.Release("shipped o1");
        await wait.ConfigureAwait(false);

        // assert
        Assert.False(completedOnTheWayThere);
        Assert.False(completedAfterTheWayBack);
        Assert.Equal(["held o1", "shipped o1"], gates.Handled);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_CoverTheQueuedMessage_When_TheQueueIsBusy()
    {
        // arrange
        var gates = new Gates();
        var broker = await CreateBrokerAsync().ConfigureAwait(false);
        await using var brokerDisposal = broker.ConfigureAwait(false);
        var orders = await StartHostAsync(broker, "orders", static _ => { }).ConfigureAwait(false);
        await using var ordersDisposal = orders.ConfigureAwait(false);
        var payments = await StartHostAsync(
                broker,
                "payments",
                builder =>
                {
                    builder.AddConvention(new OneDeliveryAtATime());
                    Handle<HeldOrderHandler>(builder, gates);
                })
            .ConfigureAwait(false);
        await using var paymentsDisposal = payments.ConfigureAwait(false);
        await PublishOrderAsync(orders, "o1").ConfigureAwait(false);
        await gates.Started("o1").WaitAsync(TestToken).ConfigureAwait(false);
        await PublishOrderAsync(orders, "o2").ConfigureAwait(false);

        // act
        var wait = WaitForBothAsync(orders, payments);
        gates.Release("o1");
        await gates.Started("o2").WaitAsync(TestToken).ConfigureAwait(false);
        var completedWithTheSecondHeld = wait.IsCompleted;
        gates.Release("o2");
        await wait.ConfigureAwait(false);

        // assert
        Assert.False(completedWithTheSecondHeld);
        Assert.Equal(["held o1", "held o2"], gates.Handled);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_CoverTheSecondHop_When_ItsQueueIsBusy()
    {
        // arrange
        var gates = new Gates();
        var recorder = new DeliveryRecorder();
        var broker = await CreateBrokerAsync().ConfigureAwait(false);
        await using var brokerDisposal = broker.ConfigureAwait(false);
        var orders = await StartHostAsync(
                broker,
                "orders",
                builder =>
                {
                    builder.AddConvention(new OneDeliveryAtATime());
                    Handle<OrderShippedHandler>(builder, gates);
                })
            .ConfigureAwait(false);
        await using var ordersDisposal = orders.ConfigureAwait(false);
        var payments = await StartHostAsync(
                broker,
                "payments",
                builder =>
                {
                    Handle<ShippingOrderHandler>(builder, gates);
                    builder.AddDiagnosticEventListener(recorder);
                })
            .ConfigureAwait(false);
        await using var paymentsDisposal = payments.ConfigureAwait(false);
        await orders
            .RunAsync(bus => bus.PublishAsync(new OrderShipped("o0"), TestToken))
            .ConfigureAwait(false);
        await gates.Started("shipped o0").WaitAsync(TestToken).ConfigureAwait(false);
        await PublishOrderAsync(orders, "o1").ConfigureAwait(false);
        await gates.Started("o1").WaitAsync(TestToken).ConfigureAwait(false);

        // act
        var wait = WaitForBothAsync(orders, payments);
        gates.Release("o1");
        await recorder
            .WaitAsync(MessageDeliveryKind.Acknowledged, 1, TestToken)
            .ConfigureAwait(false);
        var completedWithTheSecondHopQueued = wait.IsCompleted;
        gates.Release("shipped o0");
        gates.Release("shipped o1");
        await wait.ConfigureAwait(false);

        // assert
        Assert.False(completedWithTheSecondHopQueued);
        Assert.Equal(["held o1", "shipped o0", "shipped o1"], gates.Handled);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_CoverTheReply_When_TheOtherHostAnswersARequest()
    {
        // arrange
        var gates = new Gates();
        var broker = await CreateBrokerAsync().ConfigureAwait(false);
        await using var brokerDisposal = broker.ConfigureAwait(false);
        var orders = await StartHostAsync(broker, "orders", static _ => { }).ConfigureAwait(false);
        await using var ordersDisposal = orders.ConfigureAwait(false);
        var payments = await StartHostAsync(
                broker,
                "payments",
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.AddRequestHandler<ChargeCardHandler>();
                })
            .ConfigureAwait(false);
        await using var paymentsDisposal = payments.ConfigureAwait(false);
        var request = orders.RunAsync(
            async bus => await bus
                .RequestAsync(new ChargeCardRequest("o1"), TestToken)
                .ConfigureAwait(false));
        await gates.Started("charge o1").WaitAsync(TestToken).ConfigureAwait(false);

        // act
        var wait = WaitForBothAsync(orders, payments);
        var completedBeforeTheReply = wait.IsCompleted;
        gates.Release("charge o1");
        await wait.ConfigureAwait(false);

        // assert
        Assert.False(completedBeforeTheReply);
        Assert.Single(orders.Harness.Requested<ChargeCardRequest>());
        Assert.Single(payments.Harness.Consumed<ChargeCardRequest>());
        Assert.Single(payments.Harness.Replied<ChargeCardResponse>());
        await request.ConfigureAwait(false);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_FailAtOnce_When_NeitherHostAnswersARequest()
    {
        // arrange
        var broker = await CreateBrokerAsync().ConfigureAwait(false);
        await using var brokerDisposal = broker.ConfigureAwait(false);
        var orders = await StartHostAsync(broker, "orders", static _ => { }).ConfigureAwait(false);
        await using var ordersDisposal = orders.ConfigureAwait(false);
        var payments = await StartHostAsync(broker, "payments", static _ => { })
            .ConfigureAwait(false);
        await using var paymentsDisposal = payments.ConfigureAwait(false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var request = orders.RunAsync(
            async bus => await bus
                .RequestAsync(new ChargeCardRequest("o1"), cancellation.Token)
                .ConfigureAwait(false));

        // act
        var error = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(() => WaitForBothAsync(orders, payments))
            .ConfigureAwait(false);

        // assert
        Assert.Equal(
            "HarnessContractTests.ChargeCardRequest was sent outside a handler, but nothing "
            + "answers it:\nno handler in 'orders' or 'payments', and no "
            + "harness.On<HarnessContractTests.ChargeCardRequest>() in this test.",
            error.Message);
        await cancellation.CancelAsync().ConfigureAwait(false);
        await Assert
            .ThrowsAnyAsync<OperationCanceledException>(() => request)
            .ConfigureAwait(false);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Return_When_TheOtherHostAnswersWithOn()
    {
        // arrange
        var broker = await CreateBrokerAsync().ConfigureAwait(false);
        await using var brokerDisposal = broker.ConfigureAwait(false);
        var orders = await StartHostAsync(broker, "orders", static _ => { }).ConfigureAwait(false);
        await using var ordersDisposal = orders.ConfigureAwait(false);
        var payments = await StartHostAsync(broker, "payments", static _ => { })
            .ConfigureAwait(false);
        await using var paymentsDisposal = payments.ConfigureAwait(false);
        payments.Harness.On<ChargeCardRequest>().Reply(new ChargeCardResponse("o1"));
        ChargeCardResponse? response = null;
        var request = orders.RunAsync(
            async bus => response = await bus
                .RequestAsync(new ChargeCardRequest("o1"), TestToken)
                .ConfigureAwait(false));

        // act
        await WaitForBothAsync(orders, payments).ConfigureAwait(false);

        // assert
        await request.ConfigureAwait(false);
        Assert.Equal(new ChargeCardResponse("o1"), response);
        Assert.Single(orders.Harness.Requested<ChargeCardRequest>());
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_LetBothBeRead_When_TheOtherHostNeverReplies()
    {
        // arrange
        var gates = new Gates();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var broker = await CreateBrokerAsync().ConfigureAwait(false);
        await using var brokerDisposal = broker.ConfigureAwait(false);
        var orders = await StartHostAsync(
                broker,
                "orders",
                builder =>
                {
                    builder.Services.AddSingleton<TimeProvider>(clock);
                    Handle<ChargingOrderHandler>(builder, gates);
                })
            .ConfigureAwait(false);
        await using var ordersDisposal = orders.ConfigureAwait(false);
        var payments = await StartHostAsync(
                broker,
                "payments",
                builder => builder.Services.AddSingleton<TimeProvider>(clock))
            .ConfigureAwait(false);
        await using var paymentsDisposal = payments.ConfigureAwait(false);
        payments.Harness.On<ChargeCardRequest>().NeverReply();
        gates.Release("o1");
        await PublishOrderAsync(orders, "o1").ConfigureAwait(false);

        // act
        await WaitForBothAsync(orders, payments).ConfigureAwait(false);

        // assert
        Assert.Single(orders.Harness.Requested<ChargeCardRequest>());
        // The reset of the other host does not make the waiting handler busy again.
        await payments.Harness.ResetAsync(TestToken).ConfigureAwait(false);
        var next = WaitForBothAsync(orders, payments);
        Assert.True(next.IsCompletedSuccessfully);
        await gates.CancelRequestsAsync().ConfigureAwait(false);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WaitUntilIdleAsync_Should_Return_When_BothHostsWereReset(bool ordersFirst)
    {
        // arrange
        var gates = new Gates();
        var broker = await CreateBrokerAsync().ConfigureAwait(false);
        await using var brokerDisposal = broker.ConfigureAwait(false);
        var orders = await StartHostAsync(broker, "orders", static _ => { }).ConfigureAwait(false);
        await using var ordersDisposal = orders.ConfigureAwait(false);
        var payments = await StartHostAsync(
                broker,
                "payments",
                builder =>
                {
                    builder.AddConvention(new OneDeliveryAtATime());
                    Handle<HeldOrderHandler>(builder, gates);
                })
            .ConfigureAwait(false);
        await using var paymentsDisposal = payments.ConfigureAwait(false);
        // A running handler and a message that is queued behind it.
        await PublishOrderAsync(orders, "o1").ConfigureAwait(false);
        await gates.Started("o1").WaitAsync(TestToken).ConfigureAwait(false);
        await PublishOrderAsync(orders, "o2").ConfigureAwait(false);
        var (first, second) = ordersFirst ? (orders, payments) : (payments, orders);

        // act
        await first.Harness.ResetAsync(TestToken).ConfigureAwait(false);
        await second.Harness.ResetAsync(TestToken).ConfigureAwait(false);

        // assert
        var next = WaitForBothAsync(orders, payments);
        Assert.True(next.IsCompletedSuccessfully);
        gates.Release("o3");
        await PublishOrderAsync(orders, "o3").ConfigureAwait(false);
        await WaitForBothAsync(orders, payments).ConfigureAwait(false);
        Assert.Equal(["held o3"], gates.Handled);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Return_When_OnlyTheReceiverWasReset()
    {
        // arrange
        var gates = new Gates();
        var broker = await CreateBrokerAsync().ConfigureAwait(false);
        await using var brokerDisposal = broker.ConfigureAwait(false);
        var orders = await StartHostAsync(broker, "orders", static _ => { }).ConfigureAwait(false);
        await using var ordersDisposal = orders.ConfigureAwait(false);
        var payments = await StartHostAsync(
                broker,
                "payments",
                builder => Handle<HeldOrderHandler>(builder, gates))
            .ConfigureAwait(false);
        await using var paymentsDisposal = payments.ConfigureAwait(false);
        gates.Release("o1");
        await PublishOrderAsync(orders, "o1").ConfigureAwait(false);
        await WaitForBothAsync(orders, payments).ConfigureAwait(false);

        // act
        await payments.Harness.ResetAsync(TestToken).ConfigureAwait(false);
        var next = WaitForBothAsync(orders, payments);

        // assert
        Assert.True(next.IsCompletedSuccessfully);
        await next.ConfigureAwait(false);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_CountNothingAcross_When_TheHostsUseTwoBrokers()
    {
        // arrange
        var gates = new Gates();
        var sent = new DeliveryRecorder();
        var consumed = new DeliveryRecorder();
        var ordersBroker = await CreateBrokerAsync().ConfigureAwait(false);
        await using var ordersBrokerDisposal = ordersBroker.ConfigureAwait(false);
        var paymentsBroker = await CreateBrokerAsync().ConfigureAwait(false);
        await using var paymentsBrokerDisposal = paymentsBroker.ConfigureAwait(false);
        // A host that stops leaves its queue behind, so the broker of the sender has one with the
        // address that the payments host consumes on its own broker.
        var former = await StartHostAsync(
                ordersBroker,
                "payments",
                builder => Handle<OrderShippedHandler>(builder, gates))
            .ConfigureAwait(false);
        await former.DisposeAsync().ConfigureAwait(false);
        var orders = await StartHostAsync(
                ordersBroker,
                "orders",
                builder => builder.AddDiagnosticEventListener(sent))
            .ConfigureAwait(false);
        await using var ordersDisposal = orders.ConfigureAwait(false);
        var payments = await StartHostAsync(
                paymentsBroker,
                "payments",
                builder =>
                {
                    Handle<OrderShippedHandler>(builder, gates);
                    builder.AddDiagnosticEventListener(consumed);
                })
            .ConfigureAwait(false);
        await using var paymentsDisposal = payments.ConfigureAwait(false);
        await orders
            .RunAsync(bus => bus.PublishAsync(new OrderShipped("o1"), TestToken))
            .ConfigureAwait(false);

        // act
        var wait = WaitForBothAsync(orders, payments);

        // assert
        Assert.True(wait.IsCompletedSuccessfully);
        Assert.Equal("Nothing was recorded.", payments.Harness.ToString());
        var queue = Assert.Single(sent.Of(MessageDeliveryKind.Enqueued)).Address;
        Assert.Contains(consumed.Of(MessageDeliveryKind.ReceiverStarted), f => f.Address == queue);
    }

    [Theory]
    [InlineData("_error")]
    [InlineData("_skipped")]
    public async Task WaitUntilIdleAsync_Should_CoverTheMovedMessage_When_OnlyTheOtherHostReadsIt(
        string suffix)
    {
        // arrange
        var isSkipped = suffix == "_skipped";
        var moved = new ConcurrentQueue<string>();
        var recorder = new DeliveryRecorder();
        using var hold = new HoldFirstAcknowledgement();
        var broker = await CreateBrokerAsync().ConfigureAwait(false);
        await using var brokerDisposal = broker.ConfigureAwait(false);
        var orders = await StartHostAsync(
                broker,
                "orders",
                builder =>
                {
                    builder.AddDiagnosticEventListener(recorder);

                    // The queue has a handler, but not one for a skipped order.
                    if (isSkipped)
                    {
                        Handle<OrderShippedHandler>(builder, new Gates());
                    }
                    else
                    {
                        builder.AddEventHandler<RejectingOrderHandler>();
                    }
                })
            .ConfigureAwait(false);
        await using var ordersDisposal = orders.ConfigureAwait(false);
        var queue = orders.Services
            .GetRequiredService<IMessagingRuntime>()
            .Transports
            .Single()
            .ReceiveEndpoints
            .Single(e => e.Kind == ReceiveEndpointKind.Default)
            .Source
            .Address;
        var billing = await StartHostAsync(
                "billing",
                builder =>
                {
                    builder.Services.AddSingleton(moved);
                    builder.AddDiagnosticEventListener(hold);
                    builder.AddConvention(new OneDeliveryAtATime());
                    builder.AddConsumer<MovedOrderConsumer>();
                },
                builder => broker.AddTransportConsuming(builder, queue.Segments[^1] + suffix))
            .ConfigureAwait(false);
        await using var billingDisposal = billing.ConfigureAwait(false);

        Task MoveOrderAsync(string orderId)
            => isSkipped
                ? orders.RunAsync(
                    bus => bus.SendAsync(
                        new OrderPlaced(orderId),
                        new SendOptions { Endpoint = queue },
                        TestToken))
                : PublishOrderAsync(orders, orderId);

        await MoveOrderAsync("o1").ConfigureAwait(false);
        // The other host has handled the first one and takes no further message until released.
        await hold.Held.ConfigureAwait(false);
        await MoveOrderAsync("o2").ConfigureAwait(false);
        await recorder
            .WaitAsync(MessageDeliveryKind.Acknowledged, queue.AbsolutePath, 2, TestToken)
            .ConfigureAwait(false);

        // act
        var wait = WaitForBothAsync(orders, billing);
        var completedWithTheMovedMessageQueued = wait.IsCompleted;
        hold.Release();
        await wait.ConfigureAwait(false);

        // assert
        Assert.False(completedWithTheMovedMessageQueued);
        Assert.Equal(["o1", "o2"], moved);
    }

    private static void Handle<THandler>(IMessageBusHostBuilder builder, Gates gates)
        where THandler : class, IEventHandler
    {
        builder.Services.AddSingleton(gates);
        builder.AddEventHandler<THandler>();
    }

    public sealed class RejectingOrderHandler : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
            => throw new InvalidOperationException("rejected");
    }

    public sealed class MovedOrderConsumer(ConcurrentQueue<string> moved) : IConsumer<OrderPlaced>
    {
        public ValueTask ConsumeAsync(IConsumeContext<OrderPlaced> context)
        {
            moved.Enqueue(context.Message.OrderId);
            return default;
        }
    }

    // Blocks the receive endpoint after its first acknowledgement, so that it reads no further.
    private sealed class HoldFirstAcknowledgement
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver, IDisposable
    {
        private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(60);

        private readonly TaskCompletionSource _held =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly ManualResetEventSlim _released = new();
        private int _isHolding;

        public Task Held => _held.Task.WaitAsync(s_timeout, TestToken);

        public void Release() => _released.Set();

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.Acknowledged
                && Interlocked.Exchange(ref _isHolding, 1) == 0)
            {
                _held.SetResult();
                _released.Wait(s_timeout, TestToken);
            }
        }

        public void Dispose()
        {
            _released.Set();
            _released.Dispose();
        }
    }
}
