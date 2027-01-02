using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Mocha.Events;
using Mocha.Middlewares;
using Mocha.Scheduling;
using Mocha.Transport.InMemory;
using static Mocha.MessageDeliveryKind;

namespace Mocha.Tests.Instrumentation;

public sealed class ParkedDeliveryTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PublishAsync_Should_ParkRetry_When_RetryHasDelay()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var observer = new Observer();
        await using var provider = await StartAsync(clock, observer, b => b.AddResilience(
            p => p.On<InvalidOperationException>().Retry([TimeSpan.FromSeconds(5)])));
        var now = clock.GetUtcNow();

        // act
        await PublishAsync(provider, new OrderPlaced(Failures: 1));
        await observer.WaitAsync(Retrying);

        // assert
        Assert.Equal(
            (ParkedDeliveryKind.Retry, now.AddSeconds(5)),
            Parking(Assert.Single(observer.Of(Retrying))));
    }

    [Fact]
    public async Task PublishAsync_Should_RunRetry_When_ClockReachesJitteredDueTime()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var observer = new Observer();
        await using var provider = await StartAsync(clock, observer, b => b.AddResilience(
            p => p
                .On<InvalidOperationException>()
                .Retry(1, TimeSpan.FromSeconds(5), RetryBackoffType.Constant)));
        var now = clock.GetUtcNow();
        await PublishAsync(provider, new OrderPlaced(Failures: 1));
        await observer.WaitAsync(Retrying);
        var retrying = Assert.Single(observer.Of(Retrying));

        // act
        clock.SetUtcNow(retrying.DueTime!.Value);
        await observer.WaitAsync(AttemptSucceeded);

        // assert
        Assert.Equal(now + retrying.Delay, retrying.DueTime);
    }

    [Fact]
    public async Task PublishAsync_Should_NotParkRetry_When_RetryHasNoDelay()
    {
        // arrange
        var observer = new Observer();
        await using var provider = await StartAsync(
            new FakeTimeProvider(),
            observer,
            b => b.AddResilience(
                p => p.On<InvalidOperationException>().Retry([TimeSpan.Zero])));

        // act
        await PublishAsync(provider, new OrderPlaced(Failures: 1));
        await observer.WaitAsync(AttemptSucceeded);

        // assert
        Assert.Equal((null, null), Parking(Assert.Single(observer.Of(Retrying))));
    }

    [Fact]
    public async Task PublishAsync_Should_ParkRedelivery_When_RedeliveryHasDelay()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var observer = new Observer();
        await using var provider = await StartAsync(clock, observer, b => b.AddResilience(
            p => p.On<InvalidOperationException>().Redeliver(1, TimeSpan.FromMinutes(1))));
        var now = clock.GetUtcNow();

        // act
        await PublishAsync(provider, new OrderPlaced(Failures: 1));
        await observer.WaitAsync(Redelivered);
        var redelivered = Assert.Single(observer.Of(Redelivered));
        clock.SetUtcNow(redelivered.DueTime!.Value);
        await observer.WaitAsync(AttemptSucceeded);

        // assert
        var expected = (ParkedDeliveryKind.Redelivery, now + redelivered.Delay!.Value);
        Assert.Equal(expected, Parking(Assert.Single(observer.Of(Scheduled))));
        Assert.Equal(expected, Parking(redelivered));
    }

    [Fact]
    public async Task PublishAsync_Should_NotParkRedelivery_When_TransportCannotSchedule()
    {
        // arrange
        var observer = new Observer();
        await using var provider = await StartAsync(
            new FakeTimeProvider(),
            observer,
            b =>
            {
                b.AddResilience(
                    p => p
                        .On<InvalidOperationException>()
                        .Redeliver(1, TimeSpan.FromMinutes(1)));
                b.Services.RemoveAll<ScheduledMessageStoreRegistration>();
            });

        // act
        await PublishAsync(provider, new OrderPlaced(Failures: 1));
        await observer.WaitAsync(Redelivered);

        // assert
        var redelivered = Assert.Single(observer.Of(Redelivered));
        Assert.Equal((null, null), Parking(redelivered));
    }

    [Fact]
    public async Task SchedulePublishAsync_Should_ParkScheduled_When_ApplicationSchedules()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var observer = new Observer();
        await using var provider = await StartAsync(clock, observer);
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var due = clock.GetUtcNow().AddHours(1);

        // act
        await bus.SchedulePublishAsync(new OrderPlaced(Failures: 0), due, TestToken);

        // assert
        Assert.Equal(
            (ParkedDeliveryKind.Scheduled, due),
            Parking(Assert.Single(observer.Of(Scheduled))));
    }

    [Theory]
    [InlineData(Enqueued, 1, ParkedDeliveryKind.Redelivery)]
    [InlineData(Enqueued, 1L, ParkedDeliveryKind.Redelivery)]
    [InlineData(Enqueued, 0, ParkedDeliveryKind.Scheduled)]
    [InlineData(Scheduled, null, ParkedDeliveryKind.Scheduled)]
    public async Task ReportDelivery_Should_ParkStoredMessage_When_EventHasToken(
        MessageDeliveryKind kind,
        object? delayedRetryCount,
        ParkedDeliveryKind expected)
    {
        // arrange
        var observer = new Observer();
        await using var provider = await StartAsync(new FakeTimeProvider(), observer);
        var runtime = provider.GetRequiredService<IMessagingRuntime>();
        var due = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var envelope = new MessageEnvelope { ScheduledTime = due, Headers = new Headers() };
        if (delayedRetryCount is not null)
        {
            envelope.Headers.Set("delayed-retry-count", delayedRetryCount);
        }

        // act
        runtime.ReportDelivery(new(kind, Envelope: envelope, Token: "store:1"));

        // assert
        Assert.Equal((expected, due), Parking(Assert.Single(observer.Of(kind))));
    }

    [Theory]
    [InlineData(Scheduled, "")]
    [InlineData(Enqueued, null)]
    [InlineData(ScheduleReleased, "store:1")]
    public async Task ReportDelivery_Should_NotPark_When_NothingIsStored(
        MessageDeliveryKind kind,
        string? token)
    {
        // arrange
        var observer = new Observer();
        await using var provider = await StartAsync(new FakeTimeProvider(), observer);
        var runtime = provider.GetRequiredService<IMessagingRuntime>();
        var envelope = new MessageEnvelope { ScheduledTime = DateTimeOffset.MaxValue };

        // act
        runtime.ReportDelivery(new(kind, Envelope: envelope, Token: token));

        // assert
        Assert.Equal((null, null), Parking(Assert.Single(observer.Of(kind))));
    }

    [Fact]
    public async Task ReportDelivery_Should_KeepTheReportedOrigin_When_TheEventHasNoContext()
    {
        // arrange
        var observer = new Observer();
        await using var provider = await StartAsync(new FakeTimeProvider(), observer);
        var runtime = provider.GetRequiredService<IMessagingRuntime>();

        // act
        runtime.ReportDelivery(
            new MessageDeliveryEvent(Acknowledged)
            {
                DeliveryId = "copy-1",
                IsDeliveryIdCreatedOnReceive = true
            });

        // assert
        var reported = Assert.Single(observer.Of(Acknowledged));
        Assert.True(reported.IsDeliveryIdCreatedOnReceive);
    }

    [Fact]
    public async Task PublishAsync_Should_ReportSender_When_HandlerPublishes()
    {
        // arrange
        var observer = new Observer();
        await using var provider = await StartAsync(new FakeTimeProvider(), observer);

        // act
        await PublishAsync(provider, new OrderPlaced(Failures: 0, Then: Follow.Publish));
        await observer.WaitAsync(TransportSent);
        await observer.WaitAsync(TransportSent);

        // assert
        Assert.Equal([null, typeof(OrderPlacedHandler)], Senders(observer));
    }

    [Fact]
    public async Task PublishAsync_Should_ReportNoSender_When_HandlerHasFinished()
    {
        // arrange
        var observer = new Observer();
        await using var provider = await StartAsync(new FakeTimeProvider(), observer);
        var work = provider.GetRequiredService<LateWork>();
        await PublishAsync(provider, new OrderPlaced(Failures: 0, Then: Follow.PublishLater));
        await observer.WaitAsync(Acknowledged);

        // act
        work.HandlerFinished.SetResult();
        await work.Published!;

        // assert
        Assert.Equal([null, null], Senders(observer));
    }

    [Fact]
    public async Task PublishAsync_Should_ReportNoSender_When_MessageGoesToErrorEndpoint()
    {
        // arrange
        var observer = new Observer();
        await using var provider = await StartAsync(
            new FakeTimeProvider(),
            observer,
            transport: t => t
                .Queue("orders")
                .Handler<OrderPlacedHandler>()
                .FaultEndpoint(new Uri("memory:///q/orders_error")));

        // act
        await PublishAsync(provider, new OrderPlaced(Failures: 1));
        await observer.WaitAsync(DeadLettered);

        // assert
        Assert.Equal([null, null], Senders(observer));
    }

    [Fact]
    public async Task RequestAsync_Should_ReportFailedConsumerAsSender_When_FaultIsReplied()
    {
        // arrange
        var observer = new Observer();
        await using var provider = await StartAsync(new FakeTimeProvider(), observer);
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var error = await Record.ExceptionAsync(
            async () => await bus.RequestAsync(new CancelOrder(), TestToken));
        await observer.WaitAsync(Faulted);

        // assert
        Assert.IsType<RemoteErrorException>(error);
        Assert.Equal([null, typeof(CancelOrderHandler)], Senders(observer));
    }

    [Fact]
    public async Task PublishAsync_Should_Complete_When_ScopeIsDisposedDuringSend()
    {
        // arrange
        var observer = new Observer();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var middleware = new DispatchMiddlewareConfiguration(
            (_, next) => async context =>
            {
                await release.Task;
                await next(context);
            },
            "Hold");
        await using var provider = await StartAsync(
            new FakeTimeProvider(),
            observer,
            b => b.ConfigureMessageBus(bus => bus.UseDispatch(middleware)));
        Task publish;
        await using (var scope = provider.CreateAsyncScope())
        {
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            publish = bus.PublishAsync(new OrderShipped(), TestToken).AsTask();
        }

        // act
        release.SetResult();
        await publish;

        // assert
        Assert.Equal([null], Senders(observer));
    }

    [Fact]
    public async Task PublishAsync_Should_ReportDeliveryId_When_ReceiveContextHasOne()
    {
        // arrange
        var observer = new Observer();
        var middleware = new ReceiveMiddlewareConfiguration(
            static (_, next) => context =>
            {
                context.Features.GetOrSet<ReceiveDeliveryFeature>().DeliveryId = "copy-1";
                return next(context);
            },
            "DeliveryId");
        await using var provider = await StartAsync(
            new FakeTimeProvider(),
            observer,
            b => b.ConfigureMessageBus(bus => bus.UseReceive(middleware)));

        // act
        await PublishAsync(provider, new OrderPlaced(Failures: 0));
        await observer.WaitAsync(AttemptSucceeded);

        // assert
        Assert.Equal(
            ["copy-1", "copy-1"],
            observer.Of(AttemptStarted, HandlerStarted).Select(e => e.DeliveryId));
    }

    [Fact]
    public void Reset_Should_ForgetDeliveryId_When_ReceiveContextIsReused()
    {
        // arrange
        var context = new ReceiveContext();
        context.Features.GetOrSet<ReceiveDeliveryFeature>().DeliveryId = "copy-1";

        // act
        context.Reset();

        // assert
        Assert.Null(context.Features.GetOrSet<ReceiveDeliveryFeature>().DeliveryId);
    }

    private static (ParkedDeliveryKind?, DateTimeOffset?) Parking(MessageDeliveryEvent delivery)
        => (delivery.Parked, delivery.DueTime);

    private static IEnumerable<Type?> Senders(Observer observer)
        => observer.Of(TransportSending).Select(e => e.Sender?.Identity);

    private static async Task PublishAsync(
        IServiceProvider provider,
        OrderPlaced message,
        PublishOptions options = default)
    {
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(message, options, TestToken);
    }

    private static async Task<ServiceProvider> StartAsync(
        TimeProvider clock,
        Observer observer,
        Action<IMessageBusHostBuilder>? configure = null,
        Action<IInMemoryMessagingTransportDescriptor>? transport = null)
    {
        var builder = new ServiceCollection()
            .AddSingleton(clock)
            .AddSingleton<Invocations>()
            .AddSingleton<LateWork>()
            .AddMessageBus()
            .AddDiagnosticEventListener(observer)
            .AddEventHandler<OrderPlacedHandler>()
            .AddEventHandler<OrderShippedHandler>()
            .AddRequestHandler<CancelOrderHandler>();
        builder.AddInMemory(transport ?? (static _ => { }));
        configure?.Invoke(builder);
        var provider = builder.Services.BuildServiceProvider(validateScopes: true);
        foreach (var service in provider.GetMessagingHostedServices())
        {
            await service.StartAsync(TestToken);
        }

        return provider;
    }

    public enum Follow
    {
        Nothing,
        Publish,
        PublishLater
    }

    public sealed record OrderPlaced(int Failures, Follow Then = Follow.Nothing);

    public sealed record OrderShipped;

    public sealed record CancelOrder;

    public sealed class Invocations
    {
        private int _count;

        public int Next() => Interlocked.Increment(ref _count);
    }

    public sealed class LateWork
    {
        public TaskCompletionSource HandlerFinished { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task? Published { get; set; }
    }

    public sealed class OrderPlacedHandler(
        IMessageBus bus,
        IServiceScopeFactory scopes,
        Invocations invocations,
        LateWork work)
        : IEventHandler<OrderPlaced>
    {
        public async ValueTask HandleAsync(
            OrderPlaced message,
            CancellationToken cancellationToken)
        {
            if (invocations.Next() <= message.Failures)
            {
                throw new InvalidOperationException();
            }

            if (message.Then == Follow.Publish)
            {
                await bus.PublishAsync(new OrderShipped(), cancellationToken);
            }
            else if (message.Then == Follow.PublishLater)
            {
                // Starts inside the handler, so the task keeps the async flow of the handler.
                work.Published = PublishLaterAsync();
            }
        }

        private async Task PublishLaterAsync()
        {
            await work.HandlerFinished.Task;
            await using var scope = scopes.CreateAsyncScope();
            Assert.Null(scope.ServiceProvider.GetRequiredService<ConsumeContextAccessor>().Context);
            var lateBus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            await lateBus.PublishAsync(new OrderShipped(), TestToken);
        }
    }

    public sealed class OrderShippedHandler : IEventHandler<OrderShipped>
    {
        public ValueTask HandleAsync(OrderShipped message, CancellationToken cancellationToken)
            => default;
    }

    public sealed class CancelOrderHandler : IEventRequestHandler<CancelOrder>
    {
        public ValueTask HandleAsync(CancelOrder request, CancellationToken cancellationToken)
            => throw new InvalidOperationException();
    }

    private sealed class Observer : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly ConcurrentDictionary<MessageDeliveryKind, SemaphoreSlim> _signals = new();
        private readonly ConcurrentQueue<MessageDeliveryEvent> _events = new();

        public MessageDeliveryEvent[] Of(params MessageDeliveryKind[] kinds)
            => [.. _events.Where(e => kinds.Contains(e.Kind))];

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            _events.Enqueue(delivery);
            Signal(delivery.Kind).Release();
        }

        /// <summary>
        /// Waits for one occurrence of the kind that no earlier call has waited for.
        /// </summary>
        public Task WaitAsync(MessageDeliveryKind kind)
            => Signal(kind)
                .WaitAsync(TestToken)
                .WaitAsync(TimeSpan.FromSeconds(5), TestToken);

        private SemaphoreSlim Signal(MessageDeliveryKind kind)
            => _signals.GetOrAdd(kind, static _ => new SemaphoreSlim(0));
    }
}
