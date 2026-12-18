using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Inbox;
using Mocha.Tests.Inbox;
using Mocha.Transport.InMemory;
using static Mocha.MessageDeliveryKind;

namespace Mocha.Tests.Instrumentation;

public sealed class MessageDeliveryObserverTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ReportDelivery_Should_NotifyOnce_When_ObserverRegisteredTwice()
    {
        // arrange
        var observer = new Observer();
        await using var provider = await StartAsync(
            new FakeTimeProvider(),
            observer,
            b => b.AddDiagnosticEventListener(observer));
        var runtime = provider.GetRequiredService<IMessagingRuntime>();

        // act
        runtime.ReportDelivery(new MessageDeliveryEvent(ScheduleCancelled, Token: "provider:7"));

        // assert
        Assert.Equal(
            [(ScheduleCancelled, "provider:7")],
            observer.Events.Where(e => e.Kind != ReceiverStarted));
    }

    [Fact]
    public async Task SchedulePublishAsync_Should_TrackPhysicalSend_When_OneOfTwoMessagesIsCancelled()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var observer = new Observer();
        await using var provider = await StartAsync(clock, observer);
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var due = clock.GetUtcNow().AddHours(1);
        var first = await bus.SchedulePublishAsync(new Ticket(1), due, TestToken);
        var second = await bus.SchedulePublishAsync(new Ticket(2), due, TestToken);

        // act
        await bus.CancelScheduledMessageAsync(first.Token!, TestToken);
        var pending = observer.Events.Where(e => e.Kind != ReceiverStarted).ToArray();
        clock.Advance(TimeSpan.FromHours(1));
        await observer.WaitAsync(HandlerSucceeded);
        await observer.WaitAsync(TransportSent);

        // assert
        Assert.Equal(
            [(Scheduled, first.Token), (Scheduled, second.Token), (ScheduleCancelled, first.Token)],
            pending);
        Assert.Contains((ScheduleReleased, second.Token), observer.Events);
        Assert.Equal(
            [TransportSending, TransportSent],
            observer.Kinds.Where(k => k is TransportSending or TransportSent));
        Assert.Equal([HandlerStarted, HandlerSucceeded], observer.Kinds.Where(IsHandlerEvent));
    }

    [Fact]
    public async Task PublishAsync_Should_ReportBothAttempts_When_ApplicationClockAdvances()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var observer = new Observer();
        await using var provider = await StartAsync(clock, observer, b => b.AddResilience(
            p => p.On<InvalidOperationException>().Retry(1, TimeSpan.FromSeconds(5), RetryBackoffType.Constant)));
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new Ticket(0), TestToken);
        await observer.WaitAsync(Retrying);
        clock.Advance(TimeSpan.FromMinutes(1));
        await observer.WaitAsync(RetriesExhausted);

        // assert
        Assert.Equal(
            [HandlerStarted, HandlerFailed, Retrying, HandlerStarted, HandlerFailed, RetriesExhausted],
            observer.Kinds.Where(k => IsHandlerEvent(k) || k is Retrying or RetriesExhausted));
    }

    [Fact]
    public async Task PublishAsync_Should_DiscardAfterRedeliveryLimit_When_NoFaultEndpointExists()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var observer = new Observer();
        await using var provider = await StartAsync(clock, observer, b => b.AddResilience(
            p => p.On<InvalidOperationException>().Redeliver(1, TimeSpan.FromMinutes(1))));
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new Ticket(0), TestToken);
        await observer.WaitAsync(Redelivered);
        clock.Advance(TimeSpan.FromHours(1));
        await observer.WaitAsync(Discarded);

        // assert
        Assert.Equal(
            [HandlerFailed, Redelivered, HandlerFailed, RedeliveriesExhausted, Discarded],
            observer.Kinds.Where(k => k is HandlerFailed or Redelivered or RedeliveriesExhausted or Discarded));
    }

    [Fact]
    public async Task PublishAsync_Should_ReportDiscarded_When_ReceiveMiddlewareOutsideFaultThrows()
    {
        // arrange
        var observer = new Observer();
        var middleware = new ReceiveMiddlewareConfiguration(
            static (_, _) => static _ => throw new InvalidOperationException(),
            "Throwing");
        await using var provider = await StartAsync(
            new FakeTimeProvider(),
            observer,
            b => b.ConfigureMessageBus(bus => bus.UseReceive(middleware, before: ReceiveMiddlewares.DeadLetter.Key)));
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new Ticket(1), TestToken);
        await observer.WaitAsync(Discarded);

        // assert
        Assert.Equal([Discarded], observer.Kinds.Where(k => IsHandlerEvent(k) || k is Acknowledged or Discarded));
    }

    [Fact]
    public async Task PublishAsync_Should_SkipHandler_When_InboxRecognizesDuplicate()
    {
        // arrange
        var observer = new Observer();
        await using var provider = await StartAsync(new FakeTimeProvider(), observer, b =>
        {
            b.Services.AddSingleton<IMessageInbox>(new InMemoryMessageInbox());
            b.UseInboxCore();
            b.ConfigureMessageBus(bus => bus.UseDispatch(
                new DispatchMiddlewareConfiguration(
                    static (_, next) => context =>
                    {
                        context.MessageId = "fixed";
                        return next(context);
                    },
                    "FixedMessageId"),
                before: DispatchMiddlewares.Serialization.Key));
        });
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(new Ticket(7), TestToken);
        await observer.WaitAsync(HandlerSucceeded);

        // act
        await bus.PublishAsync(new Ticket(7), TestToken);
        await observer.WaitAsync(InboxDuplicate);

        // assert
        Assert.Equal(
            [HandlerStarted, HandlerSucceeded, InboxDuplicate],
            observer.Kinds.Where(k => IsHandlerEvent(k) || k == InboxDuplicate));
    }

    private static bool IsHandlerEvent(MessageDeliveryKind kind)
        => kind is HandlerStarted or HandlerSucceeded or HandlerFailed;

    private static async Task<ServiceProvider> StartAsync(
        TimeProvider clock,
        Observer observer,
        Action<IMessageBusHostBuilder>? configure = null)
    {
        var builder = new ServiceCollection()
            .AddSingleton(clock)
            .AddMessageBus()
            .AddDiagnosticEventListener(new ThrowingObserver())
            .AddDiagnosticEventListener(observer)
            .AddEventHandler<TicketHandler>()
            .AddInMemory();
        configure?.Invoke(builder);
        var provider = builder.Services.BuildServiceProvider(validateScopes: true);
        foreach (var service in provider.GetMessagingHostedServices(MessagingWorkers.All))
        {
            await service.StartAsync(TestToken);
        }

        return provider;
    }

    public sealed record Ticket(int Id);

    public sealed class TicketHandler : IEventHandler<Ticket>
    {
        public ValueTask HandleAsync(Ticket message, CancellationToken cancellationToken)
            => message.Id == 0 ? throw new InvalidOperationException() : default;
    }

    private sealed class ThrowingObserver : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        public void OnDelivery(in MessageDeliveryEvent delivery) => throw new NotSupportedException();
    }

    private sealed class Observer : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly ConcurrentDictionary<MessageDeliveryKind, TaskCompletionSource> _events = new();

        public ConcurrentQueue<(MessageDeliveryKind Kind, string? Token)> Events { get; } = new();

        public IEnumerable<MessageDeliveryKind> Kinds => Events.Select(e => e.Kind);

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            Events.Enqueue((delivery.Kind, delivery.Token));
            Signal(delivery.Kind).TrySetResult();
        }

        public Task WaitAsync(MessageDeliveryKind kind)
            => Signal(kind).Task.WaitAsync(TimeSpan.FromSeconds(5), TestToken);

        private TaskCompletionSource Signal(MessageDeliveryKind kind)
            => _events.GetOrAdd(kind, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
    }
}
