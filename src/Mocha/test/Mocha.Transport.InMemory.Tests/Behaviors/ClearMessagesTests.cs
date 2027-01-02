using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Middlewares;
using Mocha.Transport.InMemory.Scheduling;

namespace Mocha.Transport.InMemory.Tests.Behaviors;

public sealed class ClearMessagesTests
{
    private const string UnconsumedQueue = "audit";

    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);
    private static readonly DateTimeOffset s_start = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ClearMessagesAsync_Should_RemoveQueuedAndUnconsumedMessages_When_HandlerIsBusy()
    {
        // arrange
        await using var bus = await TestBus.StartAsync();
        await bus.PublishAsync("block-busy");
        await bus.Probe.WaitForHandledAsync(1);
        await bus.PublishAsync("queued");
        await bus.Queue(UnconsumedQueue).SendAsync(CreateEnvelope(), TestToken);

        // act
        await bus.ClearAsync();

        // assert
        Assert.Equal([], await bus.GetNonEmptyQueuesAsync());
        Assert.Equal(["block-busy"], bus.Probe.Handled);
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_RemoveScheduledAndParkedMessages_When_TheyAreNotYetDue()
    {
        // arrange
        await using var bus = await TestBus.StartAsync();
        await bus.PublishAsync("fail-parked");
        await bus.Deliveries.WaitAsync(MessageDeliveryKind.Redelivered, 1, TestToken);
        await bus.PublishAsync("scheduled", s_start.AddMinutes(10));
        var store = bus.Services.GetRequiredService<InMemoryTransportScheduledMessageStore>();
        var parked = store.NextDueTime();

        // act
        await bus.ClearAsync();

        // assert
        Assert.NotNull(parked);
        Assert.Null(store.NextDueTime());
        Assert.Equal([], await bus.GetNonEmptyQueuesAsync());
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_NotRunHandler_When_MessageWasTakenFromQueueBeforeTheCall()
    {
        // arrange
        await using var bus = await TestBus.StartAsync();
        await bus.SendAsync("held", new Uri("queue:" + UnconsumedQueue));
        var held = await TakeAsync(bus.Queue(UnconsumedQueue));

        // act
        var clear = bus.ClearAsync();
        var waited = !clear.IsCompleted;
        await bus.Endpoint("orders").ExecuteAsync(
            static (context, item) => context.SetEnvelope(item.Envelope),
            held,
            TestToken);
        held.Dispose();
        await clear;

        // assert
        Assert.True(waited);
        Assert.Equal([], bus.Probe.Handled);
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_RemoveCopy_When_HolderOfTakenMessageSendsIt()
    {
        // arrange
        await using var bus = await TestBus.StartAsync();
        var queue = bus.Queue(UnconsumedQueue);
        await queue.SendAsync(CreateEnvelope(), TestToken);
        var held = await TakeAsync(queue);

        // act
        var clear = bus.ClearAsync();
        var waited = !clear.IsCompleted;
        await queue.SendAsync(held.Envelope, TestToken);
        held.Dispose();
        await clear;

        // assert
        Assert.True(waited);
        Assert.Equal([], await bus.GetNonEmptyQueuesAsync());
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_RemoveMessage_When_SchedulerTookItBeforeTheCall()
    {
        // arrange
        await using var bus = await TestBus.StartAsync();
        await bus.PublishAsync("scheduled", s_start.AddMinutes(10));
        bus.Gate.Close();
        var advance = Task.Run(() => bus.Time.Advance(TimeSpan.FromMinutes(11)), TestToken);
        await bus.Gate.Entered.Task.WaitAsync(s_timeout, TestToken);

        // act
        var clear = bus.ClearAsync();
        var waited = !clear.IsCompleted;
        bus.Gate.Open();
        await clear;
        await advance;

        // assert
        Assert.True(waited);
        Assert.Equal([], await bus.GetNonEmptyQueuesAsync());
        Assert.Equal([], bus.Probe.Handled);
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_KeepTheBusWorking_When_ItReturned()
    {
        // arrange
        await using var bus = await TestBus.StartAsync();
        await bus.PublishAsync("block-busy");
        await bus.Probe.WaitForHandledAsync(1);
        var runtime = bus.Services.GetRequiredService<IMessagingRuntime>();
        var description = JsonSerializer.Serialize(runtime.Description);

        // act
        await bus.ClearAsync();
        var cleared = JsonSerializer.Serialize(runtime.Description);
        await bus.PublishAsync("published");
        await bus.PublishAsync("scheduled", s_start.AddMinutes(10));
        bus.Time.Advance(TimeSpan.FromMinutes(11));
        await bus.Probe.WaitForHandledAsync(2);
        var response = await bus.RequestAsync("requested", TestToken);

        // assert
        Assert.Equal(description, cleared);
        Assert.Equal("requested", response.OrderId);
        Assert.Equal(["block-busy", "published", "scheduled"], bus.Probe.Handled.Order());
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_NotCancelTheCaller_When_RequestWaitsForReply()
    {
        // arrange
        await using var bus = await TestBus.StartAsync();
        using var caller = new CancellationTokenSource();
        var request = bus.RequestAsync("block-request", caller.Token);
        await bus.Probe.WaitForHandledAsync(1);

        // act
        await bus.ClearAsync();
        var waiting = !request.IsCompleted;
        await caller.CancelAsync();

        // assert
        Assert.True(waiting);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => request.WaitAsync(s_timeout, TestToken));
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_CancelARedelivery_When_ItsHandlerWaitsOnItsToken()
    {
        // arrange
        await using var bus = await TestBus.StartAsync();
        var envelope = await bus.CreateOrderAsync("block-redelivered");
        var redelivery = bus.RedeliverAsync(envelope);
        await bus.Probe.WaitForHandledAsync(1);

        // act
        await bus.ClearAsync();

        // assert
        var error = await Assert.ThrowsAsync<OperationCanceledException>(
            () => redelivery.WaitAsync(s_timeout, TestToken));
        Assert.Equal("ClearMessagesAsync discarded the redelivery.", error.Message);
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_WaitForARedelivery_When_ItsHandlerIgnoresItsToken()
    {
        // arrange
        await using var bus = await TestBus.StartAsync();
        var envelope = await bus.CreateOrderAsync("ignore-redelivered");
        var redelivery = bus.RedeliverAsync(envelope);
        await bus.Probe.WaitForHandledAsync(1);
        // A clear that stops waiting leaves the handler running and nothing for a further clear
        // to cancel, so the further one reaches its wait before it returns.
        using var abandoned = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var first = bus.Services
            .GetRequiredService<IMessagingRuntime>()
            .ClearMessagesAsync(abandoned.Token)
            .AsTask();
        await abandoned.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => first.WaitAsync(s_timeout, TestToken));

        // act
        var clear = bus.ClearAsync();
        bus.Probe.Released.TrySetResult();
        await clear;

        // assert
        // The stores are cleared once no delivery runs.
        Assert.Equal([true], bus.Store.HandlerReturnedBeforeClear);
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => redelivery.WaitAsync(s_timeout, TestToken));
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_NotRunHandler_When_RedeliveryStartsDuringTheCall()
    {
        // arrange
        await using var bus = await TestBus.StartAsync();
        var envelope = await bus.CreateOrderAsync("redelivered");
        await bus.SendAsync("held", new Uri("queue:" + UnconsumedQueue));
        var held = await TakeAsync(bus.Queue(UnconsumedQueue));
        var clear = bus.ClearAsync();
        var clearing = !clear.IsCompleted;

        // act
        var redelivery = bus.RedeliverAsync(envelope);

        // assert
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => redelivery.WaitAsync(s_timeout, TestToken));
        held.Dispose();
        await clear;
        Assert.True(clearing);
        Assert.Equal([], bus.Probe.Handled);
    }

    private static MessageEnvelope CreateEnvelope() => new() { MessageId = Guid.NewGuid().ToString("D") };

    private static async Task<InMemoryQueueItem> TakeAsync(InMemoryQueue queue)
    {
        await using var items = queue.ConsumeAsync(TestToken).GetAsyncEnumerator(TestToken);
        Assert.True(await items.MoveNextAsync());
        return items.Current;
    }

    private sealed class TestBus(
        ServiceProvider services,
        Probe probe,
        ReleaseGate gate,
        DeliveryRecorder deliveries,
        FakeTimeProvider time,
        RecordingStore store) : IAsyncDisposable
    {
        public ServiceProvider Services => services;

        public Probe Probe => probe;

        public ReleaseGate Gate => gate;

        public DeliveryRecorder Deliveries => deliveries;

        public FakeTimeProvider Time => time;

        public RecordingStore Store => store;

        private InMemoryMessagingTransport Transport
            => services
                .GetRequiredService<IMessagingRuntime>()
                .Transports.OfType<InMemoryMessagingTransport>()
                .Single();

        public static async Task<TestBus> StartAsync()
        {
            var probe = new Probe();
            var gate = new ReleaseGate();
            var deliveries = new DeliveryRecorder();
            var time = new FakeTimeProvider(s_start);
            var store = new RecordingStore(probe);
            var collection = new ServiceCollection()
                .AddSingleton(probe)
                .AddSingleton<IPendingMessageStore>(store)
                .AddSingleton<TimeProvider>(time)
                .AddSingleton<IMessagingDiagnosticEventListener>(deliveries)
                .AddSingleton<IMessagingDiagnosticEventListener>(gate);
            var builder = collection.AddMessageBus();
            builder
                .AddResilience(p => p.On<InvalidOperationException>().Redeliver([TimeSpan.FromHours(1)]))
                .AddEventHandler<OrderHandler>()
                .AddRequestHandler<StatusHandler>();
            builder.AddInMemory(t =>
            {
                t.Endpoint("orders").Handler<OrderHandler>().MaxConcurrency(1);
                t.DeclareQueue(UnconsumedQueue);
            });
            var services = collection.BuildServiceProvider();
            var runtime = (MessagingRuntime)services.GetRequiredService<IMessagingRuntime>();
            await runtime.StartAsync(TestToken);

            await services
                .GetMessagingHostedServices()
                .OfType<InMemoryScheduledMessageWorker>()
                .Single()
                .StartAsync(TestToken);

            return new TestBus(services, probe, gate, deliveries, time, store);
        }

        public InMemoryQueue Queue(string name)
            => ((InMemoryMessagingTopology)Transport.Topology).Queues.Single(q => q.Name == name);

        public ReceiveEndpoint Endpoint(string name)
            => Transport.ReceiveEndpoints.Single(e => e.Name == name);

        /// <summary>
        /// Returns the envelope of an order that was sent but never delivered.
        /// </summary>
        public async Task<MessageEnvelope> CreateOrderAsync(string orderId)
        {
            await SendAsync(orderId, new Uri("queue:" + UnconsumedQueue));
            using var item = await TakeAsync(Queue(UnconsumedQueue));
            return MessageEnvelope.CopyWithOwnedBody(item.Envelope);
        }

        public Task RedeliverAsync(MessageEnvelope envelope)
            => Endpoint("orders")
                .RedeliverAsync(
                    envelope,
                    services
                        .GetRequiredService<IMessagingRuntime>()
                        .Consumers.Single(c => c.Identity == typeof(OrderHandler)),
                    "again",
                    TestToken)
                .AsTask();

        public Task ClearAsync()
            => services
                .GetRequiredService<IMessagingRuntime>()
                .ClearMessagesAsync(TestToken)
                .AsTask()
                .WaitAsync(s_timeout, TestToken);

        public async Task PublishAsync(string orderId, DateTimeOffset? scheduledTime = null)
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider
                .GetRequiredService<IMessageBus>()
                .PublishAsync(
                    new OrderCreated { OrderId = orderId },
                    new PublishOptions { ScheduledTime = scheduledTime },
                    TestToken);
        }

        public async Task SendAsync(string orderId, Uri destination)
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider
                .GetRequiredService<IMessageBus>()
                .SendAsync(
                    new OrderCreated { OrderId = orderId },
                    new SendOptions { Endpoint = destination },
                    TestToken);
        }

        public async Task<OrderStatusResponse> RequestAsync(
            string orderId,
            CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, TestToken);
            await using var scope = services.CreateAsyncScope();
            return await scope.ServiceProvider
                .GetRequiredService<IMessageBus>()
                .RequestAsync(new GetOrderStatus { OrderId = orderId }, linked.Token);
        }

        /// <summary>
        /// Returns the names of the queues that hold a message.
        /// </summary>
        public async Task<List<string>> GetNonEmptyQueuesAsync()
        {
            var names = new List<string>();

            foreach (var queue in ((InMemoryMessagingTopology)Transport.Topology).Queues)
            {
                using var reading = new CancellationTokenSource();
                var items = queue.ConsumeAsync(reading.Token).GetAsyncEnumerator(reading.Token);
                var next = items.MoveNextAsync().AsTask();

                // A queued item is read at once, an empty queue leaves the read pending.
                if (next.IsCompleted)
                {
                    names.Add(queue.Name);
                }

                await reading.CancelAsync();
                await Record.ExceptionAsync(() => next);
                await items.DisposeAsync();
            }

            return names;
        }

        public ValueTask DisposeAsync() => services.DisposeAsync();
    }

    public sealed class Probe
    {
        private readonly SemaphoreSlim _handled = new(0);
        private readonly ConcurrentQueue<string> _orders = new();

        public IEnumerable<string> Handled => _orders;

        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Released { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Record(string orderId)
        {
            _orders.Enqueue(orderId);
            _handled.Release();
        }

        public async Task WaitForHandledAsync(int count)
        {
            for (var i = 0; i < count; i++)
            {
                Assert.True(await _handled.WaitAsync(s_timeout, TestToken));
            }
        }

        public bool IgnoringHandlerReturned { get; set; }

        public async Task BlockAsync(CancellationToken cancellationToken)
        {
            await using var registration = cancellationToken.Register(() => Cancelled.TrySetResult());
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }

    public sealed class OrderHandler(Probe probe) : IEventHandler<OrderCreated>
    {
        public async ValueTask HandleAsync(OrderCreated message, CancellationToken cancellationToken)
        {
            probe.Record(message.OrderId);

            if (message.OrderId.StartsWith("block", StringComparison.Ordinal))
            {
                await probe.BlockAsync(cancellationToken);
            }

            if (message.OrderId.StartsWith("ignore", StringComparison.Ordinal))
            {
                await probe.Released.Task.WaitAsync(s_timeout, TestToken);
                probe.IgnoringHandlerReturned = true;
            }

            if (message.OrderId.StartsWith("fail", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("handler failed");
            }
        }
    }

    public sealed class StatusHandler(Probe probe)
        : IEventRequestHandler<GetOrderStatus, OrderStatusResponse>
    {
        public async ValueTask<OrderStatusResponse> HandleAsync(
            GetOrderStatus request,
            CancellationToken cancellationToken)
        {
            if (request.OrderId.StartsWith("block", StringComparison.Ordinal))
            {
                probe.Record(request.OrderId);
                await probe.BlockAsync(cancellationToken);
            }

            return new OrderStatusResponse { OrderId = request.OrderId, Status = "shipped" };
        }
    }

    /// <summary>
    /// Holds no messages. It notes for each clear whether the handler that ignores its token had
    /// returned by then.
    /// </summary>
    private sealed class RecordingStore(Probe probe) : IPendingMessageStore
    {
        private readonly ConcurrentQueue<bool> _handlerReturned = new();

        public IEnumerable<bool> HandlerReturnedBeforeClear => _handlerReturned;

        public int Order => int.MinValue;

        public ValueTask ClearAsync(CancellationToken cancellationToken)
        {
            _handlerReturned.Enqueue(probe.IgnoringHandlerReturned);
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// Holds the scheduler between taking a due message out of its store and sending it.
    /// </summary>
    private sealed class ReleaseGate : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly ManualResetEventSlim _open = new(initialState: true);

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.ScheduleReleased && !_open.IsSet)
            {
                Entered.TrySetResult();
                _open.Wait(s_timeout);
            }
        }

        public void Close() => _open.Reset();

        public void Open() => _open.Set();
    }
}
