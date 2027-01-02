using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Outbox;
using Mocha.Sagas;
using Mocha.Scheduling;
using Mocha.Transport.InMemory;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Acceptance;

/// <summary>
/// The harness on messages that the scheduler of a DbContext stores, which a transport without a
/// scheduling store of its own needs.
/// </summary>
public sealed class HarnessStoredSchedulerTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    private static readonly Guid s_orderId = new("0199c000-0000-7000-8000-000000000001");
    private static readonly TimeSpan s_day = TimeSpan.FromDays(1);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AdvanceAsync_Should_DeliverTheMessage_When_ItsDayHasCome()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var due = clock.GetUtcNow() + s_day;
        await using var host = await StartAsync(clock, HandleReminders(clock));
        await ScheduleAsync(host, new Reminder(1), due);
        await host.Harness.WaitUntilIdleAsync(TestToken);
        var scheduled = Assert.Single(host.Harness.Scheduled());
        var consumedBefore = host.Harness.Consumed();

        // act
        await host.Harness.AdvanceAsync(s_day, TestToken);

        // assert
        Assert.Equal((new Reminder(1), due), (scheduled.Message, scheduled.ScheduledTime));
        Assert.Empty(consumedBefore);
        Assert.Single(host.Harness.Consumed<Reminder>());
        Assert.Single(host.Harness.Scheduled());
        host.Harness.Verify();
    }

    [Fact]
    public async Task AdvanceAsync_Should_DeliverEachAtItsTime_When_TwoMessagesAreScheduled()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var start = clock.GetUtcNow();
        var timeline = new Timeline(clock);
        await using var host = await StartAsync(clock, HandleReminders(clock, timeline));
        await ScheduleAsync(host, new Reminder(2), start.AddHours(2));
        await ScheduleAsync(host, new Reminder(1), start.AddHours(1));

        // act
        await host.Harness.AdvanceAsync(TimeSpan.FromHours(3), TestToken);

        // assert
        Assert.Equal([(1, start.AddHours(1)), (2, start.AddHours(2))], timeline.Entries);
    }

    [Fact]
    public async Task AdvanceToNextRedeliveryAsync_Should_RunTheNextAttempt_When_AHandlerFails()
    {
        // arrange
        await using var host = await StartAsync(
            new FakeTimeProvider(),
            bus => bus
                .AddResilience(
                    policy => policy
                        .On<InvalidOperationException>()
                        .Retry(1, TimeSpan.Zero, RetryBackoffType.Constant)
                        .ThenRedeliver([TimeSpan.FromHours(1)]))
                .AddEventHandler<DecliningHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(new Reminder(1), TestToken);
        await host.Harness.WaitUntilIdleAsync(TestToken);
        var failedBefore = host.Harness.Failed<Reminder>();

        // act
        await host.Harness.AdvanceToNextRedeliveryAsync<Reminder>(TestToken);

        // assert
        Assert.Equal([1, 2], failedBefore.Select(f => f.Attempt));
        Assert.Equal([1, 2, 3, 4], host.Harness.Failed<Reminder>().Select(f => f.Attempt));
        Assert.Empty(host.Harness.Scheduled());
    }

    [Fact]
    public async Task AdvanceAsync_Should_DeliverNothing_When_TheSchedulingIsRolledBack()
    {
        // arrange
        var clock = new FakeTimeProvider();
        await using var host = await StartAsync(clock, HandleReminders(clock));
        await using var scope = host.Services.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await bus.SchedulePublishAsync(new Reminder(1), clock.GetUtcNow() + s_day, TestToken);
        await transaction.RollbackAsync(TestToken);

        // act
        await host.Harness.AdvanceAsync(s_day, TestToken);

        // assert
        Assert.Empty(host.Harness.Scheduled());
        Assert.Empty(host.Harness.Consumed());
        Assert.Equal("Nothing was recorded.", host.Harness.ToString());
    }

    [Fact]
    public async Task Scheduled_Should_ListTheMessage_When_TheOpenTransactionCommits()
    {
        // arrange
        var clock = new FakeTimeProvider();
        await using var host = await StartAsync(clock, HandleReminders(clock));
        await using var scope = host.Services.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await bus.SchedulePublishAsync(new Reminder(1), clock.GetUtcNow() + s_day, TestToken);
        await host.Harness.WaitUntilIdleAsync(TestToken);
        var whileOpen = host.Harness.Scheduled();

        // act
        await transaction.CommitAsync(TestToken);
        await host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Empty(whileOpen);
        Assert.Single(host.Harness.Scheduled<Reminder>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WaitUntilIdleAsync_Should_CoverTheMessage_When_TheCancellationIsRolledBack(
        bool advancesWithTheHarness)
    {
        // arrange
        var clock = new FakeTimeProvider();
        await using var host = await StartAsync(clock, HandleReminders(clock));
        var token = await ScheduleAsync(host, new Reminder(1), clock.GetUtcNow() + s_day);
        await using var scope = host.Services.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        var cancelled = await bus.CancelScheduledMessageAsync(token, TestToken);
        await transaction.RollbackAsync(TestToken);

        // act
        if (advancesWithTheHarness)
        {
            await host.Harness.AdvanceAsync(s_day, TestToken);
        }
        else
        {
            clock.Advance(s_day);
            await host.Harness.WaitUntilIdleAsync(TestToken);
        }

        // assert
        Assert.True(cancelled);
        Assert.Single(host.Harness.Consumed<Reminder>());
    }

    [Fact]
    public async Task AdvanceAsync_Should_DeliverNothing_When_TheCancellationIsCommitted()
    {
        // arrange
        var clock = new FakeTimeProvider();
        await using var host = await StartAsync(clock, HandleReminders(clock));
        var token = await ScheduleAsync(host, new Reminder(1), clock.GetUtcNow() + s_day);
        await using var scope = host.Services.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        var cancelled = await bus.CancelScheduledMessageAsync(token, TestToken);
        await transaction.CommitAsync(TestToken);

        // act
        await host.Harness.AdvanceAsync(s_day, TestToken);

        // assert
        Assert.True(cancelled);
        Assert.Single(host.Harness.Scheduled<Reminder>());
        Assert.Empty(host.Harness.Consumed());
        host.Harness.Verify();
    }

    [Fact]
    public async Task Scheduled_Should_ListTheMessage_When_ALaterCancellationRollsBackFirst()
    {
        // arrange
        var clock = new FakeTimeProvider();
        await using var host = await StartAsync(clock, HandleReminders(clock));
        var cancelled = false;
        // The application owns this transaction, so the bus reports its outcome only when the
        // context is disposed.
        await using (var joined = host.Services.CreateAsyncScope())
        {
            var (db, bus) = Resolve(joined);
            await db.Database.OpenConnectionAsync(TestToken);
            await using var external =
                await db.Database.GetDbConnection().BeginTransactionAsync(TestToken);
            await db.Database.UseTransactionAsync(external, TestToken);
            var scheduling = await bus.SchedulePublishAsync(
                new Reminder(1),
                clock.GetUtcNow() + s_day,
                TestToken);
            await external.CommitAsync(TestToken);

            await using var other = host.Services.CreateAsyncScope();
            var (otherDb, otherBus) = Resolve(other);
            await using var transaction = await otherDb.Database.BeginTransactionAsync(TestToken);
            cancelled = await otherBus.CancelScheduledMessageAsync(scheduling.Token!, TestToken);
            await transaction.RollbackAsync(TestToken);
        }

        // act
        await host.Harness.AdvanceAsync(s_day, TestToken);

        // assert
        Assert.True(cancelled);
        Assert.Single(host.Harness.Scheduled<Reminder>());
        Assert.Single(host.Harness.Consumed<Reminder>());
    }

    [Fact]
    public async Task AdvanceAsync_Should_DeliverTheMessage_When_ItGoesThroughTheOutbox()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var due = clock.GetUtcNow() + s_day;
        await using var host = await StartAsync(
            clock,
            HandleReminders(clock),
            ef => ef.UsePostgresOutbox());
        await using var scope = host.Services.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await bus.SchedulePublishAsync(new Reminder(1), due, TestToken);
        await transaction.CommitAsync(TestToken);
        await host.Harness.WaitUntilIdleAsync(TestToken);
        var scheduled = Assert.Single(host.Harness.Scheduled());
        var consumedBefore = host.Harness.Consumed();

        // act
        await host.Harness.AdvanceAsync(s_day, TestToken);

        // assert
        Assert.Equal(due, scheduled.ScheduledTime);
        Assert.Empty(consumedBefore);
        Assert.Single(host.Harness.Consumed<Reminder>());
        Assert.Single(host.Harness.Scheduled());
    }

    [Fact]
    public async Task AdvanceAsync_Should_NameTheFailure_When_TheDueMessageCannotBeSent()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var failed = new RelayFailure();
        await using var host = await StartAsync(
            clock,
            bus =>
            {
                HandleReminders(clock)(bus);
                bus.AddDiagnosticEventListener(failed);
            });
        var dispatch = new ScriptedDispatch(
            _ => throw new InvalidOperationException("The broker is unreachable."));
        dispatch.InterceptPublishEndpoint<Reminder>(
            (MessagingRuntime)host.Services.GetRequiredService<IMessagingRuntime>());
        await ScheduleAsync(host, new Reminder(1), clock.GetUtcNow() + s_day);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var advance = host.Harness.AdvanceAsync(s_day, cancellation.Token);
        await failed.Reported.Task.WaitAsync(TestToken);

        // act
        await cancellation.CancelAsync();
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => advance);

        // assert
        Assert.Equal(
            "The wait was cancelled while the host was still busy.\n\n"
            + "  HarnessStoredSchedulerTests.Reminder  scheduled outside a handler\n"
            + "  └─ due since 2000-01-02T00:00:00.0000000Z, not delivered; the send failed: "
            + "The broker is unreachable.",
            error.Message);
    }

    [Fact]
    public async Task AdvanceAsync_Should_DeliverNothing_When_TheHostWasReset()
    {
        // arrange
        var clock = new FakeTimeProvider();
        await using var host = await StartAsync(clock, HandleReminders(clock));
        await ScheduleAsync(host, new Reminder(1), clock.GetUtcNow() + s_day);
        await host.Harness.WaitUntilIdleAsync(TestToken);
        await host.Harness.ResetAsync(TestToken);

        // act
        await host.Harness.AdvanceAsync(s_day, TestToken);

        // assert
        Assert.Empty(host.Harness.Consumed());
        Assert.Empty(host.Harness.Scheduled());
    }

    [Fact]
    public async Task AdvanceAsync_Should_TimeTheSagaOut_When_ItsTimeoutIsStored()
    {
        // arrange
        await using var host = await StartAsync(
            new FakeTimeProvider(),
            bus => bus.AddSaga<PaymentSaga>(),
            ef => ef.AddPostgresSagas());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(new PaymentStarted(s_orderId), TestToken);
        await host.Harness.WaitUntilIdleAsync(TestToken);
        var expiredBefore = host.Harness.Published<PaymentExpired>();

        // act
        await host.Harness.AdvanceAsync(TimeSpan.FromHours(1), TestToken);

        // assert
        Assert.Empty(expiredBefore);
        Assert.Single(host.Harness.Published<PaymentExpired>());
        host.Harness.Verify();
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Return_When_TheSystemClockIsNotYetDue()
    {
        // arrange
        var clock = TimeProvider.System;
        await using var host = await StartAsync(clock, HandleReminders(clock));
        await ScheduleAsync(host, new Reminder(1), clock.GetUtcNow() + s_day);

        // act
        await host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Single(host.Harness.Scheduled<Reminder>());
        Assert.Empty(host.Harness.Consumed());
        host.Harness.Verify();
    }

    private async Task<AcceptanceHost> StartAsync(
        TimeProvider clock,
        Action<IMessageBusHostBuilder> configure,
        Action<IEntityFrameworkCoreBuilder>? persistence = null)
    {
        var connectionString = await fixture.CreateDatabaseAsync();

        return await AcceptanceHost.StartAsync(
            (services, bus) =>
            {
                services.AddSingleton(clock);
                services.AddDbContext<TestDbContext>(o => o.UseTestNpgsql(connectionString));
                bus.AddEntityFramework<TestDbContext>(
                    ef =>
                    {
                        ef.UsePostgresScheduling();
                        ef.UseTransaction();
                        persistence?.Invoke(ef);
                    });
                configure(bus);
                // A transport with a scheduling store of its own does not use the one of the
                // DbContext, and this one is added without.
                bus.ConfigureMessageBus(
                    b => b.AddTransport(new InMemoryMessagingTransport(static _ => { })));
            },
            prepare: async provider =>
            {
                await using var scope = provider.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
                await db.Database.EnsureCreatedAsync(TestToken);
            });
    }

    private static Action<IMessageBusHostBuilder> HandleReminders(
        TimeProvider clock,
        Timeline? timeline = null)
        => bus =>
        {
            bus.Services.AddSingleton(timeline ?? new Timeline(clock));
            bus.AddEventHandler<ReminderHandler>();
        };

    private static (TestDbContext Db, IMessageBus Bus) Resolve(AsyncServiceScope scope)
        => (
            scope.ServiceProvider.GetRequiredService<TestDbContext>(),
            scope.ServiceProvider.GetRequiredService<IMessageBus>());

    // Schedules outside a transaction and returns the token.
    private static async Task<string> ScheduleAsync(
        AcceptanceHost host,
        Reminder message,
        DateTimeOffset due)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var scheduling = await bus.SchedulePublishAsync(message, due, TestToken);
        return scheduling.Token!;
    }

    public sealed record Reminder(int Id);

    public sealed record PaymentStarted(Guid OrderId);

    public sealed record PaymentReceived(Guid OrderId) : ICorrelatable
    {
        public Guid? CorrelationId => OrderId;
    }

    public sealed record PaymentExpired;

    public sealed class Timeline(TimeProvider clock)
    {
        private readonly ConcurrentQueue<(int Id, DateTimeOffset At)> _entries = [];

        public IEnumerable<(int Id, DateTimeOffset At)> Entries => _entries;

        public void Add(int id) => _entries.Enqueue((id, clock.GetUtcNow()));
    }

    public sealed class ReminderHandler(Timeline timeline) : IEventHandler<Reminder>
    {
        public ValueTask HandleAsync(Reminder message, CancellationToken cancellationToken)
        {
            timeline.Add(message.Id);
            return default;
        }
    }

    public sealed class DecliningHandler : IEventHandler<Reminder>
    {
        public ValueTask HandleAsync(Reminder message, CancellationToken cancellationToken)
            => throw new InvalidOperationException("declined");
    }

    public sealed class PaymentState : SagaStateBase;

    public sealed class PaymentSaga : Saga<PaymentState>
    {
        protected override void Configure(ISagaDescriptor<PaymentState> descriptor)
        {
            descriptor.Timeout(TimeSpan.FromHours(1));
            descriptor
                .DuringAny()
                .OnTimeout()
                .Publish((_, _) => new PaymentExpired())
                .TransitionTo(StateNames.TimedOut);

            descriptor
                .Initially()
                .OnEvent<PaymentStarted>()
                .StateFactory(e => new PaymentState { Id = e.OrderId })
                .TransitionTo("Waiting");

            descriptor.During("Waiting").OnEvent<PaymentReceived>().TransitionTo("Paid");

            descriptor.Finally("Paid");
        }
    }

    private sealed class RelayFailure : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        public TaskCompletionSource Reported { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.ScheduleRelayFailed)
            {
                Reported.TrySetResult();
            }
        }
    }
}
