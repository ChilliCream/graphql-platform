using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Middlewares;
using static Mocha.MessageDeliveryKind;

namespace Mocha.Transport.InMemory.Tests;

public sealed class InMemoryTransportContractTests : TransportContractTests
{
    private const string Poison = "poison";

    protected override Task<ContractBus> CreateBusAsync(
        ContractTopology topology,
        Action<IMessageBusHostBuilder> configure)
    {
        var builder = new ServiceCollection().AddMessageBus();
        configure(builder);
        builder.AddInMemory(t => Configure(t, topology));

        var bus = new ContractBus(builder.Services.BuildServiceProvider(), static () => default);
        return Task.FromResult(bus);
    }

    protected override FakeTimeProvider? CreateClock() => new();

    [Fact]
    public async Task Receive_Should_ReportMoveThenAcknowledgeSource_When_PipelineThrowsAndErrorQueueIsConsumed()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        await using var bus = await StartBusAsync(
            recorder,
            ContractTopology.ConsumedErrorQueue,
            b => UsePoisonMiddleware(b)
                .AddEventHandler<FailingOrderHandler>()
                .AddConsumer<OrderErrorConsumer>());

        // act
        await PublishAsync(bus, Poison);
        await recorder.WaitAsync(Acknowledged, $"/q/{OrdersErrorQueue}", 1, TestToken);
        await recorder.WaitAsync(Acknowledged, $"/q/{OrdersQueue}", 1, TestToken);

        // assert
        var messageId = recorder.Of(TransportSending).Single().MessageId!;
        var moved = recorder.Of(DeadLettered).Single();
        var facts = OrderedQueueFacts(recorder, messageId);
        Assert.Equal(
            [
                $"Enqueued /q/{OrdersQueue}",
                $"Enqueued /q/{OrdersErrorQueue}",
                $"DeadLettered /q/{OrdersErrorQueue}",
                $"Acknowledged /q/{OrdersQueue}"
            ],
            facts.Where(f => f != $"Acknowledged /q/{OrdersErrorQueue}"));
        Assert.Single(facts, f => f == $"Acknowledged /q/{OrdersErrorQueue}");
        Assert.IsType<InvalidOperationException>(moved.Exception);
        Assert.False(moved.HasContext);
    }

    [Fact]
    public async Task Receive_Should_ReportEnqueuedAtErrorQueue_When_PipelineThrowsAndErrorQueueIsNotConsumed()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        await using var bus = await StartBusAsync(
            recorder,
            ContractTopology.UnconsumedErrorQueue,
            b => UsePoisonMiddleware(b).AddEventHandler<FailingOrderHandler>());

        // act
        await PublishAsync(bus, Poison);
        await recorder.WaitAsync(Acknowledged, $"/q/{OrdersQueue}", 1, TestToken);

        // assert
        var messageId = recorder.Of(TransportSending).Single().MessageId!;
        var copies = recorder.Of(Enqueued);
        var (source, moved) = (copies[0], copies[1]);
        Assert.Equal(
            [
                $"Enqueued /q/{OrdersQueue}",
                $"Enqueued /q/{OrdersErrorQueue}",
                $"DeadLettered /q/{OrdersErrorQueue}",
                $"Acknowledged /q/{OrdersQueue}"
            ],
            OrderedQueueFacts(recorder, messageId));
        Assert.NotEqual(source.DeliveryId, moved.DeliveryId);
        Assert.Equal(
            [
                (Enqueued, source.DeliveryId, source.Broker),
                (Enqueued, moved.DeliveryId, source.Broker),
                (DeadLettered, source.DeliveryId, source.Broker),
                (Acknowledged, source.DeliveryId, source.Broker)
            ],
            QueueReports(recorder));
    }

    [Fact]
    public async Task Receive_Should_ReportSourceDeliveryId_When_CopyMovesToConsumedErrorQueue()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        await using var bus = await StartBusAsync(
            recorder,
            ContractTopology.ConsumedErrorQueue,
            b => UsePoisonMiddleware(b)
                .AddEventHandler<FailingOrderHandler>()
                .AddConsumer<OrderErrorConsumer>());

        // act
        await PublishAsync(bus, Poison);
        await recorder.WaitAsync(Acknowledged, 2, TestToken);

        // assert
        var copies = recorder.Of(Enqueued);
        var source = copies[0].DeliveryId;
        var moved = copies[1].DeliveryId;
        Assert.NotEqual(source, moved);
        Assert.Equal(source, Assert.Single(recorder.Of(DeadLettered)).DeliveryId);
        Assert.Equal(
            new[] { ($"/q/{OrdersQueue}", source), ($"/q/{OrdersErrorQueue}", moved) }.Order(),
            recorder.Of(Acknowledged).Select(f => (f.Queue!, f.DeliveryId)).Order());
    }

    [Fact]
    public async Task Receive_Should_ReportDiscardedAtQueue_When_PipelineThrowsWithoutErrorQueue()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        await using var bus = await StartBusAsync(
            recorder,
            ContractTopology.NoErrorQueue,
            b => UsePoisonMiddleware(b).AddEventHandler<FailingOrderHandler>());

        // act
        await PublishAsync(bus, Poison);
        await recorder.WaitAsync(Discarded, $"/q/{OrdersQueue}", 1, TestToken);

        // assert
        var messageId = recorder.Of(TransportSending).Single().MessageId!;
        Assert.Equal(
            [$"Enqueued /q/{OrdersQueue}", $"Discarded /q/{OrdersQueue}"],
            OrderedQueueFacts(recorder, messageId));
        Assert.IsType<InvalidOperationException>(recorder.Of(Discarded).Single().Exception);
        var copy = Assert.Single(recorder.Of(Enqueued));
        Assert.NotNull(copy.DeliveryId);
        Assert.Equal(
            [(Enqueued, copy.DeliveryId, copy.Broker), (Discarded, copy.DeliveryId, copy.Broker)],
            QueueReports(recorder));
    }

    [Fact]
    public async Task StopAsync_Should_ReportSettlementSkipped_When_HandlerIsInterrupted()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        await using var bus = await StartWithBlockedHandlerAsync(recorder);
        var queue = bus.ConsumedQueues.Single(q => q != bus.ReplyQueue).AbsolutePath;

        // act
        await bus.Runtime.StopAsync(TestToken);
        await recorder.WaitAsync(SettlementSkipped, queue, 1, TestToken);

        // assert
        var messageId = recorder.Of(TransportSending).Single().MessageId!;
        Assert.Equal(
            [$"Enqueued {queue}", $"SettlementSkipped {queue}"],
            OrderedQueueFacts(recorder, messageId));
        Assert.IsType<OperationCanceledException>(
            recorder.Of(SettlementSkipped).Single().Exception,
            exactMatch: false);
        Assert.Single(recorder.Of(ReceiverStopped), f => f.Queue == queue);
    }

    [Fact]
    public async Task StopAsync_Should_ReportTheDeliveryIdOfTheCopy_When_HandlerIsInterrupted()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        await using var bus = await StartWithBlockedHandlerAsync(recorder);

        // act
        await bus.Runtime.StopAsync(TestToken);
        await recorder.WaitAsync(SettlementSkipped, 1, TestToken);

        // assert
        var copy = Assert.Single(recorder.Of(Enqueued));
        Assert.NotNull(copy.DeliveryId);
        Assert.Equal(
            [
                (Enqueued, copy.DeliveryId, copy.Broker),
                (SettlementSkipped, copy.DeliveryId, copy.Broker)
            ],
            QueueReports(recorder));
    }

    [Fact]
    public async Task DisposeAsync_Should_ReportNothing_When_CopyIsStillQueued()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var bus = await StartBusAsync(recorder, ContractTopology.UnconsumedQueue, _ => { });
        await SendAsync(bus, "left");
        await bus.Runtime.StopAsync(TestToken);

        // act
        await bus.DisposeAsync();

        // assert
        var messageId = recorder.Of(TransportSending).Single().MessageId!;
        Assert.Equal(
            [$"Enqueued /q/{UnconsumedQueue}"],
            OrderedQueueFacts(recorder, messageId));
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_ReportSettlementSkipped_When_ErrorQueueIsNotConsumed()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        await using var bus = await StartBusAsync(
            recorder,
            ContractTopology.UnconsumedErrorQueue,
            b => b.AddEventHandler<FailingOrderHandler>());
        await PublishAsync(bus, "fails");
        await recorder.WaitAsync(Acknowledged, $"/q/{OrdersQueue}", 1, TestToken);

        // act
        await bus.Transport.ClearMessagesAsync(TestToken);

        // assert
        var copy = recorder.Of(Enqueued)[1];
        var skipped = Assert.Single(recorder.Of(SettlementSkipped));
        Assert.Equal(
            ($"/q/{OrdersErrorQueue}", copy.DeliveryId),
            (skipped.Queue, skipped.DeliveryId));
    }

    [Fact]
    public async Task SendAsync_Should_NotReportEnqueued_When_CancellationIsAlreadyRequested()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        await using var bus = await StartBusAsync(recorder, ContractTopology.UnconsumedQueue, _ => { });
        var topology = (InMemoryMessagingTopology)bus.Transport.Topology;
        var queue = topology.Queues.Single(q => q.Name == UnconsumedQueue);
        var envelope = new MessageEnvelope { MessageId = "cancelled", Body = "{}"u8.ToArray() };

        // act
        var error = await Record.ExceptionAsync(
            async () => await queue.SendAsync(envelope, new CancellationToken(canceled: true)));
        await queue.SendAsync(new MessageEnvelope(envelope) { MessageId = "accepted" }, TestToken);

        // assert
        Assert.IsType<OperationCanceledException>(error, exactMatch: false);
        Assert.Equal(["accepted"], recorder.Of(Enqueued).Select(f => f.MessageId));
    }

    [Fact]
    public async Task SendAsync_Should_ReportNewDeliveryId_When_SameEnvelopeIsEnqueuedTwice()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        await using var bus = await StartBusAsync(
            recorder,
            ContractTopology.UnconsumedQueue,
            _ => { });
        var topology = (InMemoryMessagingTopology)bus.Transport.Topology;
        var queue = topology.Queues.Single(q => q.Name == UnconsumedQueue);
        var envelope = new MessageEnvelope { MessageId = "twice", Body = "{}"u8.ToArray() };

        // act
        await queue.SendAsync(envelope, TestToken);
        await queue.SendAsync(envelope, TestToken);

        // assert
        var copies = recorder.Of(Enqueued);
        Assert.Equal(2, copies.Count);
        Assert.NotEqual(copies[0].DeliveryId, copies[1].DeliveryId);
    }

    [Fact]
    public async Task StartAsync_Should_ReportGuidBroker_When_RuntimeStarts()
    {
        // arrange
        var recorder = new DeliveryRecorder();

        // act
        await using var bus = await StartBusAsync(
            recorder,
            ContractTopology.Conventions,
            b => b.AddEventHandler<FirstOrderHandler>());

        // assert
        var broker = Assert.Single(Brokers(recorder));
        Assert.Matches("^in-memory:[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$", broker);
    }

    [Fact]
    public async Task ScheduledMessage_Should_ReportRelayed_When_Sent()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var clock = new FakeTimeProvider();
        await using var bus = await StartSchedulingBusAsync(recorder, clock, _ => { });
        await ScheduleAsync(bus, clock.GetUtcNow().AddMinutes(5));

        // act
        clock.Advance(TimeSpan.FromMinutes(6));
        await recorder.WaitAsync(ScheduleRelayed, 1, TestToken);

        // assert
        var scheduled = Assert.Single(recorder.Of(Scheduled));
        var relayed = Assert.Single(recorder.Of(ScheduleRelayed));
        Assert.Equal(
            [
                (Scheduled, scheduled.Token),
                (ScheduleReleased, scheduled.Token),
                (TransportSending, null),
                (TransportSent, null),
                (ScheduleRelayed, scheduled.Token)
            ],
            ScheduleReports(recorder));
        Assert.Equal(scheduled.MessageId, relayed.MessageId);
    }

    [Fact]
    public async Task ScheduledMessage_Should_ReportDiscardedThenRelayed_When_DestinationIsUnresolved()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var clock = new FakeTimeProvider();
        await using var bus = await StartSchedulingBusAsync(
            recorder,
            clock,
            b => RedirectToReply(b, "unresolvable"));
        await ScheduleAsync(bus, clock.GetUtcNow().AddMinutes(5));

        // act
        clock.Advance(TimeSpan.FromMinutes(6));
        await recorder.WaitAsync(ScheduleRelayed, 1, TestToken);

        // assert
        var token = Assert.Single(recorder.Of(Scheduled)).Token;
        Assert.NotNull(token);
        Assert.Equal(
            [(Scheduled, token), (Discarded, token), (ScheduleRelayed, token)],
            ScheduleReports(recorder));
    }

    [Fact]
    public async Task ScheduledMessage_Should_ReportRelayed_When_SendFails()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var clock = new FakeTimeProvider();
        await using var bus = await StartSchedulingBusAsync(
            recorder,
            clock,
            b => RedirectToReply(b, "memory://localhost/q/missing"));
        await ScheduleAsync(bus, clock.GetUtcNow().AddMinutes(5));

        // act
        clock.Advance(TimeSpan.FromMinutes(6));
        await recorder.WaitAsync(ScheduleRelayed, 1, TestToken);

        // assert
        var token = Assert.Single(recorder.Of(Scheduled)).Token;
        Assert.Equal(
            [
                (Scheduled, token),
                (ScheduleReleased, token),
                (TransportSending, null),
                (TransportFailed, null),
                (ScheduleRelayed, token)
            ],
            ScheduleReports(recorder));
    }

    private Task<ContractBus> StartSchedulingBusAsync(
        DeliveryRecorder recorder,
        FakeTimeProvider clock,
        Action<IMessageBusHostBuilder> configure)
        => StartBusAsync(
            recorder,
            ContractTopology.Conventions,
            b =>
            {
                b.Services.AddSingleton<TimeProvider>(clock);
                b.AddEventHandler<FirstOrderHandler>();
                configure(b);
            });

    private static async Task ScheduleAsync(ContractBus bus, DateTimeOffset scheduledTime)
    {
        await using var scope = bus.Services.CreateAsyncScope();

        await scope.ServiceProvider
            .GetRequiredService<IMessageBus>()
            .PublishAsync(
                new OrderCreated { OrderId = "scheduled" },
                new PublishOptions { ScheduledTime = scheduledTime },
                TestToken);
    }

    private static List<(MessageDeliveryKind, string?)> ScheduleReports(DeliveryRecorder recorder)
        => recorder
            .Of(
                Scheduled,
                ScheduleReleased,
                TransportSending,
                TransportSent,
                TransportFailed,
                Discarded,
                ScheduleRelayed)
            .Select(f => (f.Kind, f.Token))
            .ToList();

    // A reply endpoint takes its target from the destination address of the envelope.
    private static void RedirectToReply(IMessageBusHostBuilder builder, string destinationAddress)
        => builder.ConfigureMessageBus(bus =>
            bus.UseDispatch(
                new DispatchMiddlewareConfiguration(
                    (_, next) => context =>
                    {
                        if (context.Message is OrderCreated)
                        {
                            context.Endpoint = context.Transport.ReplyDispatchEndpoint!;
                            context.Envelope = new MessageEnvelope(context.Envelope!)
                            {
                                DestinationAddress = destinationAddress
                            };
                        }

                        return next(context);
                    },
                    "RedirectToReply")));

    private async Task<ContractBus> StartWithBlockedHandlerAsync(DeliveryRecorder recorder)
    {
        var gate = new HandlerGate();
        var bus = await StartBusAsync(
            recorder,
            ContractTopology.Conventions,
            b =>
            {
                b.Services.AddSingleton(gate);
                b.AddEventHandler<BlockingOrderHandler>();
            });
        await PublishAsync(bus, "blocked");
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(60), TestToken);
        return bus;
    }

    private static (MessageDeliveryKind, string?, string?)[] QueueReports(DeliveryRecorder recorder)
        =>
        [
            .. recorder.Facts
                .Where(f => f.Address is not null)
                .Where(f => f.Kind is not (ReceiverStarted or ReceiverStopped))
                .Select(f => (f.Kind, f.DeliveryId, f.Broker))
        ];

    private static string[] OrderedQueueFacts(DeliveryRecorder recorder, string messageId)
        =>
        [
            .. recorder.Facts
                .Where(f => f.Address is not null && f.MessageId == messageId)
                .Select(f => $"{f.Kind} {f.Queue}")
        ];

    private static IMessageBusHostBuilder UsePoisonMiddleware(IMessageBusHostBuilder builder)
    {
        var middleware = new ReceiveMiddlewareConfiguration(
            static (context, next) => context.Endpoint.Name == OrdersQueue
                ? receive => IsPoison(receive)
                    ? throw new InvalidOperationException("The receive pipeline failed.")
                    : next(receive)
                : next,
            "contract-poison");

        builder.ConfigureMessageBus(
            bus => bus.UseReceive(middleware, before: ReceiveMiddlewares.DeadLetter.Key));
        return builder;
    }

    private static bool IsPoison(IReceiveContext context)
        => Encoding.UTF8.GetString(context.Envelope!.Body.Span).Contains(Poison, StringComparison.Ordinal);

    internal static void Configure(
        IInMemoryMessagingTransportDescriptor transport,
        ContractTopology topology)
    {
        switch (topology)
        {
            case ContractTopology.UnconsumedQueue:
                transport.DeclareQueue(UnconsumedQueue);
                transport
                    .DispatchEndpoint("contract-unconsumed-dispatch")
                    .ToQueue(UnconsumedQueue)
                    .Send<ProcessPayment>();
                break;

            case ContractTopology.UnhandledMessage:
                transport
                    .Queue(OrdersQueue)
                    .Handler<FirstOrderHandler>()
                    .SkippedEndpoint(new Uri($"memory:///q/{OrdersSkippedQueue}"));
                transport
                    .DispatchEndpoint("contract-unhandled-dispatch")
                    .ToQueue(OrdersQueue)
                    .Send<ProcessPayment>();
                break;

            case ContractTopology.NoErrorQueue:
                transport.Queue(OrdersQueue).Handler<FailingOrderHandler>();
                break;

            case ContractTopology.UnconsumedErrorQueue:
                transport
                    .Queue(OrdersQueue)
                    .Handler<FailingOrderHandler>()
                    .FaultEndpoint(new Uri($"memory:///q/{OrdersErrorQueue}"));
                break;

            case ContractTopology.ReturningHandlerErrorQueue:
                transport
                    .Queue(OrdersQueue)
                    .Handler<ReturningOrderHandler>()
                    .FaultEndpoint(new Uri($"memory:///q/{OrdersErrorQueue}"));
                break;

            case ContractTopology.ConsumedErrorQueue:
                transport
                    .Queue(OrdersQueue)
                    .Handler<FailingOrderHandler>()
                    .FaultEndpoint(new Uri($"memory:///q/{OrdersErrorQueue}"));
                transport
                    .Queue(OrdersErrorQueue)
                    .Consumer<OrderErrorConsumer>()
                    .Kind(ReceiveEndpointKind.Error);
                break;

            case ContractTopology.SharedQueue:
                transport
                    .Queue(OrdersQueue)
                    .Handler<FirstOrderHandler>()
                    .Handler<OutageOrderHandler>()
                    .FaultEndpoint(new Uri($"memory:///q/{OrdersErrorQueue}"));
                transport
                    .Queue(OrdersErrorQueue)
                    .Consumer<OrderErrorConsumer>()
                    .Kind(ReceiveEndpointKind.Error);
                break;

            case ContractTopology.UnhandledSubscription:
                transport.DeclareTopic(OrdersTopic);
                transport.Queue(OrdersQueue).Handler<FirstOrderHandler>();
                transport.Queue(PaymentsQueue).Handler<PaymentHandler>();
                transport.DeclareBinding(OrdersTopic, OrdersQueue);
                transport.DeclareBinding(OrdersTopic, PaymentsQueue);
                transport
                    .DispatchEndpoint("contract-orders-dispatch")
                    .ToTopic(OrdersTopic)
                    .Publish<OrderCreated>();
                break;
        }
    }

    public sealed class HandlerGate
    {
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class BlockingOrderHandler(HandlerGate gate) : IEventHandler<OrderCreated>
    {
        public async ValueTask HandleAsync(OrderCreated message, CancellationToken cancellationToken)
        {
            gate.Entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }
}
