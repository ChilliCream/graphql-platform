using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Sagas;
using Mocha.TestHelpers;
using Mocha.Testing;
using Mocha.Transport.Postgres;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Acceptance;

public sealed class PostgresTransportShapeTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task PublishAsync_Should_BeConsumedByBothHandlers_When_TheEventHasTwoSubscribers()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartAsync(
            bus => bus.AddEventHandler<LedgerHandler>().AddEventHandler<NotifyHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new Paid(1), ct);
        await host.Harness.WaitUntilIdleAsync(ct);

        // assert
        Assert.Equal(
            [
                (typeof(LedgerHandler), new Paid(1)),
                (typeof(NotifyHandler), new Paid(1))
            ],
            host.Harness.Consumed()
                .Select(c => (c.Handler, c.Message))
                .OrderBy(c => c.Handler.Name));
        host.Harness.Verify();
    }

    [Fact]
    public async Task PublishAsync_Should_BeConsumedByEveryHandler_When_ThreeHandlersFormAChain()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartAsync(
            bus => bus.AddEventHandler<FirstHandler>()
                .AddEventHandler<SecondHandler>()
                .AddEventHandler<ThirdHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new First(1), ct);
        await host.Harness.WaitUntilIdleAsync(ct);

        // assert
        Assert.Equal(
            [
                (typeof(FirstHandler), new First(1)),
                (typeof(SecondHandler), new Second(1)),
                (typeof(ThirdHandler), new Third(1))
            ],
            host.Harness.Consumed()
                .Select(c => (c.Handler, c.Message))
                .OrderBy(c => c.Handler.Name));
        host.Harness.Verify();
    }

    [Fact]
    public async Task RequestAsync_Should_ReturnTheReplyAndLeaveNoWork_When_AHandlerAnswers()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartAsync(bus => bus.AddRequestHandler<QuoteHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var quote = await bus.RequestAsync(new GetQuote(1), ct);
        await host.Harness.WaitUntilIdleAsync(ct);

        // assert
        Assert.Equal(new Quote(1), quote);
        Assert.Single(host.Harness.Requested());
        Assert.Single(host.Harness.Replied());
        Assert.Equal(new GetQuote(1), Assert.Single(host.Harness.Consumed()).Message);
        host.Harness.Verify();
    }

    [Fact]
    public async Task RequestAsync_Should_ReturnTheReceipt_When_ASagaSendsARequest()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartAsync(
            bus => bus.AddSaga<LoanSaga>().AddRequestHandler<FindHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var receipt = await bus.RequestAsync(new Borrow(25), ct);
        await host.Harness.WaitUntilIdleAsync(ct);

        // assert
        Assert.Equal(new Receipt(25), receipt);
        Assert.Equal(
            [
                (typeof(LoanSaga), new Book(25)),
                (typeof(LoanSaga), new Borrow(25)),
                (typeof(FindHandler), new Find(25))
            ],
            host.Harness.Consumed()
                .Select(c => (c.Handler, c.Message))
                .OrderBy(c => c.Message.GetType().Name));
        host.Harness.Verify();
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_CoverBothHosts_When_TheyShareOneDatabase()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var shipping = await StartAsync(
            bus => bus.AddEventHandler<ShipHandler>().AddEventHandler<ShippedHandler>(),
            connectionString);
        await using var orders = await StartAsync(
            bus => bus.AddEventHandler<LedgerHandler>(),
            connectionString);
        await using var scope = orders.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new Paid(1), ct);
        await MessageBusTestHarness.WaitUntilIdleAsync([orders.Harness, shipping.Harness], ct);

        // assert
        Assert.Equal(typeof(LedgerHandler), Assert.Single(orders.Harness.Consumed()).Handler);
        Assert.Equal(
            [
                (typeof(ShipHandler), new Paid(1)),
                (typeof(ShippedHandler), new Shipped(1))
            ],
            shipping.Harness.Consumed()
                .Select(c => (c.Handler, c.Message))
                .OrderBy(c => c.Handler.Name, StringComparer.Ordinal));
        orders.Harness.Verify();
        shipping.Harness.Verify();
        await orders.Harness.ResetAsync(ct);
        await shipping.Harness.ResetAsync(ct);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_CoverThePublishOfTheBatch_When_AHandlerCollectsABatch()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartAsync(
            bus => bus.AddBatchHandler<Shelver>(o =>
                {
                    o.MaxBatchSize = 2;
                    o.BatchTimeout = TimeSpan.FromSeconds(1);
                })
                .AddEventHandler<ShelvedHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new Loan(1), ct);
        await bus.PublishAsync(new Loan(2), ct);
        await host.Harness.WaitUntilIdleAsync(ct);

        // assert
        Assert.Equal(
            [1, 2],
            host.Harness.Consumed<Shelved>().SelectMany(c => c.Message.Loans).Order());
        host.Harness.Verify();
    }

    [Fact]
    public async Task PublishAsync_Should_BeListedAsFailedUntilTheReset_When_TheHandlerThrows()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartAsync(
            bus => bus.AddEventHandler<ChargeHandler>().AddEventHandler<LedgerHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new Charge(1), ct);
        await host.Harness.WaitUntilIdleAsync(ct);
        var failed = Assert.Single(host.Harness.Failed<Charge>());
        await host.Harness.ResetAsync(ct);
        await bus.PublishAsync(new Paid(2), ct);
        await host.Harness.WaitUntilIdleAsync(ct);

        // assert
        Assert.Equal(
            (typeof(ChargeHandler), "declined"),
            (failed.Handler, failed.Exception.Message));
        Assert.Equal(new Paid(2), Assert.Single(host.Harness.Consumed()).Message);
        Assert.Empty(host.Harness.Failed());
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Return_When_TheAcknowledgementIsObservedBeforeEnqueued()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        await using var host = await AcceptanceHost.StartAsync((services, bus) =>
        {
            // Before the listener of the harness, so that the harness hears Enqueued late.
            services.Insert(
                0,
                ServiceDescriptor.Singleton<IMessagingDiagnosticEventListener>(
                    new HoldEnqueued(recorder, ct)));
            bus.AddDiagnosticEventListener(recorder)
                .AddEventHandler<LedgerHandler>()
                .AddPostgres(t => t.ConnectionString(connectionString));
        });
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new Paid(1), ct);
        await host.Harness.WaitUntilIdleAsync(ct);

        // assert
        Assert.Equal(
            [MessageDeliveryKind.Acknowledged, MessageDeliveryKind.Enqueued],
            recorder
                .Of(MessageDeliveryKind.Enqueued, MessageDeliveryKind.Acknowledged)
                .Select(f => f.Kind));
        Assert.Equal(new Paid(1), Assert.Single(host.Harness.Consumed()).Message);
        host.Harness.Verify();
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_CoverTheQueuedMessage_When_TheSecondQueueIsBlocked()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        var plug = new Plug();
        var firstStep = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await AcceptanceHost.StartAsync((services, bus) =>
        {
            services.AddSingleton(plug).AddSingleton(firstStep);
            bus.AddEventHandler<StepAHandler>()
                .AddEventHandler<StepBHandler>()
                .AddEventHandler<StepCHandler>()
                .AddPostgres(t =>
                {
                    t.ConnectionString(connectionString);
                    // One delivery at a time, so that the held one blocks the queue.
                    t.Endpoint("step-b").Handler<StepBHandler>().MaxConcurrency(1);
                });
        });
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(new StepB(0, Plug: true), ct);
        await plug.Entered.WaitAsync(ct);

        // act
        await bus.PublishAsync(new StepA(1), ct);
        var wait = host.Harness.WaitUntilIdleAsync(ct);
        await firstStep.Task.WaitAsync(ct);
        var completedWhileBlocked = wait.IsCompleted;
        plug.Release();
        await wait;

        // assert
        Assert.False(completedWhileBlocked);
        Assert.Equal(
            [
                (typeof(StepAHandler), new StepA(1)),
                (typeof(StepBHandler), new StepB(0, Plug: true)),
                (typeof(StepBHandler), new StepB(1)),
                (typeof(StepCHandler), new StepC(1))
            ],
            host.Harness.Consumed()
                .Select(c => (c.Handler, c.Message))
                .OrderBy(c => c.Message.ToString(), StringComparer.Ordinal));
        host.Harness.Verify();
    }

    [Fact]
    public async Task PublishAsync_Should_ListTheMessageAsScheduledOnly_When_ItIsDueInThePast()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartAsync(bus => bus.AddEventHandler<ReminderHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var due = new PublishOptions { ScheduledTime = DateTimeOffset.UtcNow.AddMinutes(-1) };

        // act
        await bus.PublishAsync(new Reminder(1), due, ct);
        await host.Harness.WaitUntilIdleAsync(ct);

        // assert
        Assert.Equal(new Reminder(1), Assert.Single(host.Harness.Scheduled()).Message);
        Assert.Equal(new Reminder(1), Assert.Single(host.Harness.Consumed()).Message);
        Assert.Empty(host.Harness.Published());
        host.Harness.Verify();
    }

    private async Task<AcceptanceHost> StartAsync(
        Action<IMessageBusHostBuilder> configure,
        string? connectionString = null)
    {
        connectionString ??= await fixture.CreateDatabaseAsync();
        return await AcceptanceHost.StartAsync((services, bus) =>
        {
            services.AddInMemorySagas();
            configure(bus);
            bus.AddPostgres(t => t.ConnectionString(connectionString));
        });
    }

    public sealed record Paid(int Id);

    public sealed record Shipped(int Id);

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

    public sealed record Shelved(int[] Loans);

    public sealed record Charge(int Id);

    public sealed record StepA(int Id);

    public sealed record StepB(int Id, bool Plug = false);

    public sealed record StepC(int Id);

    public sealed record Reminder(int Id);

    public sealed class Plug
    {
        private readonly TaskCompletionSource _entered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource _released =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Entered => _entered.Task;

        public void Release() => _released.TrySetResult();

        public Task HoldAsync(CancellationToken cancellationToken)
        {
            _entered.TrySetResult();
            return _released.Task.WaitAsync(cancellationToken);
        }
    }

    public sealed class LedgerHandler : IEventHandler<Paid>
    {
        public ValueTask HandleAsync(Paid message, CancellationToken cancellationToken) => default;
    }

    public sealed class NotifyHandler : IEventHandler<Paid>
    {
        public ValueTask HandleAsync(Paid message, CancellationToken cancellationToken) => default;
    }

    public sealed class ShipHandler(IMessageBus bus) : IEventHandler<Paid>
    {
        public ValueTask HandleAsync(Paid message, CancellationToken cancellationToken)
            => bus.PublishAsync(new Shipped(message.Id), cancellationToken);
    }

    public sealed class ShippedHandler : IEventHandler<Shipped>
    {
        public ValueTask HandleAsync(Shipped message, CancellationToken cancellationToken)
            => default;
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

    public sealed class ThirdHandler : IEventHandler<Third>
    {
        public ValueTask HandleAsync(Third message, CancellationToken cancellationToken) => default;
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
            => bus.PublishAsync(new Shelved([.. batch.Select(l => l.Id)]), cancellationToken);
    }

    public sealed class ShelvedHandler : IEventHandler<Shelved>
    {
        public ValueTask HandleAsync(Shelved message, CancellationToken cancellationToken)
            => default;
    }

    public sealed class ChargeHandler : IEventHandler<Charge>
    {
        public ValueTask HandleAsync(Charge message, CancellationToken cancellationToken)
            => throw new InvalidOperationException("declined");
    }

    public sealed class StepAHandler(IMessageBus bus, TaskCompletionSource handled)
        : IEventHandler<StepA>
    {
        public async ValueTask HandleAsync(StepA message, CancellationToken cancellationToken)
        {
            await bus.PublishAsync(new StepB(message.Id), cancellationToken);
            handled.TrySetResult();
        }
    }

    public sealed class StepBHandler(IMessageBus bus, Plug plug) : IEventHandler<StepB>
    {
        public async ValueTask HandleAsync(StepB message, CancellationToken cancellationToken)
        {
            if (message.Plug)
            {
                await plug.HoldAsync(cancellationToken);
                return;
            }

            await bus.PublishAsync(new StepC(message.Id), cancellationToken);
        }
    }

    public sealed class StepCHandler : IEventHandler<StepC>
    {
        public ValueTask HandleAsync(StepC message, CancellationToken cancellationToken) => default;
    }

    public sealed class ReminderHandler : IEventHandler<Reminder>
    {
        public ValueTask HandleAsync(Reminder message, CancellationToken cancellationToken) => default;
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

    // Holds the report of the queued message until the recorder has its acknowledgement.
    private sealed class HoldEnqueued(
        DeliveryRecorder recorder,
        CancellationToken cancellationToken)
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.Enqueued)
            {
                recorder
                    .WaitAsync(MessageDeliveryKind.Acknowledged, 1, cancellationToken)
                    .GetAwaiter()
                    .GetResult();
            }
        }
    }
}
