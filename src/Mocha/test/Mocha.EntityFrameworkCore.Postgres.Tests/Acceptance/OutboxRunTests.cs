using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Outbox;
using Mocha.Testing;
using Mocha.Transport.InMemory;
using Mocha.Transport.Postgres;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Acceptance;

public sealed class OutboxRunTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string WorkOutsideRuns =
        "Work was recorded outside a run, so no run waited for it or checked its failures. "
        + "Start it inside RunAsync or ContinueAsync, or keep the run that causes it "
        + "open until the work has finished.";

    private static readonly TestRunOptions s_options = new() { Timeout = TimeSpan.FromMinutes(1) };

    [Fact]
    public async Task RunAsync_Should_ReturnAtCommitAndLeaveLaterRelayOutsideRuns_When_RelayWaitIsOff()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(tracker, Transport.Postgres, MessagingWorkers.Runtime);
        var options = s_options with { WaitForOutboxRelay = false };

        // act
        var run = await tracker.RunAsync(
            () => PublishInTransactionAsync(host, new OrderPlaced(1), ct),
            options,
            ct);
        await using var session = tracker.BeginSession(AcceptanceHost.Deadline);
        await using var relay = await host.Services.StartMessageBusAsync(MessagingWorkers.Outbox, ct);
        await session.WaitForConsumedAsync<OrderPlaced, OrderPlacedHandler>(cancellationToken: ct);
        // The consumer can finish before the send of the relay has returned.
        await session.WaitForDeliveryAsync(MessageDeliveryKind.TransportSent, cancellationToken: ct);
        var outside = Record.Exception(tracker.ShouldHaveNoWorkOutsideRuns);

        // assert
        Assert.Single(run.Deliveries(MessageDeliveryKind.OutboxCommitted));
        Assert.Empty(run.Consumed);
        var reported = Assert.IsType<MessageTrackingException>(outside);
        Assert.Equal(WorkOutsideRuns, reported.Headline());
        Assert.Contains(" TransportSent OrderPlaced ", reported.DiagnosticOutput);
    }

    [Theory]
    [InlineData(Staging.BusInTransaction)]
    [InlineData(Staging.ContextSavedInTransaction)]
    [InlineData(Staging.ContextNeverSaved)]
    public async Task RunAsync_Should_Complete_When_StagedMessageIsAbandoned(Staging staging)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(tracker);

        // act
        var run = await tracker.RunAsync(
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
            s_options,
            ct);

        // assert
        Assert.Single(run.Deliveries(MessageDeliveryKind.OutboxRolledBack));
        Assert.Empty(run.Published<OrderPlaced>());
        Assert.Empty(run.Consumed);
    }

    [Fact]
    public async Task RunAsync_Should_Complete_When_CommittedMessageExpiresBeforeRelay()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(tracker);
        var expired = new PublishOptions { ExpirationTime = DateTimeOffset.UtcNow.AddMinutes(-1) };

        // act
        var run = await tracker.RunAsync(
            () => PublishInTransactionAsync(host, new OrderPlaced(1), ct, expired),
            s_options,
            ct);

        // assert
        Assert.Single(run.Deliveries(MessageDeliveryKind.Expired));
        Assert.Empty(run.Consumed);
    }

    [Fact]
    public async Task RunAsync_Should_Complete_When_RelayHandsCommittedMessageToScheduler()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(tracker);
        var later = new PublishOptions { ScheduledTime = DateTimeOffset.UtcNow.AddHours(1) };

        // act
        var run = await tracker.RunAsync(
            async () =>
            {
                await using var scope = host.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
                var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
                await db.Outbox(bus).PublishAsync(new OrderPlaced(1), later, ct);
                await db.SaveChangesAsync(ct);
            },
            s_options,
            ct);

        // assert
        Assert.Single(run.Scheduled);
        Assert.Empty(run.Consumed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_Complete_When_RelayIsObservedBeforeOutboxCommit(
        bool saveWithoutTransaction)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        var acknowledged = new DeliverySignal(MessageDeliveryKind.Acknowledged);
        var gate = new CommitAfterAcknowledgementGate(acknowledged.Reported);
        await using var host = await StartAsync(tracker, first: gate, last: acknowledged);
        gate.Relay = host.Services.GetRequiredKeyedService<IOutboxSignal>(typeof(TestDbContext));

        // act
        var run = await tracker.RunAsync(
            async () =>
            {
                if (saveWithoutTransaction)
                {
                    await using var scope = host.Services.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
                    var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
                    await db.Outbox(bus).PublishAsync(new OrderPlaced(1), ct);
                    await db.SaveChangesAsync(ct);
                }
                else
                {
                    await PublishInTransactionAsync(host, new OrderPlaced(1), ct);
                }
            },
            s_options,
            ct);

        // assert
        var facts = run.Timeline.Where(m => m.Delivery is not null).Select(m => m.Delivery).ToList();
        Assert.True(
            facts.IndexOf(MessageDeliveryKind.Acknowledged)
                < facts.IndexOf(MessageDeliveryKind.OutboxCommitted));
        Assert.Single(run.Consumed<OrderPlaced>());
    }

    [Fact]
    public async Task RunAsync_Should_LeaveNoWorkOutsideRuns_When_RelayReportsAfterRunReturned()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        var gate = new HoldRelayedGate();
        var passed = new DeliverySignal(MessageDeliveryKind.OutboxRelayed);
        await using var host = await StartAsync(tracker, first: gate, last: passed);
        await tracker.RunAsync(
            () => PublishInTransactionAsync(host, new OrderPlaced(1), ct),
            s_options,
            ct);

        // act
        gate.Release();
        await passed.Reported.WaitAsync(AcceptanceHost.Deadline, ct);
        var outside = Record.Exception(tracker.ShouldHaveNoWorkOutsideRuns);
        var second = await tracker.RunAsync(
            () => PublishInTransactionAsync(host, new OrderPlaced(2), ct),
            s_options,
            ct);

        // assert
        Assert.Null(outside);
        Assert.Single(second.Consumed<OrderPlaced>());
    }

    private async Task<AcceptanceHost> StartAsync(
        MessageTracker tracker,
        Transport transport = Transport.InMemory,
        MessagingWorkers workers = MessagingWorkers.All,
        IMessagingDiagnosticEventListener? first = null,
        IMessagingDiagnosticEventListener? last = null)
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
                if (last is not null)
                {
                    bus.AddDiagnosticEventListener(last);
                }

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

    // Registered before the tracker, so the tracker hears of a relayed row only after the release.
    private sealed class HoldRelayedGate : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly TaskCompletionSource _released =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _released.TrySetResult();

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.OutboxRelayed
                && !_released.Task.Wait(AcceptanceHost.Deadline))
            {
                throw new TimeoutException("The relayed row was not released.");
            }
        }
    }

    // Registered after the tracker, so the tracker has heard of the delivery by then.
    private sealed class DeliverySignal(MessageDeliveryKind kind)
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly TaskCompletionSource _reported =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Reported => _reported.Task;

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == kind)
            {
                _reported.TrySetResult();
            }
        }
    }

    // Registered before the tracker, so the tracker hears of the commit only after the wait.
    private sealed class CommitAfterAcknowledgementGate(Task acknowledged)
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        public IOutboxSignal? Relay { get; set; }

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.OutboxCommitted)
            {
                Relay!.Set();
                if (!acknowledged.Wait(AcceptanceHost.Deadline))
                {
                    throw new TimeoutException("The committed message was not relayed and acknowledged.");
                }
            }
        }
    }
}
