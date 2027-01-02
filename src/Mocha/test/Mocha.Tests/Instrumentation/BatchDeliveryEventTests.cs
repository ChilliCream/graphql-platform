using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Middlewares;
using Mocha.Transport.InMemory;
using static Mocha.MessageDeliveryKind;

namespace Mocha.Tests.Instrumentation;

public sealed class BatchDeliveryEventTests
{
    // The consumers of a queue have no order of their own, so a test that needs one sets it.
    private static readonly ReceiveMiddlewareConfiguration s_auditFirst = new(
        static (_, next) => context =>
        {
            var consumers = context.Features.GetOrSet<ReceiveConsumerFeature>().Consumers;
            var ordered = consumers
                .OrderBy(c => c.Identity != typeof(OrderAuditHandler))
                .ToArray();
            consumers.Clear();
            consumers.UnionWith(ordered);
            return next(context);
        },
        "AuditFirst");

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PublishAsync_Should_ReportAttemptAndHandlerPerMessage_When_BatchRuns()
    {
        // arrange
        var observer = new Observer();
        await using var provider = await StartAsync(observer, new FailingRuns(0));

        // act
        await PublishAsync(provider);
        await PublishAsync(provider);
        await observer.WaitAsync(AttemptSucceeded, count: 2);

        // assert
        var events = observer.Of(AttemptStarted, HandlerStarted, HandlerSucceeded, AttemptSucceeded);
        var expected = observer
            .Of(Enqueued)
            .SelectMany(
                copy => new[]
                {
                    AttemptStarted,
                    HandlerStarted,
                    HandlerSucceeded,
                    AttemptSucceeded
                }.Select(
                    kind => (
                        kind,
                        copy.MessageId,
                        copy.MessageId,
                        copy.DeliveryId,
                        (Type?)typeof(OrderPlacedHandler))))
            .ToArray();
        Assert.Equal(8, events.Length);
        Assert.Equal(
            expected,
            observer
                .Of(Enqueued)
                .SelectMany(copy => events.Where(e => e.DeliveryId == copy.DeliveryId))
                .Select(e => (e.Kind, e.MessageId, e.ContextMessageId, e.DeliveryId, e.Consumer)));
    }

    [Fact]
    public async Task PublishAsync_Should_ReportRetryPerMessage_When_BatchFailsOnce()
    {
        // arrange
        var observer = new Observer();
        await using var provider = await StartAsync(
            observer,
            new FailingRuns(1),
            b => b.AddResilience(
                p => p.On<InvalidOperationException>().Retry([TimeSpan.Zero])));

        // act
        await PublishAsync(provider);
        await PublishAsync(provider);
        await observer.WaitAsync(AttemptSucceeded, count: 2);

        // assert
        var events = observer.Of(AttemptStarted, AttemptFailed, Retrying, AttemptSucceeded);
        var expected = observer
            .Of(Enqueued)
            .SelectMany(
                copy => new (MessageDeliveryKind, string?, int?)[]
                {
                    (AttemptStarted, copy.DeliveryId, 1),
                    (AttemptFailed, copy.DeliveryId, 1),
                    (Retrying, copy.DeliveryId, 1),
                    (AttemptStarted, copy.DeliveryId, 2),
                    (AttemptSucceeded, copy.DeliveryId, 2)
                })
            .ToArray();
        Assert.Equal(10, events.Length);
        Assert.Equal(
            expected,
            observer
                .Of(Enqueued)
                .SelectMany(copy => events.Where(e => e.DeliveryId == copy.DeliveryId))
                .Select(e => (e.Kind, e.DeliveryId, e.Attempt)));
    }

    [Fact]
    public async Task PublishAsync_Should_ReportDiscardPerMessage_When_PolicyDiscardsTheBatch()
    {
        // arrange
        var observer = new Observer();
        await using var provider = await StartAsync(
            observer,
            new FailingRuns(1),
            b => b.AddResilience(p => p.On<InvalidOperationException>().Discard()));

        // act
        await PublishAsync(provider);
        await PublishAsync(provider);
        await observer.WaitAsync(Discarded, count: 2);

        // assert
        var discarded = observer.Of(Discarded);
        Assert.Equal(
            observer
                .Of(Enqueued)
                .Select(c => (c.MessageId, c.DeliveryId, (Type?)typeof(OrderPlacedHandler), (int?)1))
                .Order(),
            discarded
                .Select(e => (e.ContextMessageId, e.DeliveryId, e.Consumer, e.Attempt))
                .Order());
    }

    [Fact]
    public async Task PublishAsync_Should_CountAttemptsOn_When_FailingBatchIsRedelivered()
    {
        // arrange
        var observer = new Observer();
        await using var provider = await StartAsync(
            observer,
            new FailingRuns(int.MaxValue),
            b => b.AddResilience(
                p => p.On<Exception>().Redeliver([TimeSpan.Zero])));

        // act
        await PublishAsync(provider);
        await PublishAsync(provider);
        await observer.WaitAsync(DeadLettered, count: 2);

        // assert
        var events = observer.Of(AttemptStarted, AttemptFailed, Redelivered, DeadLettered);
        var published = observer.Of(Enqueued).Take(2).Select(c => c.MessageId).ToArray();
        var handler = typeof(OrderPlacedHandler);
        var expected = published
            .SelectMany(
                message => new (MessageDeliveryKind, string?, Type?, int?)[]
                {
                    (AttemptStarted, message, handler, 1),
                    (AttemptFailed, message, handler, 1),
                    (Redelivered, message, handler, 1),
                    (AttemptStarted, message, handler, 2),
                    (AttemptFailed, message, handler, 2),
                    (DeadLettered, message, handler, 2)
                })
            .ToArray();
        Assert.Equal(12, events.Length);
        Assert.Equal(
            expected,
            published
                .SelectMany(message => events.Where(e => e.MessageId == message))
                .Select(e => (e.Kind, e.MessageId, e.Consumer, e.Attempt)));
    }

    [Fact]
    public async Task PublishAsync_Should_CountOwnAttempts_When_ConsumerRunsBeforeBatchHandler()
    {
        // arrange
        var observer = new Observer();
        await using var provider = await StartAsync(
            observer,
            new FailingRuns(int.MaxValue),
            b => b.AddResilience(
                p => p.On<Exception>().Retry([TimeSpan.Zero]).ThenRedeliver([TimeSpan.Zero])),
            batchSize: 1,
            withAudit: true);

        // act
        await PublishAsync(provider);
        await observer.WaitAsync(DeadLettered);

        // assert
        var audit = typeof(OrderAuditHandler);
        var handler = typeof(OrderPlacedHandler);
        Assert.Equal(
            [
                (AttemptStarted, audit, 1),
                (AttemptStarted, handler, 1),
                (AttemptFailed, handler, 1),
                (Retrying, handler, 1),
                (AttemptStarted, handler, 2),
                (AttemptFailed, handler, 2),
                (RetriesExhausted, handler, 2),
                (Redelivered, handler, 2),
                (AttemptStarted, audit, 3),
                (AttemptStarted, handler, 3),
                (AttemptFailed, handler, 3),
                (Retrying, handler, 3),
                (AttemptStarted, handler, 4),
                (AttemptFailed, handler, 4),
                (RetriesExhausted, handler, 4),
                (RedeliveriesExhausted, handler, 4),
                (DeadLettered, handler, 4)
            ],
            observer
                .Of(
                    AttemptStarted,
                    AttemptFailed,
                    Retrying,
                    RetriesExhausted,
                    Redelivered,
                    RedeliveriesExhausted,
                    DeadLettered)
                .Select(e => (e.Kind, e.Consumer!, e.Attempt.GetValueOrDefault())));
    }

    [Fact]
    public async Task PublishAsync_Should_ReportNoAttempt_When_BatchFailsBeforeItsAttempt()
    {
        // arrange
        var observer = new Observer();
        var middleware = new ConsumerMiddlewareConfiguration(
            static (_, next) => context => context is IBatchConsumeContext
                ? throw new InvalidOperationException()
                : next(context),
            "ThrowBeforeAttempt");
        await using var provider = await StartAsync(
            observer,
            new FailingRuns(0),
            b =>
            {
                b.AddResilience(
                    p => p.On<Exception>().Redeliver([TimeSpan.Zero]));
                b.ConfigureMessageBus(bus => bus.UseConsume(middleware, before: "Retry"));
            },
            batchSize: 1,
            withAudit: true);

        // act
        await PublishAsync(provider);
        await observer.WaitAsync(DeadLettered);

        // assert
        var audit = typeof(OrderAuditHandler);
        var handler = typeof(OrderPlacedHandler);
        Assert.Equal(
            [
                (AttemptStarted, audit, 1),
                (Redelivered, handler, null),
                (AttemptStarted, audit, 1),
                (DeadLettered, handler, null)
            ],
            observer
                .Of(AttemptStarted, Redelivered, DeadLettered)
                .Select(e => (e.Kind, e.Consumer!, e.Attempt)));
    }

    private static async Task PublishAsync(IServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(new OrderPlaced(), TestToken);
    }

    private static async Task<ServiceProvider> StartAsync(
        Observer observer,
        FailingRuns failingRuns,
        Action<IMessageBusHostBuilder>? configure = null,
        int batchSize = 2,
        TimeProvider? clock = null,
        bool withAudit = false)
    {
        var builder = new ServiceCollection()
            .AddSingleton(clock ?? new FakeTimeProvider())
            .AddSingleton(failingRuns)
            .AddMessageBus()
            .AddDiagnosticEventListener(observer);

        builder.AddBatchHandler<OrderPlacedHandler>(o => o.MaxBatchSize = batchSize);

        if (withAudit)
        {
            builder.AddEventHandler<OrderAuditHandler>();
            builder.UseReceive(s_auditFirst, after: "ConsumerSelection");
        }

        builder.AddInMemory(
            t =>
            {
                var endpoint = t
                    .Endpoint("orders")
                    .MaxConcurrency(4)
                    .FaultEndpoint(new Uri("memory:///q/orders_error"));

                if (withAudit)
                {
                    endpoint.Handler<OrderAuditHandler>();
                }

                endpoint.Handler<OrderPlacedHandler>();
            });
        configure?.Invoke(builder);
        var provider = builder.Services.BuildServiceProvider(validateScopes: true);
        foreach (var service in provider.GetMessagingHostedServices())
        {
            await service.StartAsync(TestToken);
        }

        return provider;
    }

    public sealed record OrderPlaced;

    public sealed class FailingRuns(int count)
    {
        private int _runs;

        public bool Next() => Interlocked.Increment(ref _runs) <= count;
    }

    public sealed class OrderAuditHandler : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
            => default;
    }

    public sealed class OrderPlacedHandler(FailingRuns failingRuns)
        : IBatchEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(
            IMessageBatch<OrderPlaced> batch,
            CancellationToken cancellationToken)
            => failingRuns.Next() ? throw new InvalidOperationException() : default;
    }

    // An event is valid only while it is observed, so its values are copied here.
    private sealed record Observed(
        MessageDeliveryKind Kind,
        string? MessageId,
        string? ContextMessageId,
        string? DeliveryId,
        Type? Consumer,
        int? Attempt);

    private sealed class Observer : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly ConcurrentQueue<Observed> _events = new();
        private readonly ConcurrentDictionary<MessageDeliveryKind, SemaphoreSlim> _signals = new();

        public Observed[] Of(params MessageDeliveryKind[] kinds)
            => [.. _events.Where(e => kinds.Contains(e.Kind))];

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            _events.Enqueue(
                new Observed(
                    delivery.Kind,
                    delivery.Envelope?.MessageId,
                    (delivery.Context as IReceiveContext)?.MessageId,
                    delivery.DeliveryId,
                    delivery.Consumer?.Identity,
                    delivery.Attempt));
            Signal(delivery.Kind).Release();
        }

        public async Task WaitAsync(MessageDeliveryKind kind, int count = 1)
        {
            for (var i = 0; i < count; i++)
            {
                Assert.True(
                    await Signal(kind).WaitAsync(TimeSpan.FromSeconds(10), TestToken),
                    $"{kind} was not reported {count} times.");
            }
        }

        private SemaphoreSlim Signal(MessageDeliveryKind kind)
            => _signals.GetOrAdd(kind, _ => new(0));
    }
}
