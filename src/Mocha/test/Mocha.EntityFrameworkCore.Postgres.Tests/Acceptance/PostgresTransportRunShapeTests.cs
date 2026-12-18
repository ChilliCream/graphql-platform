using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Sagas;
using Mocha.Testing;
using Mocha.Transport.Postgres;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Acceptance;

public sealed class PostgresTransportRunShapeTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly TestRunOptions s_options = new()
    {
        Timeout = TimeSpan.FromMinutes(1),
        StopTimeout = TimeSpan.FromMinutes(1)
    };

    [Fact]
    public async Task RunAsync_Should_ReturnAfterBothSubscribers_When_EventHasTwoSubscribers()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(
            tracker,
            bus => bus.AddEventHandler<LedgerHandler>().AddEventHandler<NotifyHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var run = await tracker.RunAsync(() => bus.PublishAsync(new Paid(1), ct), s_options, ct);

        // assert
        run.ShouldHaveConsumed<Paid, LedgerHandler>(p => p.Id == 1);
        run.ShouldHaveConsumed<Paid, NotifyHandler>(p => p.Id == 1);
        Assert.Equal(2, run.Deliveries(MessageDeliveryKind.Acknowledged).Count);
        run.ShouldNotHaveConsumed<Overflow>();
        run.ShouldHaveNoFailures();
    }

    [Fact]
    public async Task RunAsync_Should_ReturnAfterLastHandler_When_ThreeHandlersFormAChain()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(
            tracker,
            bus => bus.AddEventHandler<FirstHandler>()
                .AddEventHandler<SecondHandler>()
                .AddEventHandler<ThirdHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var run = await tracker.RunAsync(() => bus.PublishAsync(new First(1), ct), s_options, ct);

        // assert
        run.ShouldHaveConsumed<Third>(t => t.Id == 1);
        Assert.Equal(3, run.Deliveries(MessageDeliveryKind.Acknowledged).Count);
        run.ShouldNotHaveConsumed<Overflow>();
        run.ShouldHaveNoFailures();
    }

    [Fact]
    public async Task RunAsync_Should_ReturnAfterTheReplyIsSettled_When_ActionAwaitsARequest()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(tracker, bus => bus.AddRequestHandler<QuoteHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        Quote? quote = null;

        // act
        var run = await tracker.RunAsync(
            async () => quote = await bus.RequestAsync(new GetQuote(1), ct),
            s_options,
            ct);

        // assert
        Assert.Equal(new Quote(1), quote);
        run.ShouldHaveConsumed<GetQuote>(q => q.Id == 1);
        Assert.Equal(2, run.Deliveries(MessageDeliveryKind.Acknowledged).Count);
        run.ShouldNotHaveConsumed<Overflow>();
        run.ShouldHaveNoFailures();
    }

    [Fact]
    public async Task RunAsync_Should_ReturnAfterTheSagaResponds_When_SagaSendsARequest()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(
            tracker,
            bus => bus.AddSaga<LoanSaga>().AddRequestHandler<FindHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        Receipt? receipt = null;

        // act
        var run = await tracker.RunAsync(
            async () => receipt = await bus.RequestAsync(new Borrow(25), ct),
            s_options,
            ct);

        // assert
        Assert.Equal(new Receipt(25), receipt);
        run.ShouldHaveConsumed<Find>(f => f.Id == 25);
        Assert.Equal(4, run.Deliveries(MessageDeliveryKind.Acknowledged).Count);
        run.ShouldNotHaveConsumed<Overflow>();
        run.ShouldHaveNoFailures();
    }

    [Fact]
    public async Task RunAsync_Should_ReturnAfterTheOtherProvider_When_TwoProvidersShareOneDatabase()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var shipping = await StartAsync(
            tracker,
            bus => bus.AddEventHandler<ShipHandler>().AddEventHandler<ShippedHandler>(),
            "shipping",
            connectionString);
        await using var orders = await StartAsync(
            tracker,
            bus => bus.AddEventHandler<LedgerHandler>(),
            "orders",
            connectionString);
        await using var scope = orders.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var run = await tracker.RunAsync(() => bus.PublishAsync(new Paid(1), ct), s_options, ct);

        // assert
        run.ShouldHaveConsumed<Shipped>(s => s.Id == 1);
        Assert.Equal(
            ["orders", "shipping"],
            run.Consumed<Paid>().Select(m => m.Host).Order());
        Assert.Equal(3, run.Deliveries(MessageDeliveryKind.Acknowledged).Count);
        run.ShouldNotHaveConsumed<Overflow>();
        run.ShouldHaveNoFailures();
    }

    [Fact]
    public async Task RunAsync_Should_ReturnAfterTheBatchIsHandled_When_HandlerCollectsABatch()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(
            tracker,
            bus => bus.AddBatchHandler<Shelver>(o =>
                {
                    o.MaxBatchSize = 2;
                    o.BatchTimeout = TimeSpan.FromSeconds(1);
                })
                .AddEventHandler<ShelvedHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var run = await tracker.RunAsync(
            async () =>
            {
                await bus.PublishAsync(new Loan(1), ct);
                await bus.PublishAsync(new Loan(2), ct);
            },
            s_options,
            ct);

        // assert
        Assert.Equal([1, 2], run.Consumed<Loan>().Select(m => ((Loan)m.Message!).Id).Order());
        Assert.Equal(2, run.Consumed<Shelved>().Sum(m => ((Shelved)m.Message!).Count));
        run.ShouldNotHaveConsumed<Overflow>();
        run.ShouldHaveNoFailures();
    }

    [Fact]
    public async Task RunAsync_Should_FailWithTheHandlerFailure_When_HandlerThrows()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(
            tracker,
            bus => bus.AddEventHandler<ChargeHandler>().AddEventHandler<LedgerHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var error = await Record.ExceptionAsync(
            () => tracker.RunAsync(() => bus.PublishAsync(new Charge(1), ct), s_options, ct));
        var next = await tracker.RunAsync(() => bus.PublishAsync(new Paid(2), ct), s_options, ct);

        // assert
        var failed = Assert.IsType<MessageTrackingException>(error);
        Assert.Equal(
            "The run failed: Charge HandlerFailed at ChargeHandler: InvalidOperationException: "
                + "declined. Set TestRunOptions.AllowFailures to assert on failures instead.",
            failed.Message[..^(Environment.NewLine.Length + failed.DiagnosticOutput.Length)]);
        Assert.Equal("declined", failed.InnerException?.Message);
        next.ShouldHaveConsumed<Paid, LedgerHandler>(p => p.Id == 2);
        next.ShouldNotHaveConsumed<Charge>();
    }

    [Fact]
    public async Task RunAsync_Should_Complete_When_AcknowledgementIsObservedBeforeEnqueued()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        var connectionString = await fixture.CreateDatabaseAsync();
        var acknowledged = new ManualResetEventSlim();
        await using var host = await AcceptanceHost.StartAsync((_, bus) =>
            bus.AddDiagnosticEventListener(new HoldEnqueued(acknowledged))
                .AddMessageTracking(tracker)
                .AddDiagnosticEventListener(new SignalAcknowledged(acknowledged))
                .AddEventHandler<LedgerHandler>()
                .AddPostgres(t => t.ConnectionString(connectionString)));
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var run = await tracker.RunAsync(() => bus.PublishAsync(new Paid(1), ct), s_options, ct);

        // assert
        var enqueued = Assert.Single(run.Deliveries(MessageDeliveryKind.Enqueued));
        var settled = Assert.Single(run.Deliveries(MessageDeliveryKind.Acknowledged));
        Assert.True(settled.Sequence < enqueued.Sequence);
        run.ShouldHaveConsumed<Paid, LedgerHandler>(p => p.Id == 1);
        run.ShouldNotHaveConsumed<Overflow>();
    }

    private async Task<AcceptanceHost> StartAsync(
        MessageTracker tracker,
        Action<IMessageBusHostBuilder> configure,
        string name = "default",
        string? connectionString = null)
    {
        connectionString ??= await fixture.CreateDatabaseAsync();
        return await AcceptanceHost.StartAsync((services, bus) =>
        {
            services.AddInMemorySagas();
            configure(bus.AddMessageTracking(tracker, name).AddEventHandler<OverflowHandler>());
            bus.AddPostgres(t => t.ConnectionString(connectionString));
        });
    }

    public sealed record Paid(int Id);

    public sealed record Shipped(int Id);

    public sealed record Overflow(int Id);

    public sealed record First(int Id);

    public sealed record Second(int Id);

    public sealed record Third(int Id);

    public sealed record GetQuote(int Id) : IEventRequest<Quote>;

    public sealed record Quote(int Id);

    public sealed record Borrow(int BookId) : IEventRequest<Receipt>;

    public sealed record Find(int Id) : IEventRequest<Book>;

    public sealed record Book(int Id);

    public sealed record Receipt(int BookId);

    public sealed record Loan(int Id);

    public sealed record Shelved(int Count);

    public sealed record Charge(int Id);

    public sealed class OverflowHandler : IEventHandler<Overflow>
    {
        public ValueTask HandleAsync(Overflow message, CancellationToken cancellationToken) => default;
    }

    public sealed class LedgerHandler : IEventHandler<Paid>
    {
        public ValueTask HandleAsync(Paid message, CancellationToken cancellationToken) => default;
    }

    public sealed class NotifyHandler(IMessageBus bus) : IEventHandler<Paid>
    {
        public ValueTask HandleAsync(Paid message, CancellationToken cancellationToken)
            => message.Id < 0 ? bus.PublishAsync(new Overflow(message.Id), cancellationToken) : default;
    }

    public sealed class ShipHandler(IMessageBus bus) : IEventHandler<Paid>
    {
        public ValueTask HandleAsync(Paid message, CancellationToken cancellationToken)
            => bus.PublishAsync(new Shipped(message.Id), cancellationToken);
    }

    public sealed class ShippedHandler(IMessageBus bus) : IEventHandler<Shipped>
    {
        public ValueTask HandleAsync(Shipped message, CancellationToken cancellationToken)
            => message.Id < 0 ? bus.PublishAsync(new Overflow(message.Id), cancellationToken) : default;
    }

    public sealed class FirstHandler(IMessageBus bus) : IEventHandler<First>
    {
        public ValueTask HandleAsync(First message, CancellationToken cancellationToken)
            => bus.PublishAsync(new Second(message.Id), cancellationToken);
    }

    public sealed class SecondHandler(IMessageBus bus) : IEventHandler<Second>
    {
        public ValueTask HandleAsync(Second message, CancellationToken cancellationToken)
            => bus.PublishAsync(new Third(message.Id), cancellationToken);
    }

    public sealed class ThirdHandler(IMessageBus bus) : IEventHandler<Third>
    {
        public ValueTask HandleAsync(Third message, CancellationToken cancellationToken)
            => message.Id < 0 ? bus.PublishAsync(new Overflow(message.Id), cancellationToken) : default;
    }

    public sealed class QuoteHandler : IEventRequestHandler<GetQuote, Quote>
    {
        public ValueTask<Quote> HandleAsync(GetQuote message, CancellationToken cancellationToken)
            => new(new Quote(message.Id));
    }

    public sealed class FindHandler : IEventRequestHandler<Find, Book>
    {
        public ValueTask<Book> HandleAsync(Find message, CancellationToken cancellationToken)
            => new(new Book(message.Id));
    }

    public sealed class Shelver(IMessageBus bus) : IBatchEventHandler<Loan>
    {
        public ValueTask HandleAsync(IMessageBatch<Loan> batch, CancellationToken cancellationToken)
            => bus.PublishAsync(new Shelved(batch.Count), cancellationToken);
    }

    public sealed class ShelvedHandler(IMessageBus bus) : IEventHandler<Shelved>
    {
        public ValueTask HandleAsync(Shelved message, CancellationToken cancellationToken)
            => message.Count < 0 ? bus.PublishAsync(new Overflow(0), cancellationToken) : default;
    }

    public sealed class ChargeHandler : IEventHandler<Charge>
    {
        public ValueTask HandleAsync(Charge message, CancellationToken cancellationToken)
            => throw new InvalidOperationException("declined");
    }

    public sealed class LoanState : SagaStateBase
    {
        public int BookId { get; init; }
    }

    public sealed class LoanSaga : Saga<LoanState>
    {
        protected override void Configure(ISagaDescriptor<LoanState> descriptor)
        {
            descriptor.Initially()
                .OnRequest<Borrow>()
                .StateFactory(m => new LoanState { BookId = m.BookId })
                .Send(s => new Find(s.BookId))
                .TransitionTo("Waiting");
            descriptor.During("Waiting").OnReply<Book>().TransitionTo("Done");
            descriptor.Finally("Done").Respond(s => new Receipt(s.BookId));
        }
    }

    private sealed class HoldEnqueued(ManualResetEventSlim acknowledged)
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.Enqueued
                && !acknowledged.Wait(AcceptanceHost.Deadline))
            {
                throw new TimeoutException("The queued message was not acknowledged.");
            }
        }
    }

    private sealed class SignalAcknowledged(ManualResetEventSlim acknowledged)
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.Acknowledged)
            {
                acknowledged.Set();
            }
        }
    }
}
