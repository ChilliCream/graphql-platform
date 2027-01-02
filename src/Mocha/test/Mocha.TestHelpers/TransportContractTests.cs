using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Middlewares;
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
    ReturningHandlerErrorQueue,
    SharedQueue,

    /// <summary>
    /// A published <see cref="OrderCreated"/> goes to the orders queue, which handles it, and to
    /// a queue whose handler takes another type.
    /// </summary>
    UnhandledSubscription
}

public sealed record HandlerRun(
    Type Consumer,
    MessageEnvelope Envelope,
    string? DeliveryId,
    int? Attempt);

/// <summary>
/// Records every run of a handler with a copy of the envelope it got.
/// </summary>
public sealed class HandlerRuns : MessagingDiagnosticEventListener, IMessageDeliveryObserver
{
    private readonly ConcurrentQueue<HandlerRun> _runs = new();

    public IReadOnlyList<HandlerRun> Of<THandler>()
        => [.. _runs.Where(r => r.Consumer == typeof(THandler))];

    public void OnDelivery(in MessageDeliveryEvent delivery)
    {
        if (delivery.Kind == MessageDeliveryKind.HandlerStarted)
        {
            _runs.Enqueue(
                new HandlerRun(
                    delivery.Consumer!.Identity,
                    MessageEnvelope.CopyWithOwnedBody(delivery.Envelope!),
                    delivery.DeliveryId,
                    delivery.Attempt));
        }
    }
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
    public const string OrdersSkippedQueue = "contract-orders_skipped";
    public const string UnconsumedQueue = "contract-unconsumed";
    public const string OrdersTopic = "contract-orders-topic";
    public const string PaymentsQueue = "contract-payments";

    protected static CancellationToken TestToken => TestContext.Current.CancellationToken;

    protected abstract Task<ContractBus> CreateBusAsync(
        ContractTopology topology,
        Action<IMessageBusHostBuilder> configure);

    /// <summary>
    /// Creates the clock that the transport follows, or <c>null</c> when the time comes from the broker.
    /// </summary>
    protected virtual FakeTimeProvider? CreateClock() => null;

    /// <summary>
    /// Gets whether the copies of one send share their delivery id, which the broker and the queue address
    /// then tell apart.
    /// </summary>
    protected virtual bool CopiesShareDeliveryId => false;

    /// <summary>
    /// Gets what the transport lacks to deliver a message to one consumer again, or <c>null</c>.
    /// </summary>
    protected virtual string? MissingRedelivery => null;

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

            var workers = bus.Services
                .GetMessagingHostedServices()
                .Where(worker => worker is not MessagingRuntimeHostedService);

            foreach (var worker in workers)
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
        var queue = DeliveryFact.GetQueue(bus.ConsumedQueues.Single(q => q != bus.ReplyQueue));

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
        var handlerQueue = DeliveryFact.GetQueue(bus.ConsumedQueues.Single(q => q != bus.ReplyQueue));
        var replyQueue = DeliveryFact.GetQueue(bus.ReplyQueue);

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
        Assert.Empty(recorder.Of(NoConsumerMatched));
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
        var acknowledged = Assert.Single(recorder.Of(Acknowledged));
        Assert.Equal(
            [
                $"Acknowledged /q/{OrdersQueue}",
                $"Enqueued /q/{OrdersQueue}",
                $"Enqueued /q/{OrdersSkippedQueue}"
            ],
            QueueFacts(recorder, messageId));
        Assert.Equal(
            [
                (NoConsumerMatched, messageId, acknowledged.DeliveryId, null),
                (Skipped, messageId, acknowledged.DeliveryId, null),
                (Acknowledged, messageId, acknowledged.DeliveryId, null)
            ],
            recorder.Of(NoConsumerMatched, Skipped, Acknowledged)
                .Select(f => (f.Kind, f.MessageId, f.DeliveryId, f.Exception)));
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
    public async Task PublishAsync_Should_ReportEnqueuedAtErrorQueue_When_NoReceiveEndpointConsumesIt()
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
            [
                $"Acknowledged /q/{OrdersQueue}",
                $"Enqueued /q/{OrdersQueue}",
                $"Enqueued /q/{OrdersErrorQueue}"
            ],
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
        Assert.Empty(recorder.Of(NoConsumerMatched));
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
        var failedQueue = bus.Transport.ReceiveEndpoints
            .Single(
                e => bus.Runtime.Router
                    .GetInboundByEndpoint(e)
                    .Any(route => route.Consumer == ConsumerOf<FlakyOrderHandler>(bus)))
            .Source.Address;
        var subscribed = bus.ConsumedQueues.Where(q => q != bus.ReplyQueue);
        Assert.Equal(
            subscribed.Append(failedQueue).Order(ContractBus.AddressOrder),
            enqueued.Select(f => f.Address!).Order(ContractBus.AddressOrder));
        Assert.Equal(
            enqueued.Select(f => f.DeliveryId).Order(),
            recorder.Of(HandlerStarted).Select(f => f.DeliveryId).Order());
        Assert.Contains((failedQueue, redelivered.DeliveryId), enqueued.Select(f => (f.Address!, f.DeliveryId)));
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
        Assert.Equal(
            CopiesShareDeliveryId ? 1 : 2,
            enqueued.Select(f => f.DeliveryId).Distinct().Count());
        Assert.Equal(
            copies,
            recorder.Of(Acknowledged).Select(f => (f.Queue!, f.DeliveryId, f.Broker)).Order());
        Assert.Equal(
            enqueued.Select(f => f.DeliveryId).Order(),
            recorder.Of(HandlerStarted).Select(f => f.DeliveryId).Order());
        Assert.DoesNotContain(recorder.Facts, f => f.IsDeliveryIdCreatedOnReceive);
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
        Assert.Equal(first.Of(Enqueued).Single().Queue, second.Of(Enqueued).Single().Queue);
        var firstBroker = Assert.Single(Brokers(first));
        var secondBroker = Assert.Single(Brokers(second));
        Assert.NotEqual(firstBroker, secondBroker);

        static void Configure(IMessageBusHostBuilder builder)
            => builder
                .Host(h => h.ServiceName("orders"))
                .AddEventHandler<FirstOrderHandler>();
    }

    [Fact]
    public async Task RedeliverAsync_Should_RunOnlyTheNamedHandler_When_TwoShareTheEndpoint()
    {
        SkipWithoutRedelivery();

        // arrange
        var recorder = new DeliveryRecorder();
        var runs = new HandlerRuns();
        var bus = await StartSharedQueueAsync(recorder, runs, new Outage()).ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);
        var envelope = await HandleOnceAsync(bus, recorder, runs).ConfigureAwait(false);

        // act
        await OrdersEndpoint(bus)
            .RedeliverAsync(envelope, ConsumerOf<FirstOrderHandler>(bus), "again", TestToken)
            .ConfigureAwait(false);

        // assert
        Assert.Equal(
            [envelope.MessageId, envelope.MessageId],
            runs.Of<FirstOrderHandler>().Select(r => r.Envelope.MessageId));
        Assert.Single(runs.Of<OutageOrderHandler>());
    }

    [Fact]
    public async Task RedeliverAsync_Should_LeaveTheNextMessageToEveryHandler_When_ItReturned()
    {
        SkipWithoutRedelivery();

        // arrange
        var recorder = new DeliveryRecorder();
        var runs = new HandlerRuns();
        var bus = await StartSharedQueueAsync(recorder, runs, new Outage()).ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);
        var envelope = await HandleOnceAsync(bus, recorder, runs).ConfigureAwait(false);
        await OrdersEndpoint(bus)
            .RedeliverAsync(envelope, ConsumerOf<FirstOrderHandler>(bus), "again", TestToken)
            .ConfigureAwait(false);

        // act
        // Two messages, so that one of them gets the pooled context of the redelivery again.
        await PublishAsync(bus, "next").ConfigureAwait(false);
        await recorder
            .WaitAsync(Acknowledged, $"/q/{OrdersQueue}", 2, TestToken)
            .ConfigureAwait(false);
        await PublishAsync(bus, "last").ConfigureAwait(false);
        await recorder
            .WaitAsync(Acknowledged, $"/q/{OrdersQueue}", 3, TestToken)
            .ConfigureAwait(false);

        // assert
        Assert.Equal(4, runs.Of<FirstOrderHandler>().Count);
        Assert.Equal(3, runs.Of<OutageOrderHandler>().Count);
    }

    [Fact]
    public async Task RedeliverAsync_Should_ReportTheGivenDeliveryId_When_TheHandlerSucceeds()
    {
        SkipWithoutRedelivery();

        // arrange
        var recorder = new DeliveryRecorder();
        var runs = new HandlerRuns();
        var bus = await StartSharedQueueAsync(recorder, runs, new Outage()).ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);
        var envelope = await HandleOnceAsync(bus, recorder, runs).ConfigureAwait(false);

        // act
        await OrdersEndpoint(bus)
            .RedeliverAsync(envelope, ConsumerOf<FirstOrderHandler>(bus), "again", TestToken)
            .ConfigureAwait(false);

        // assert
        var reported = recorder.Facts.Where(f => f.DeliveryId == "again").ToArray();
        Assert.Equal(
            [AttemptStarted, HandlerStarted, HandlerSucceeded, AttemptSucceeded],
            reported.Select(f => f.Kind));
        Assert.All(reported, f => Assert.Equal(envelope.MessageId, f.MessageId));
        Assert.Equal(1, runs.Of<FirstOrderHandler>()[1].Attempt);
    }

    [Fact]
    public async Task RedeliverAsync_Should_RetryAndMoveToTheErrorQueue_When_TheHandlerFails()
    {
        SkipWithoutRedelivery();

        // arrange
        var recorder = new DeliveryRecorder();
        var runs = new HandlerRuns();
        var outage = new Outage();
        var bus = await StartSharedQueueAsync(recorder, runs, outage).ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);
        var envelope = await HandleOnceAsync(bus, recorder, runs).ConfigureAwait(false);
        outage.IsOn = true;

        // act
        await OrdersEndpoint(bus)
            .RedeliverAsync(envelope, ConsumerOf<OutageOrderHandler>(bus), "again", TestToken)
            .ConfigureAwait(false);
        await recorder
            .WaitAsync(Acknowledged, $"/q/{OrdersErrorQueue}", 1, TestToken)
            .ConfigureAwait(false);

        // assert
        Assert.Equal(
            [("again", 1), ("again", 2)],
            runs.Of<OutageOrderHandler>().Skip(1).Select(r => (r.DeliveryId, r.Attempt!.Value)));
        Assert.Equal("again", Assert.Single(recorder.Of(DeadLettered)).DeliveryId);
        Assert.Equal(envelope.MessageId, runs.Of<OrderErrorConsumer>().Single().Envelope.MessageId);
        Assert.Single(runs.Of<FirstOrderHandler>());
    }

    [Fact]
    public async Task RedeliverAsync_Should_NotChangeTheEnvelope_When_ThePipelineWritesHeaders()
    {
        SkipWithoutRedelivery();

        // arrange
        var recorder = new DeliveryRecorder();
        var runs = new HandlerRuns();
        var outage = new Outage();
        var bus = await StartSharedQueueAsync(recorder, runs, outage).ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);
        var envelope = await HandleOnceAsync(bus, recorder, runs).ConfigureAwait(false);
        var headers = envelope.Headers!.Select(h => (h.Key, h.Value)).ToArray();
        var body = envelope.Body.ToArray();
        outage.IsOn = true;

        // act
        await OrdersEndpoint(bus)
            .RedeliverAsync(envelope, ConsumerOf<OutageOrderHandler>(bus), "again", TestToken)
            .ConfigureAwait(false);

        // assert
        Assert.Single(recorder.Of(DeadLettered));
        Assert.Equal(headers, envelope.Headers!.Select(h => (h.Key, h.Value)));
        Assert.Equal(body, envelope.Body.ToArray());
    }

    [Fact]
    public async Task RedeliverAsync_Should_AnswerTheRequestAgain_When_TheMessageIsARequest()
    {
        SkipWithoutRedelivery();

        // arrange
        var recorder = new DeliveryRecorder();
        var runs = new HandlerRuns();
        var bus = await StartBusAsync(
            recorder,
            ContractTopology.Conventions,
            b => b.AddDiagnosticEventListener(runs).AddRequestHandler<GetOrderStatusHandler>())
            .ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);
        var endpoint = bus.Transport.ReceiveEndpoints
            .Single(e => e.Source.Address != bus.ReplyQueue);
        var replyQueue = DeliveryFact.GetQueue(bus.ReplyQueue);
        await RequestStatusAsync(bus, "first").ConfigureAwait(false);
        var envelope = runs.Of<GetOrderStatusHandler>()[0].Envelope;

        // act
        await endpoint
            .RedeliverAsync(envelope, ConsumerOf<GetOrderStatusHandler>(bus), "again", TestToken)
            .ConfigureAwait(false);
        await recorder.WaitAsync(Acknowledged, replyQueue, 2, TestToken).ConfigureAwait(false);
        var later = await RequestStatusAsync(bus, "later").ConfigureAwait(false);

        // assert
        Assert.Equal("later", later.OrderId);
        Assert.Equal(3, runs.Of<GetOrderStatusHandler>().Count);
    }

    [Fact]
    public async Task RedeliverAsync_Should_ThrowInvalidOperation_When_TheEndpointIsStopped()
    {
        SkipWithoutRedelivery();

        // arrange
        var recorder = new DeliveryRecorder();
        var runs = new HandlerRuns();
        var bus = await StartSharedQueueAsync(recorder, runs, new Outage()).ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);
        var envelope = await HandleOnceAsync(bus, recorder, runs).ConfigureAwait(false);
        var endpoint = OrdersEndpoint(bus);
        await bus.Runtime.StopAsync(TestToken).ConfigureAwait(false);

        // act
        var redeliver = () => endpoint
            .RedeliverAsync(envelope, ConsumerOf<FirstOrderHandler>(bus), "again", TestToken)
            .AsTask();

        // assert
        var error = await Assert.ThrowsAsync<InvalidOperationException>(redeliver)
            .ConfigureAwait(false);
        Assert.Equal($"The receive endpoint '{endpoint.Name}' is not started.", error.Message);
        Assert.Single(runs.Of<FirstOrderHandler>());
    }

    [Fact]
    public async Task RedeliverAsync_Should_ThrowArgument_When_TheConsumerHasNoRouteAtTheEndpoint()
    {
        SkipWithoutRedelivery();

        // arrange
        var recorder = new DeliveryRecorder();
        var runs = new HandlerRuns();
        var bus = await StartSharedQueueAsync(recorder, runs, new Outage()).ConfigureAwait(false);
        await using var busDisposal = bus.ConfigureAwait(false);
        var envelope = await HandleOnceAsync(bus, recorder, runs).ConfigureAwait(false);
        var endpoint = OrdersEndpoint(bus);
        var consumer = ConsumerOf<OrderErrorConsumer>(bus);

        // act
        var redeliver = () => endpoint
            .RedeliverAsync(envelope, consumer, "again", TestToken)
            .AsTask();

        // assert
        var error = await Assert.ThrowsAsync<ArgumentException>(redeliver).ConfigureAwait(false);
        Assert.Equal(
            $"The consumer '{consumer.Name}' has no route at the receive endpoint "
                + $"'{endpoint.Name}'. (Parameter 'consumer')",
            error.Message);
        Assert.Empty(runs.Of<OrderErrorConsumer>());
        Assert.Single(runs.Of<FirstOrderHandler>());
    }

    private void SkipWithoutRedelivery()
    {
        if (MissingRedelivery is { } missing)
        {
            Assert.Skip(missing);
        }
    }

    private Task<ContractBus> StartSharedQueueAsync(
        DeliveryRecorder recorder,
        HandlerRuns runs,
        Outage outage)
        => StartBusAsync(
            recorder,
            ContractTopology.SharedQueue,
            builder =>
            {
                builder.Services.AddSingleton(outage);
                builder.AddDiagnosticEventListener(runs);
                builder
                    .AddResilience(
                        policy => policy
                            .On<InvalidOperationException>()
                            .Retry(1, TimeSpan.Zero, RetryBackoffType.Constant))
                    .AddEventHandler<FirstOrderHandler>()
                    .AddEventHandler<OutageOrderHandler>()
                    .AddConsumer<OrderErrorConsumer>();
            });

    private static async Task<MessageEnvelope> HandleOnceAsync(
        ContractBus bus,
        DeliveryRecorder recorder,
        HandlerRuns runs)
    {
        await PublishAsync(bus, "once").ConfigureAwait(false);
        await recorder
            .WaitAsync(Acknowledged, $"/q/{OrdersQueue}", 1, TestToken)
            .ConfigureAwait(false);

        return runs.Of<FirstOrderHandler>()[0].Envelope;
    }

    private static async Task<OrderStatusResponse> RequestStatusAsync(
        ContractBus bus,
        string orderId)
    {
        OrderStatusResponse? response = null;
        await bus
            .DispatchAsync(
                async b => response = await b
                    .RequestAsync(new GetOrderStatus { OrderId = orderId }, TestToken)
                    .ConfigureAwait(false))
            .ConfigureAwait(false);

        return response!;
    }

    private static ReceiveEndpoint OrdersEndpoint(ContractBus bus)
        => bus.Transport.ReceiveEndpoints
            .Single(e => DeliveryFact.GetQueue(e.Source.Address) == $"/q/{OrdersQueue}");

    private static Consumer ConsumerOf<THandler>(ContractBus bus)
        => bus.Runtime.Consumers.Single(c => c.Identity == typeof(THandler));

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

    public sealed class Outage
    {
        public bool IsOn { get; set; }
    }

    public sealed class OutageOrderHandler(Outage outage) : IEventHandler<OrderCreated>
    {
        public ValueTask HandleAsync(OrderCreated message, CancellationToken cancellationToken)
            => outage.IsOn
                ? throw new InvalidOperationException("The contract handler failed.")
                : default;
    }

    public sealed class OrderErrorConsumer : IConsumer<OrderCreated>
    {
        public ValueTask ConsumeAsync(IConsumeContext<OrderCreated> context) => default;
    }
}
