using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Middlewares;
using Mocha.Transport.InMemory;
using static Mocha.MessageDeliveryKind;

namespace Mocha.Tests.Instrumentation;

public sealed class BatchDeliveryEventTests
{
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
        TimeProvider? clock = null)
    {
        var builder = new ServiceCollection()
            .AddSingleton(clock ?? new FakeTimeProvider())
            .AddSingleton(failingRuns)
            .AddMessageBus()
            .AddDiagnosticEventListener(observer)
            .AddBatchHandler<OrderPlacedHandler>(o => o.MaxBatchSize = batchSize);
        builder.AddInMemory(
            t => t
                .Endpoint("orders")
                .Handler<OrderPlacedHandler>()
                .MaxConcurrency(4)
                .FaultEndpoint(new Uri("memory:///q/orders_error")));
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
