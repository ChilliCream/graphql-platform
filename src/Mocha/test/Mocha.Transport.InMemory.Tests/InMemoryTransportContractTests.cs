using System.Text;
using Microsoft.Extensions.DependencyInjection;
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
    public async Task Receive_Should_NotReportEnqueuedAtErrorQueue_When_PipelineThrowsAndErrorQueueIsNotConsumed()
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
        var copy = Assert.Single(recorder.Of(Enqueued));
        Assert.Equal(
            [
                $"Enqueued /q/{OrdersQueue}",
                $"DeadLettered /q/{OrdersErrorQueue}",
                $"Acknowledged /q/{OrdersQueue}"
            ],
            OrderedQueueFacts(recorder, messageId));
        Assert.NotNull(copy.DeliveryId);
        Assert.Equal(
            [
                (Enqueued, copy.DeliveryId, copy.Broker),
                (DeadLettered, copy.DeliveryId, copy.Broker),
                (Acknowledged, copy.DeliveryId, copy.Broker)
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
        var gate = new HandlerGate();
        await using var bus = await StartBusAsync(
            recorder,
            ContractTopology.Conventions,
            b =>
            {
                b.Services.AddSingleton(gate);
                b.AddEventHandler<BlockingOrderHandler>();
            });
        await PublishAsync(bus, "blocked");
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(60), TestToken);
        var queue = bus.ConsumedQueues.Single(q => q != bus.ReplyQueue).AbsolutePath;

        // act
        await bus.Runtime.StopAsync(TestToken);
        await recorder.WaitAsync(SettlementSkipped, queue, 1, TestToken);

        // assert
        var messageId = recorder.Of(TransportSending).Single().MessageId!;
        Assert.Equal(
            [$"Enqueued {queue}", $"SettlementSkipped {queue}"],
            OrderedQueueFacts(recorder, messageId));
        Assert.IsAssignableFrom<OperationCanceledException>(
            recorder.Of(SettlementSkipped).Single().Exception);
        Assert.Single(recorder.Of(ReceiverStopped), f => f.Queue == queue);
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
    public async Task DisposeAsync_Should_ReportSettlementSkipped_When_CopyIsStillQueued()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var bus = await StartBusAsync(recorder, ContractTopology.UnconsumedQueue, _ => { });
        await SendAsync(bus, "left");
        await bus.Runtime.StopAsync(TestToken);
        var beforeDispose = recorder.Of(SettlementSkipped).Count;

        // act
        await bus.DisposeAsync();

        // assert
        var messageId = recorder.Of(TransportSending).Single().MessageId!;
        Assert.Equal(0, beforeDispose);
        Assert.Equal(
            [$"Enqueued /q/{UnconsumedQueue}", $"SettlementSkipped /q/{UnconsumedQueue}"],
            OrderedQueueFacts(recorder, messageId));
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
    public async Task DisposeAsync_Should_ReportNothingAtErrorQueue_When_CopyWasNotReportedAsEnqueued()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var bus = await StartBusAsync(
            recorder,
            ContractTopology.UnconsumedErrorQueue,
            b => b.AddEventHandler<FailingOrderHandler>());
        await PublishAsync(bus, "fails");
        await recorder.WaitAsync(Acknowledged, $"/q/{OrdersQueue}", 1, TestToken);

        // act
        await bus.DisposeAsync();

        // assert
        Assert.Equal(2, recorder.Of(TransportSent).Count);
        Assert.DoesNotContain(recorder.Facts, f => f.Queue == $"/q/{OrdersErrorQueue}");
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
        Assert.IsAssignableFrom<OperationCanceledException>(error);
        Assert.Equal(["accepted"], recorder.Of(Enqueued).Select(f => f.MessageId));
    }

    [Fact]
    public async Task PublishAsync_Should_ReportOneDeliveryIdPerCopy_When_TwoQueuesSubscribe()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        await using var bus = await StartBusAsync(
            recorder,
            ContractTopology.Conventions,
            b => b.AddEventHandler<FirstOrderHandler>().AddEventHandler<SecondOrderHandler>());

        // act
        await PublishAsync(bus, "fan-out");
        await recorder.WaitAsync(Acknowledged, 2, TestToken);

        // assert
        var enqueued = recorder.Of(Enqueued);
        var copies = enqueued.Select(f => (f.Queue!, f.DeliveryId)).Order().ToArray();
        Assert.All(enqueued, f => Assert.True(Guid.TryParseExact(f.DeliveryId, "D", out _)));
        Assert.Equal(2, enqueued.Select(f => f.DeliveryId).Distinct().Count());
        Assert.Equal(
            copies,
            recorder.Of(Acknowledged).Select(f => (f.Queue!, f.DeliveryId)).Order());
        Assert.Equal(
            enqueued.Select(f => f.DeliveryId).Order(),
            recorder.Of(HandlerStarted).Select(f => f.DeliveryId).Order());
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
    public async Task PublishAsync_Should_ReportNewDeliveryId_When_MessageIsRedelivered()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        await using var bus = await StartBusAsync(
            recorder,
            ContractTopology.Conventions,
            b =>
            {
                b.Services.AddSingleton(new FailureBudget(1));
                b.AddResilience(p => p.On<InvalidOperationException>().Redeliver([TimeSpan.Zero]))
                    .AddEventHandler<FlakyOrderHandler>();
            });

        // act
        await PublishAsync(bus, "redelivered");
        await recorder.WaitAsync(Acknowledged, 2, TestToken);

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
        await using var firstBus =
            await StartBusAsync(first, ContractTopology.Conventions, Configure);
        await using var secondBus =
            await StartBusAsync(second, ContractTopology.Conventions, Configure);

        // act
        await PublishAsync(firstBus, "first");
        await PublishAsync(secondBus, "second");
        await first.WaitAsync(Acknowledged, 1, TestToken);
        await second.WaitAsync(Acknowledged, 1, TestToken);
        await firstBus.Runtime.StopAsync(TestToken);
        await secondBus.Runtime.StopAsync(TestToken);

        // assert
        Assert.Equal(
            Assert.Single(first.Of(Enqueued)).Address,
            Assert.Single(second.Of(Enqueued)).Address);
        var firstBroker = Assert.Single(Brokers(first));
        var secondBroker = Assert.Single(Brokers(second));
        Assert.Matches("^in-memory:[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$", firstBroker);
        Assert.NotEqual(firstBroker, secondBroker);

        static void Configure(IMessageBusHostBuilder builder)
            => builder
                .Host(h => h.ServiceName("orders"))
                .AddEventHandler<FirstOrderHandler>();

        static IEnumerable<string?> Brokers(DeliveryRecorder recorder)
            => recorder.Facts.Where(f => f.Address is not null).Select(f => f.Broker).Distinct();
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

    private static void Configure(IInMemoryMessagingTransportDescriptor transport, ContractTopology topology)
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
                transport.Queue(OrdersQueue).Handler<FirstOrderHandler>();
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
