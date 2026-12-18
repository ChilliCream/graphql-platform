#if NET9_0_OR_GREATER
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Outbox;
using Mocha.TestHelpers;
using Mocha.Testing;
using Mocha.Transport.InMemory;
using Mocha.Transport.Postgres;
using Xunit.Sdk;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Acceptance;

public sealed class OutboxRunTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly TestRunOptions s_shortTimeout = new() { Timeout = TimeSpan.FromSeconds(5) };

    [Fact]
    [Trait("KnownDefect", "B3")]
    public async Task RunAsync_Should_ReturnAfterConsumer_When_RelayWaitIsOffOnPostgresTransport()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(tracker, Transport.Postgres, MessagingWorkers.Runtime);
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var options = new TestRunOptions { WaitForOutboxRelay = false };

        // act
        var pending = tracker.RunAsync(
            () =>
            {
                PublishInTransactionWithoutYielding(db, bus, new OrderPlaced(1));
                return default;
            },
            options,
            ct);
        await using var relay = await host.Services.StartMessageBusAsync(MessagingWorkers.Outbox, ct);

        // assert
        await KnownDefect.ExpectAsync<XunitException>("B3", async () =>
        {
            var run = await pending;
            Assert.Single(run.Consumed<OrderPlaced>());
        });
    }

    [Theory]
    [InlineData(Staging.BusInTransaction)]
    [InlineData(Staging.ContextSavedInTransaction)]
    [InlineData(Staging.ContextNeverSaved)]
    [Trait("KnownDefect", "B6")]
    public async Task RunAsync_Should_Complete_When_StagedMessageIsAbandoned(Staging staging)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(tracker);

        // act
        var pending = tracker.RunAsync(
            async () =>
            {
                await using var scope = host.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
                var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
                switch (staging)
                {
                    case Staging.BusInTransaction:
                        await db.Database.BeginTransactionAsync(ct);
                        await bus.PublishAsync(new OrderPlaced(1), ct);
                        break;

                    case Staging.ContextSavedInTransaction:
                        await db.Database.BeginTransactionAsync(ct);
                        await db.Outbox(bus).PublishAsync(new OrderPlaced(1), ct);
                        await db.SaveChangesAsync(ct);
                        break;

                    default:
                        await db.Outbox(bus).PublishAsync(new OrderPlaced(1), ct);
                        break;
                }
            },
            s_shortTimeout,
            ct);

        // assert
        await KnownDefect.ExpectAsync<MessageTrackingException>("B6", async () =>
        {
            var run = await pending;
            Assert.Empty(run.Published<OrderPlaced>());
            Assert.Empty(run.Consumed);
        });
    }

    [Fact]
    [Trait("KnownDefect", "B6")]
    public async Task RunAsync_Should_Complete_When_CommittedMessageExpiresBeforeRelay()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(tracker);
        var expired = new PublishOptions { ExpirationTime = DateTimeOffset.UtcNow.AddMinutes(-1) };

        // act
        var pending = tracker.RunAsync(
            () => PublishInTransactionAsync(host, new OrderPlaced(1), ct, expired),
            s_shortTimeout,
            ct);

        // assert
        await KnownDefect.ExpectAsync<MessageTrackingException>("B6", async () =>
        {
            var run = await pending;
            Assert.Single(run.Deliveries(MessageDeliveryKind.Expired));
            Assert.Empty(run.Consumed);
        });
    }

    [Fact]
    [Trait("KnownDefect", "B6")]
    public async Task RunAsync_Should_Complete_When_RelayHandsCommittedMessageToScheduler()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(tracker);
        var later = new PublishOptions { ScheduledTime = DateTimeOffset.UtcNow.AddHours(1) };

        // act
        var pending = tracker.RunAsync(
            async () =>
            {
                await using var scope = host.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
                var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
                await db.Outbox(bus).PublishAsync(new OrderPlaced(1), later, ct);
                await db.SaveChangesAsync(ct);
            },
            s_shortTimeout,
            ct);

        // assert
        await KnownDefect.ExpectAsync<MessageTrackingException>("B6", async () =>
        {
            var run = await pending;
            Assert.Single(run.Scheduled);
            Assert.Empty(run.Consumed);
        });
    }

    [Fact]
    [Trait("KnownDefect", "B6")]
    public async Task RunAsync_Should_Complete_When_RelayIsObservedBeforeOutboxCommit()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        var gate = new CommitAfterAcknowledgementGate();
        await using var host = await StartAsync(tracker, first: gate);
        gate.Relay = host.Services.GetRequiredKeyedService<IOutboxSignal>(typeof(TestDbContext));

        // act
        var pending = tracker.RunAsync(
            () => PublishInTransactionAsync(host, new OrderPlaced(1), ct),
            s_shortTimeout,
            ct);

        // assert
        await KnownDefect.ExpectAsync<MessageTrackingException>("B6", async () =>
        {
            var run = await pending;
            Assert.Single(run.Consumed<OrderPlaced>());
        });
    }

    private async Task<AcceptanceHost> StartAsync(
        MessageTracker tracker,
        Transport transport = Transport.InMemory,
        MessagingWorkers workers = MessagingWorkers.All,
        IMessagingDiagnosticEventListener? first = null)
    {
        var connectionString = await fixture.CreateDatabaseAsync();
        return await AcceptanceHost.StartAsync(
            (services, bus) =>
            {
                services.AddDbContext<TestDbContext>(o => o.UseTestNpgsql(connectionString));
                if (first is not null)
                {
                    bus.AddDiagnosticEventListener(first);
                }

                bus.AddMessageTracking(tracker)
                    .AddEntityFramework<TestDbContext>(ef => ef.UsePostgresOutbox())
                    .AddEventHandler<OrderPlacedHandler>();
                if (transport == Transport.Postgres)
                {
                    bus.AddPostgres(t => t.ConnectionString(connectionString));
                }
                else
                {
                    bus.AddInMemory();
                }
            },
            workers,
            async provider =>
            {
                await using var scope = provider.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
                await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            });
    }

    private static async ValueTask PublishInTransactionAsync(
        AcceptanceHost host,
        OrderPlaced message,
        CancellationToken cancellationToken,
        PublishOptions options = default)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await bus.PublishAsync(message, options, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static void PublishInTransactionWithoutYielding(TestDbContext db, IMessageBus bus, OrderPlaced message)
    {
        using var transaction = db.Database.BeginTransaction();
        bus.PublishAsync(message, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        transaction.Commit();
    }

    public enum Staging
    {
        BusInTransaction,
        ContextSavedInTransaction,
        ContextNeverSaved
    }

    public sealed record OrderPlaced(int Id);

    public sealed class OrderPlacedHandler : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken) => default;
    }

    private enum Transport
    {
        InMemory,
        Postgres
    }

    private sealed class CommitAfterAcknowledgementGate : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly TaskCompletionSource _acknowledged = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IOutboxSignal? Relay { get; set; }

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.Acknowledged)
            {
                _acknowledged.TrySetResult();
            }
            else if (delivery.Kind == MessageDeliveryKind.OutboxCommitted)
            {
                Relay!.Set();
                if (!_acknowledged.Task.Wait(AcceptanceHost.Deadline))
                {
                    throw new TimeoutException("The committed message was not relayed and acknowledged.");
                }
            }
        }
    }
}
#endif
