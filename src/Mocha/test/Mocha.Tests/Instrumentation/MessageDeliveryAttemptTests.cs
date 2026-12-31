using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Middlewares;
using Mocha.Transport.InMemory;
using static Mocha.MessageDeliveryKind;

namespace Mocha.Tests.Instrumentation;

public sealed class MessageDeliveryAttemptTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PublishAsync_Should_ReportAttemptAroundHandler_When_HandlerSucceeds()
    {
        // arrange
        var observer = new Observer();
        await using var provider = await StartAsync(new FakeTimeProvider(), observer);
        var host = GetHost(provider);

        // act
        await PublishAsync(provider, new Ticket(Failures: 0));
        await observer.WaitAsync(AttemptSucceeded);

        // assert
        Assert.Equal(
            [
                (AttemptStarted, 1, typeof(TicketHandler), host),
                (HandlerStarted, 1, typeof(TicketHandler), host),
                (HandlerSucceeded, 1, typeof(TicketHandler), host),
                (AttemptSucceeded, 1, typeof(TicketHandler), host)
            ],
            observer
                .Of(AttemptStarted, HandlerStarted, HandlerSucceeded, AttemptSucceeded)
                .Select(e => (e.Kind, e.Attempt, e.Consumer?.Identity, e.Host)));
    }

    [Fact]
    public async Task PublishAsync_Should_ReportAttemptFailed_When_MiddlewareThrowsAfterHandler()
    {
        // arrange
        var observer = new Observer();
        var failure = new InvalidOperationException();
        var middleware = new ConsumerMiddlewareConfiguration(
            (_, next) => async context =>
            {
                await next(context);
                throw failure;
            },
            "ThrowAfterHandler");
        await using var provider = await StartAsync(
            new FakeTimeProvider(),
            observer,
            b => b.ConfigureMessageBus(bus => bus.UseConsume(middleware)));

        // act
        await PublishAsync(provider, new Ticket(Failures: 0));
        await observer.WaitAsync(AttemptFailed);

        // assert
        Assert.Equal(
            [
                (AttemptStarted, null),
                (HandlerStarted, null),
                (HandlerSucceeded, null),
                (AttemptFailed, failure)
            ],
            observer
                .Of(
                    AttemptStarted,
                    HandlerStarted,
                    HandlerSucceeded,
                    AttemptSucceeded,
                    AttemptFailed)
                .Select(e => (e.Kind, e.Exception)));
    }

    [Fact]
    public async Task PublishAsync_Should_CountAttemptsOn_When_MessageIsRetriedAndRedelivered()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var observer = new Observer();
        await using var provider = await StartAsync(clock, observer, b => b.AddResilience(
            p => p
                .On<InvalidOperationException>()
                .Retry(1, TimeSpan.FromSeconds(5), RetryBackoffType.Constant)
                .ThenRedeliver(1, TimeSpan.FromMinutes(1))));

        // act
        await PublishAsync(provider, new Ticket(Failures: 2));
        await observer.WaitAsync(Retrying);
        clock.Advance(TimeSpan.FromSeconds(5));
        await observer.WaitAsync(Redelivered);
        clock.Advance(TimeSpan.FromHours(1));
        await observer.WaitAsync(AttemptSucceeded);

        // assert
        Assert.Equal(
            [
                (AttemptStarted, 1),
                (AttemptFailed, 1),
                (Retrying, 1),
                (AttemptStarted, 2),
                (AttemptFailed, 2),
                (RetriesExhausted, 2),
                (Redelivered, 2),
                (AttemptStarted, 3),
                (AttemptSucceeded, 3)
            ],
            observer
                .Of(
                    AttemptStarted,
                    AttemptSucceeded,
                    AttemptFailed,
                    Retrying,
                    RetriesExhausted,
                    Redelivered)
                .Select(e => (e.Kind, e.Attempt.GetValueOrDefault())));
        Assert.Equal(
            typeof(TicketHandler),
            Assert.Single(observer.Of(Redelivered)).Consumer?.Identity);
    }

    [Theory]
    [InlineData(4L)]
    [InlineData(4d)]
    public async Task PublishAsync_Should_ContinueAttemptNumber_When_HeaderIsAnotherNumberType(
        object previousAttempts)
    {
        // arrange
        var observer = new Observer();
        await using var provider = await StartAsync(new FakeTimeProvider(), observer);
        var options = new PublishOptions
        {
            Headers = new() { ["attempt-count"] = previousAttempts }
        };

        // act
        await PublishAsync(provider, new Ticket(Failures: 0), options);
        await observer.WaitAsync(AttemptSucceeded);

        // assert
        Assert.Equal(5, Assert.Single(observer.Of(AttemptSucceeded)).Attempt);
    }

    [Fact]
    public async Task PublishAsync_Should_ReportFailedConsumer_When_MessageGoesToErrorEndpoint()
    {
        // arrange
        var observer = new Observer();
        await using var provider = await StartAsync(
            new FakeTimeProvider(),
            observer,
            transport: t => t
                .Queue("tickets")
                .Handler<TicketHandler>()
                .FaultEndpoint(new Uri("memory:///q/tickets_error")));

        // act
        await PublishAsync(provider, new Ticket(Failures: 1));
        await observer.WaitAsync(DeadLettered);

        // assert
        var deadLettered = Assert.Single(observer.Of(DeadLettered));
        Assert.Equal(
            (typeof(TicketHandler), 1),
            (deadLettered.Consumer?.Identity, deadLettered.Attempt.GetValueOrDefault()));
    }

    [Fact]
    public async Task PublishAsync_Should_ReportOwnHost_When_TwoBusesRun()
    {
        // arrange
        var firstObserver = new Observer();
        var secondObserver = new Observer();
        await using var first = await StartAsync(new FakeTimeProvider(), firstObserver);
        await using var second = await StartAsync(new FakeTimeProvider(), secondObserver);
        var firstHost = GetHost(first).InstanceId;
        var secondHost = GetHost(second).InstanceId;

        // act
        await PublishAsync(first, new Ticket(Failures: 0));
        await PublishAsync(second, new Ticket(Failures: 0));
        await firstObserver.WaitAsync(AttemptSucceeded);
        await secondObserver.WaitAsync(AttemptSucceeded);

        // assert
        Assert.NotEqual(firstHost, secondHost);
        Assert.Equal([firstHost], firstObserver.Events.Select(e => e.Host!.InstanceId).Distinct());
        Assert.Equal(
            [secondHost],
            secondObserver.Events.Select(e => e.Host!.InstanceId).Distinct());
    }

    [Fact]
    public void Reset_Should_ForgetFailedAttempt_When_ReceiveContextIsReused()
    {
        // arrange
        var context = new ReceiveContext();
        context.Features.GetOrSet<ReceiveConsumerFeature>().FailedConsumer = new IdleConsumer();
        context.Features.GetOrSet<RetryFeature>().CurrentAttempt = 3;

        // act
        context.Reset();

        // assert
        Assert.Null(context.Features.GetOrSet<ReceiveConsumerFeature>().FailedConsumer);
        Assert.Equal(0, context.Features.GetOrSet<RetryFeature>().CurrentAttempt);
    }

    private static IHostInfo GetHost(IServiceProvider provider)
        => ((MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>()).Host;

    private static async Task PublishAsync(
        IServiceProvider provider,
        Ticket ticket,
        PublishOptions options = default)
    {
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(ticket, options, TestToken);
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
            .AddMessageBus()
            .AddDiagnosticEventListener(observer)
            .AddEventHandler<TicketHandler>();
        builder.AddInMemory(transport ?? (static _ => { }));
        configure?.Invoke(builder);
        var provider = builder.Services.BuildServiceProvider(validateScopes: true);
        foreach (var service in provider.GetMessagingHostedServices(MessagingWorkers.All))
        {
            await service.StartAsync(TestToken);
        }

        return provider;
    }

    public sealed record Ticket(int Failures);

    public sealed class Invocations
    {
        private int _count;

        public int Next() => Interlocked.Increment(ref _count);
    }

    public sealed class TicketHandler(Invocations invocations) : IEventHandler<Ticket>
    {
        public ValueTask HandleAsync(Ticket message, CancellationToken cancellationToken)
            => invocations.Next() <= message.Failures
                ? throw new InvalidOperationException()
                : default;
    }

    private sealed class IdleConsumer : Consumer
    {
        protected override ValueTask ConsumeAsync(IConsumeContext context) => default;
    }

    private sealed class Observer : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly ConcurrentDictionary<MessageDeliveryKind, TaskCompletionSource> _events =
            new();

        public ConcurrentQueue<MessageDeliveryEvent> Events { get; } = new();

        public MessageDeliveryEvent[] Of(params MessageDeliveryKind[] kinds)
            => [.. Events.Where(e => kinds.Contains(e.Kind))];

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            Events.Enqueue(delivery);
            Signal(delivery.Kind).TrySetResult();
        }

        public Task WaitAsync(MessageDeliveryKind kind)
            => Signal(kind).Task.WaitAsync(TimeSpan.FromSeconds(5), TestToken);

        private TaskCompletionSource Signal(MessageDeliveryKind kind)
            => _events.GetOrAdd(kind, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
    }
}
