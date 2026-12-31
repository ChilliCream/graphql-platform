using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using static Mocha.MessageDeliveryKind;

namespace Mocha.TestHelpers;

public enum ContractTopology
{
    Conventions,
    UnconsumedQueue,
    UnhandledMessage,
    NoErrorQueue,
    UnconsumedErrorQueue,
    ConsumedErrorQueue,
    ReturningHandlerErrorQueue
}

public sealed class ContractBus(ServiceProvider provider, Func<ValueTask> cleanup) : IAsyncDisposable
{
    public MessagingRuntime Runtime { get; } =
        (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();

    public IServiceProvider Services => provider;

    public MessagingTransport Transport => Runtime.Transports.Single();

    public Uri ReplyQueue => Transport.ReplyReceiveEndpoint!.Source.Address;

    public Uri[] ConsumedQueues
        => [.. Transport.ReceiveEndpoints.Select(e => e.Source.Address).Order(AddressOrder)];

    public static IComparer<Uri> AddressOrder { get; } =
        Comparer<Uri>.Create(static (x, y) => string.CompareOrdinal(x.AbsoluteUri, y.AbsoluteUri));

    public async Task DispatchAsync(Func<IMessageBus, ValueTask> dispatch)
    {
        var scope = provider.CreateAsyncScope();
        await using var scopeDisposal = scope.ConfigureAwait(false);
        await dispatch(scope.ServiceProvider.GetRequiredService<IMessageBus>()).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await provider.DisposeAsync().ConfigureAwait(false);
        await cleanup().ConfigureAwait(false);
    }
}

public abstract class TransportContractTests
{
    public const string OrdersQueue = "contract-orders";
    public const string OrdersErrorQueue = "contract-orders_error";
    public const string UnconsumedQueue = "contract-unconsumed";

    protected static CancellationToken TestToken => TestContext.Current.CancellationToken;

    protected abstract Task<ContractBus> CreateBusAsync(
        ContractTopology topology,
        Action<IMessageBusHostBuilder> configure);

    /// <summary>
    /// Creates the clock that the transport follows, or <c>null</c> when the time comes from the broker.
    /// </summary>
    protected virtual FakeTimeProvider? CreateClock() => null;

    protected async Task<ContractBus> StartBusAsync(
        DeliveryRecorder recorder,
        ContractTopology topology,
        Action<IMessageBusHostBuilder> configure)
    {
        var bus = await CreateBusAsync(
            topology,
            builder =>
            {
                builder.AddDiagnosticEventListener(recorder);
                configure(builder);
            }).ConfigureAwait(false);

        try
        {
            await bus.Runtime.StartAsync(TestToken).ConfigureAwait(false);

            var schedulers = bus.Services.GetMessagingHostedServices(MessagingWorkers.Scheduler);

            foreach (var worker in schedulers)
            {
                await worker.StartAsync(TestToken).ConfigureAwait(false);
            }

            return bus;
        }
        catch
        {
            await bus.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    [Fact]
    public async Task ReportsQueueDeliveries_Should_BeTrue_When_TransportDeclaresTheContract()
    {
        // arrange
        var recorder = new DeliveryRecorder();

        // act
        var bus = await StartBusAsync(
            recorder,
            ContractTopology.Conventions,
            b => b.AddEventHandler<FirstOrderHandler>()).ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);

        // assert
        Assert.True(bus.Transport.ReportsQueueDeliveries);
    }

    [Fact]
    public async Task StartAsync_Should_ReportReceiverStartedOncePerReceiveEndpoint_When_RuntimeStarts()
    {
        // arrange
        var recorder = new DeliveryRecorder();

        // act
        var bus = await StartBusAsync(
            recorder,
            ContractTopology.Conventions,
            b => b.AddEventHandler<FirstOrderHandler>().AddRequestHandler<PaymentHandler>())
            .ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);

        // assert
        var started = recorder.Of(ReceiverStarted).Select(f => f.Address!).Order(ContractBus.AddressOrder);
        Assert.Equal(bus.ConsumedQueues, started);
        Assert.Equal(3, bus.ConsumedQueues.Length);
        Assert.Contains(bus.ReplyQueue, bus.ConsumedQueues);
        Assert.Empty(recorder.Of(ReceiverStopped));
    }

    [Fact]
    public async Task StopAsync_Should_ReportReceiverStoppedOncePerReceiveEndpoint_When_RuntimeStops()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var bus = await StartBusAsync(
            recorder,
            ContractTopology.Conventions,
            b => b.AddEventHandler<FirstOrderHandler>().AddRequestHandler<PaymentHandler>())
            .ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);

        // act
        await bus.Runtime.StopAsync(TestToken).ConfigureAwait(false);

        // assert
        var stopped = recorder.Of(ReceiverStopped).Select(f => f.Address!).Order(ContractBus.AddressOrder);
        Assert.Equal(bus.ConsumedQueues, stopped);
        Assert.Equal(3, recorder.Of(ReceiverStarted).Count);
    }

    [Fact]
    public async Task PublishAsync_Should_ReportOneCopyPerQueue_When_TwoQueuesSubscribe()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var bus = await StartBusAsync(
            recorder,
            ContractTopology.Conventions,
            b => b.AddEventHandler<FirstOrderHandler>().AddEventHandler<SecondOrderHandler>())
            .ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);

        // act
        await PublishAsync(bus, "fan-out").ConfigureAwait(false);
        await recorder.WaitAsync(Acknowledged, 2, TestToken).ConfigureAwait(false);

        // assert
        var messageId = recorder.Of(TransportSending).Single().MessageId;
        var enqueued = recorder.Of(Enqueued);
        var subscribed = bus.ConsumedQueues.Where(q => q != bus.ReplyQueue);
        Assert.NotNull(messageId);
        Assert.Equal(subscribed, enqueued.Select(f => f.Address!).Order(ContractBus.AddressOrder));
        Assert.Equal(
            subscribed,
            recorder.Of(Acknowledged).Select(f => f.Address!).Order(ContractBus.AddressOrder));
        Assert.Equal([messageId], recorder.Of(Enqueued, Acknowledged).Select(f => f.MessageId).Distinct());
        Assert.True(enqueued.Max(f => f.Sequence) < recorder.Of(TransportSent).Single().Sequence);
    }

    [Fact]
    public async Task SendAsync_Should_ReportOneCopy_When_QueueIsConsumed()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var bus = await StartBusAsync(
            recorder,
            ContractTopology.Conventions,
            b => b.AddRequestHandler<PaymentHandler>()).ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);
        var queue = bus.ConsumedQueues.Single(q => q != bus.ReplyQueue).AbsolutePath;

        // act
        await SendAsync(bus, "send").ConfigureAwait(false);
        await recorder.WaitAsync(Acknowledged, queue, 1, TestToken).ConfigureAwait(false);

        // assert
        var messageId = recorder.Of(TransportSending).Single().MessageId!;
        Assert.Equal([$"Acknowledged {queue}", $"Enqueued {queue}"], QueueFacts(recorder, messageId));
        var enqueued = recorder.Of(Enqueued).Single();
        var acknowledged = recorder.Of(Acknowledged).Single();
        Assert.True(enqueued.Sequence < recorder.Of(TransportSent).Single().Sequence);
        Assert.True(Guid.TryParseExact(enqueued.DeliveryId, "D", out _));
        Assert.Equal(
            (enqueued.DeliveryId, enqueued.Broker),
            (acknowledged.DeliveryId, acknowledged.Broker));
    }

    [Fact]
    public async Task RequestAsync_Should_ReportRequestAndReplyCopies_When_HandlerReplies()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var bus = await StartBusAsync(
            recorder,
            ContractTopology.Conventions,
            b => b.AddRequestHandler<GetOrderStatusHandler>()).ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);
        var handlerQueue = bus.ConsumedQueues.Single(q => q != bus.ReplyQueue).AbsolutePath;
        var replyQueue = bus.ReplyQueue.AbsolutePath;

        // act
        await bus
            .DispatchAsync(
                async b => await b
                    .RequestAsync(new GetOrderStatus { OrderId = "request" }, TestToken)
                    .ConfigureAwait(false))
            .ConfigureAwait(false);
        await recorder.WaitAsync(Acknowledged, 2, TestToken).ConfigureAwait(false);

        // assert
        var sending = recorder.Of(TransportSending);
        Assert.Equal(2, sending.Count);
        Assert.NotEqual(sending[0].MessageId, sending[1].MessageId);
        Assert.Equal(
            [$"Acknowledged {handlerQueue}", $"Enqueued {handlerQueue}"],
            QueueFacts(recorder, sending[0].MessageId!));
        Assert.Equal(
            [$"Acknowledged {replyQueue}", $"Enqueued {replyQueue}"],
            QueueFacts(recorder, sending[1].MessageId!));
    }

    [Fact]
    public async Task PublishAsync_Should_ReportNoEnqueued_When_NoQueueSubscribes()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var bus = await StartBusAsync(
            recorder,
            ContractTopology.Conventions,
            b => b.AddRequestHandler<PaymentHandler>()).ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);

        // act
        await PublishAsync(bus, "nobody").ConfigureAwait(false);

        // assert
        Assert.Single(recorder.Of(TransportSent));
        Assert.Empty(recorder.Of(Enqueued));
    }

    [Fact]
    public async Task SendAsync_Should_ReportEnqueuedWithoutSettlement_When_NoReceiveEndpointConsumesTheQueue()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var bus = await StartBusAsync(recorder, ContractTopology.UnconsumedQueue, _ => { })
            .ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);

        // act
        await SendAsync(bus, "unconsumed").ConfigureAwait(false);

        // assert
        var messageId = recorder.Of(TransportSending).Single().MessageId!;
        Assert.Equal([$"Enqueued /q/{UnconsumedQueue}"], QueueFacts(recorder, messageId));
        Assert.DoesNotContain(recorder.Of(ReceiverStarted), f => f.Queue == $"/q/{UnconsumedQueue}");
    }

    [Fact]
    public async Task SendAsync_Should_AcknowledgeAtSource_When_NoConsumerHandlesTheMessage()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var bus = await StartBusAsync(
            recorder,
            ContractTopology.UnhandledMessage,
            b => b.AddEventHandler<FirstOrderHandler>()).ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);

        // act
        await SendAsync(bus, "unhandled").ConfigureAwait(false);
        await recorder.WaitAsync(Acknowledged, $"/q/{OrdersQueue}", 1, TestToken).ConfigureAwait(false);

        // assert
        var messageId = recorder.Of(TransportSending)[0].MessageId!;
        Assert.Equal(
            [$"Acknowledged /q/{OrdersQueue}", $"Enqueued /q/{OrdersQueue}"],
            QueueFacts(recorder, messageId));
    }

    [Fact]
    public async Task PublishAsync_Should_AcknowledgeAtSource_When_HandlerFailsWithoutErrorQueue()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var bus = await StartBusAsync(
            recorder,
            ContractTopology.NoErrorQueue,
            b => b.AddEventHandler<FailingOrderHandler>()).ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);

        // act
        await PublishAsync(bus, "fails").ConfigureAwait(false);
        await recorder.WaitAsync(Acknowledged, $"/q/{OrdersQueue}", 1, TestToken).ConfigureAwait(false);

        // assert
        var messageId = recorder.Of(TransportSending)[0].MessageId!;
        var discarded = Assert.Single(recorder.Of(Discarded));
        Assert.Equal(
            [$"Acknowledged /q/{OrdersQueue}", $"Enqueued /q/{OrdersQueue}"],
            QueueFacts(recorder, messageId));
        Assert.Null(discarded.Address);
        Assert.True(discarded.HasContext);
        Assert.IsType<InvalidOperationException>(discarded.Exception);
    }

    [Fact]
    public async Task PublishAsync_Should_NotReportEnqueuedAtErrorQueue_When_NoReceiveEndpointConsumesIt()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var bus = await StartBusAsync(
            recorder,
            ContractTopology.UnconsumedErrorQueue,
            b => b.AddEventHandler<FailingOrderHandler>()).ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);

        // act
        await PublishAsync(bus, "fails").ConfigureAwait(false);
        await recorder.WaitAsync(Acknowledged, $"/q/{OrdersQueue}", 1, TestToken).ConfigureAwait(false);

        // assert
        var messageId = recorder.Of(TransportSending)[0].MessageId!;
        var deadLettered = Assert.Single(recorder.Of(DeadLettered));
        Assert.Equal(
            [$"Acknowledged /q/{OrdersQueue}", $"Enqueued /q/{OrdersQueue}"],
            QueueFacts(recorder, messageId));
        Assert.Equal(2, recorder.Of(TransportSent).Count);
        Assert.True(deadLettered.HasContext);
    }

    [Fact]
    public async Task PublishAsync_Should_ReportCopyAtErrorQueue_When_ReceiveEndpointConsumesIt()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var bus = await StartBusAsync(
            recorder,
            ContractTopology.ConsumedErrorQueue,
            b => b.AddEventHandler<FailingOrderHandler>().AddConsumer<OrderErrorConsumer>())
            .ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);

        // act
        await PublishAsync(bus, "fails").ConfigureAwait(false);
        await recorder.WaitAsync(Acknowledged, $"/q/{OrdersErrorQueue}", 1, TestToken).ConfigureAwait(false);
        await recorder.WaitAsync(Acknowledged, $"/q/{OrdersQueue}", 1, TestToken).ConfigureAwait(false);

        // assert
        var messageId = recorder.Of(TransportSending)[0].MessageId!;
        Assert.Equal(
            [
                $"Acknowledged /q/{OrdersQueue}",
                $"Acknowledged /q/{OrdersErrorQueue}",
                $"Enqueued /q/{OrdersQueue}",
                $"Enqueued /q/{OrdersErrorQueue}"
            ],
            QueueFacts(recorder, messageId));
    }

    [Fact]
    public async Task PublishAsync_Should_ReportSecondCopyAtTheSameQueue_When_HandlerFailureIsRedelivered()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var bus = await StartBusAsync(
            recorder,
            ContractTopology.Conventions,
            b =>
            {
                b.Services.AddSingleton(new FailureBudget(1));
                b.AddResilience(p => p.On<InvalidOperationException>().Redeliver([TimeSpan.Zero]))
                    .AddEventHandler<FlakyOrderHandler>();
            }).ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);

        // act
        await PublishAsync(bus, "redelivered").ConfigureAwait(false);
        await recorder.WaitAsync(Acknowledged, 2, TestToken).ConfigureAwait(false);

        // assert
        var messageId = recorder.Of(TransportSending)[0].MessageId!;
        var queue = recorder.Of(Enqueued)[0].Queue;
        Assert.Equal(
            [
                $"Acknowledged {queue}",
                $"Acknowledged {queue}",
                $"Enqueued {queue}",
                $"Enqueued {queue}"
            ],
            QueueFacts(recorder, messageId));
        Assert.Single(recorder.Of(Redelivered));
        Assert.Equal(2, recorder.Of(HandlerStarted).Count);
    }

    [Fact]
    public async Task PublishAsync_Should_RedeliverToTheFailedQueueOnly_When_RedeliveryIsDelayed()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var clock = CreateClock();
        var delay = TimeSpan.FromSeconds(1);
        var bus = await StartBusAsync(
            recorder,
            ContractTopology.Conventions,
            b =>
            {
                if (clock is not null)
                {
                    b.Services.AddSingleton<TimeProvider>(clock);
                }

                b.Services.AddSingleton(new FailureBudget(1));
                b.AddResilience(p => p.On<InvalidOperationException>().Redeliver([delay]))
                    .AddEventHandler<FlakyOrderHandler>()
                    .AddEventHandler<FirstOrderHandler>();
            }).ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);

        // act
        await PublishAsync(bus, "redelivered").ConfigureAwait(false);
        await recorder.WaitAsync(Redelivered, 1, TestToken).ConfigureAwait(false);
        var redelivered = recorder.Of(Redelivered).Single();
        clock?.Advance(redelivered.DueTime!.Value - clock.GetUtcNow());
        // A send that the scheduler released has reported every copy once it is sent.
        await recorder
            .WaitAsync(
                facts => facts.Count(f => f.Kind == Acknowledged) >= 3
                    && facts.Count(f => f.Kind == TransportSent)
                    > facts.Count(f => f.Kind == ScheduleReleased),
                TestToken)
            .ConfigureAwait(false);

        // assert
        var enqueued = recorder.Of(Enqueued);
        var failedQueue = enqueued.Single(f => f.DeliveryId == redelivered.DeliveryId).Address!;
        var subscribed = bus.ConsumedQueues.Where(q => q != bus.ReplyQueue);
        Assert.Equal(
            subscribed.Append(failedQueue).Order(ContractBus.AddressOrder),
            enqueued.Select(f => f.Address!).Order(ContractBus.AddressOrder));
        Assert.Equal(
            enqueued.Select(f => f.DeliveryId).Order(),
            recorder.Of(HandlerStarted).Select(f => f.DeliveryId).Order());
    }

    [Fact]
    public async Task PublishAsync_Should_ReportOneDeliveryIdPerCopy_When_TwoQueuesSubscribe()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var bus = await StartBusAsync(
            recorder,
            ContractTopology.Conventions,
            b => b.AddEventHandler<FirstOrderHandler>().AddEventHandler<SecondOrderHandler>())
            .ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);

        // act
        await PublishAsync(bus, "fan-out").ConfigureAwait(false);
        await recorder.WaitAsync(Acknowledged, 2, TestToken).ConfigureAwait(false);

        // assert
        var enqueued = recorder.Of(Enqueued);
        var copies = enqueued.Select(f => (f.Queue!, f.DeliveryId, f.Broker)).Order().ToArray();
        Assert.All(enqueued, f => Assert.True(Guid.TryParseExact(f.DeliveryId, "D", out _)));
        Assert.Equal(2, enqueued.Select(f => f.DeliveryId).Distinct().Count());
        Assert.Equal(
            copies,
            recorder.Of(Acknowledged).Select(f => (f.Queue!, f.DeliveryId, f.Broker)).Order());
        Assert.Equal(
            enqueued.Select(f => f.DeliveryId).Order(),
            recorder.Of(HandlerStarted).Select(f => f.DeliveryId).Order());
    }

    [Fact]
    public async Task PublishAsync_Should_ReportNewDeliveryId_When_MessageIsRedelivered()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var bus = await StartBusAsync(
            recorder,
            ContractTopology.Conventions,
            b =>
            {
                b.Services.AddSingleton(new FailureBudget(1));
                b.AddResilience(p => p.On<InvalidOperationException>().Redeliver([TimeSpan.Zero]))
                    .AddEventHandler<FlakyOrderHandler>();
            }).ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);

        // act
        await PublishAsync(bus, "redelivered").ConfigureAwait(false);
        await recorder.WaitAsync(Acknowledged, 2, TestToken).ConfigureAwait(false);

        // assert
        var copies = recorder.Of(Enqueued).Select(f => f.DeliveryId).ToArray();
        Assert.Equal(2, copies.Distinct().Count());
        Assert.Equal(copies, recorder.Of(HandlerStarted).Select(f => f.DeliveryId));
        Assert.Equal(copies.Order(), recorder.Of(Acknowledged).Select(f => f.DeliveryId).Order());
    }

    [Fact]
    public async Task StartAsync_Should_ReportOwnBrokerPerHost_When_HostsShareServiceName()
    {
        // arrange
        var first = new DeliveryRecorder();
        var second = new DeliveryRecorder();
        var firstBus = await StartBusAsync(first, ContractTopology.Conventions, Configure)
            .ConfigureAwait(false);
        await using var firstBusDisposal = firstBus.ConfigureAwait(false);
        var secondBus = await StartBusAsync(second, ContractTopology.Conventions, Configure)
            .ConfigureAwait(false);
        await using var secondBusDisposal = secondBus.ConfigureAwait(false);

        // act
        await PublishAsync(firstBus, "first").ConfigureAwait(false);
        await PublishAsync(secondBus, "second").ConfigureAwait(false);
        await first.WaitAsync(Acknowledged, 1, TestToken).ConfigureAwait(false);
        await second.WaitAsync(Acknowledged, 1, TestToken).ConfigureAwait(false);
        await firstBus.Runtime.StopAsync(TestToken).ConfigureAwait(false);
        await secondBus.Runtime.StopAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(first.Of(Enqueued).Single().Address, second.Of(Enqueued).Single().Address);
        var firstBroker = Assert.Single(Brokers(first));
        var secondBroker = Assert.Single(Brokers(second));
        Assert.NotEqual(firstBroker, secondBroker);

        static void Configure(IMessageBusHostBuilder builder)
            => builder
                .Host(h => h.ServiceName("orders"))
                .AddEventHandler<FirstOrderHandler>();
    }

    protected static IEnumerable<string?> Brokers(DeliveryRecorder recorder)
        => recorder.Facts.Where(f => f.Address is not null).Select(f => f.Broker).Distinct();

    protected static Task PublishAsync(ContractBus bus, string orderId)
        => bus.DispatchAsync(b => b.PublishAsync(new OrderCreated { OrderId = orderId }, TestToken));

    protected static Task SendAsync(ContractBus bus, string orderId)
        => bus.DispatchAsync(
            b => b.SendAsync(new ProcessPayment { OrderId = orderId, Amount = 1 }, TestToken));

    protected static string[] QueueFacts(DeliveryRecorder recorder, string messageId)
        =>
        [
            .. recorder.Facts
                .Where(f => f.Address is not null && f.MessageId == messageId)
                .Select(f => $"{f.Kind} {f.Queue}")
                .Order(StringComparer.Ordinal)
        ];

    public sealed class FirstOrderHandler : IEventHandler<OrderCreated>
    {
        public ValueTask HandleAsync(OrderCreated message, CancellationToken cancellationToken) => default;
    }

    public sealed class SecondOrderHandler : IEventHandler<OrderCreated>
    {
        public ValueTask HandleAsync(OrderCreated message, CancellationToken cancellationToken) => default;
    }

    public sealed class PaymentHandler : IEventRequestHandler<ProcessPayment>
    {
        public ValueTask HandleAsync(ProcessPayment request, CancellationToken cancellationToken) => default;
    }

    public sealed class FailingOrderHandler : IEventHandler<OrderCreated>
    {
        public ValueTask HandleAsync(OrderCreated message, CancellationToken cancellationToken)
            => throw new InvalidOperationException("The contract handler failed.");
    }

    public sealed class ReturningOrderHandler : IEventHandler<OrderCreated>
    {
        public ValueTask HandleAsync(OrderCreated message, CancellationToken cancellationToken)
            => default;
    }

    public sealed class FailureBudget(int failures)
    {
        private int _remaining = failures;

        public bool TryConsume() => Interlocked.Decrement(ref _remaining) >= 0;
    }

    public sealed class FlakyOrderHandler(FailureBudget budget) : IEventHandler<OrderCreated>
    {
        public ValueTask HandleAsync(OrderCreated message, CancellationToken cancellationToken)
            => budget.TryConsume()
                ? throw new InvalidOperationException("The contract handler failed.")
                : default;
    }

    public sealed class OrderErrorConsumer : IConsumer<OrderCreated>
    {
        public ValueTask ConsumeAsync(IConsumeContext<OrderCreated> context) => default;
    }
}
