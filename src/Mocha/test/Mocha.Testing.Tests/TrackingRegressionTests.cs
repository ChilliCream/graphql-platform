using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Sagas;

namespace Mocha.Testing.Tests;

public sealed class TrackingRegressionTests
{
    private static readonly TestRunOptions s_noDeadline = new() { Timeout = TimeSpan.FromDays(1) };

    private static readonly Guid s_orderId = new("0199c000-0000-7000-8000-000000000003");

    [Fact]
    public async Task AddTestEventHandler_Should_KeepNamedDelegatesSeparate_When_NamesDiffer()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b
                .AddTestEventHandler<Booked>(_ => { }, "audit-a")
                .AddTestEventHandler<Booked>(_ => { }, "audit-b"),
            ct);

        // act
        var run = await host.RunAsync(
            bus => bus.PublishAsync(new Booked(1, 10m), ct),
            s_noDeadline,
            ct);

        // assert
        Assert.Equal(
            ["audit-a", "audit-b"],
            run.Consumed<Booked>().Select(m => m.ConsumerName).Order());
    }

    [Fact]
    public async Task AddTestEventHandler_Should_DeliverToSibling_When_OtherDelegateThrows()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var received = new List<Booked>();
        await using var host = await InMemoryTestHost.StartAsync(
            b =>
            {
                b.AddResilience(p => p.On<InvalidOperationException>().Discard());
                b.AddTestEventHandler<Booked>(_ => throw new InvalidOperationException("rejected"));
                b.AddTestEventHandler<Booked>(received.Add);
            },
            ct);

        // act
        var run = await host.RunAsync(
            bus => bus.PublishAsync(new Booked(2, 10m), ct),
            s_noDeadline with { AllowFailures = true },
            ct);

        // assert
        Assert.Equal(new Booked(2, 10m), Assert.Single(received));
        Assert.Single(run.Consumed<Booked>());
        Assert.Equal(["rejected"], run.Failed.Select(m => m.Error?.Message));
    }

    [Fact]
    public async Task ShouldObserveNoneDuringAsync_Should_Pass_When_WindowExceedsSessionTimeout()
    {
        // arrange
        var tracker = new MessageTracker();
        await using var session = tracker.BeginSession(TimeSpan.FromMilliseconds(1));

        // act
        var error = await Record.ExceptionAsync(() => session.ShouldObserveNoneDuringAsync(
            m => m.Message is Booked,
            TimeSpan.FromMilliseconds(30),
            TestContext.Current.CancellationToken));

        // assert
        Assert.Null(error);
    }

    [Fact]
    public async Task ToDiagnosticString_Should_IncludeExceptionMessage_When_ConsumerFails()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddResilience(p => p.On<InvalidOperationException>().Discard())
                .AddTestEventHandler<Booked>(b => throw new InvalidOperationException(
                    $"audit rejected booking {b.Id}: amount {b.Amount} too high\nsecond line")),
            ct);

        // act
        var run = await host.RunAsync(
            bus => bus.PublishAsync(new Booked(3, 9999m), ct),
            s_noDeadline with { AllowFailures = true },
            ct);

        // assert
        var diagnostics = run.ToDiagnosticString();
        var errors = diagnostics
            .Split(Environment.NewLine)
            .Where(line => line.Contains(" ! "))
            .Select(line => line[(line.IndexOf(" ! ", StringComparison.Ordinal) + 3)..])
            .Distinct();
        Assert.Equal(
            ["InvalidOperationException: audit rejected booking 3: amount 9999 too high"],
            errors);
    }

    [Fact]
    public async Task AddMessageTracking_Should_RecordEachEventOnce_When_RegisteredTwice()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await SessionHost.StartAsync(
            b => b
                .AddMessageTracking(tracker)
                .AddMessageTracking(tracker)
                .AddTestEventHandler<Booked>(_ => { }),
            ct,
            tracker);

        // act
        var run = await tracker.RunAsync(
            () => host.Bus.PublishAsync(new Booked(4, 1m), ct),
            s_noDeadline,
            ct);

        // assert
        Assert.Single(run.Published<Booked>());
        Assert.Single(run.Consumed<Booked>());
    }

    [Fact]
    public async Task WaitForConsumedAsync_Should_StopWaiting_When_ConsumerFailsTerminally()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await SessionHost.StartAsync(
            b => b.AddResilience(p => p.On<InvalidOperationException>()
                    .Retry(1, TimeSpan.Zero, RetryBackoffType.Constant))
                .AddEventHandler<RejectingHandler>(),
            ct);
        await using var session = host.Tracker.BeginSession(TimeSpan.FromDays(1));

        // act
        await host.Bus.PublishAsync(new Booked(5, 1m), ct);
        var error = await Assert.ThrowsAsync<MessageTrackingException>(
            () => session.WaitForConsumedAsync<Booked, RejectingHandler>(cancellationToken: ct));

        // assert
        Assert.Equal(
            "Stopped waiting for Consumed Booked by RejectingHandler on any host: Booked "
                + "RetriesExhausted at RejectingHandler: InvalidOperationException: payment "
                + "provider rejected the booking.",
            error.Headline());
        Assert.IsType<InvalidOperationException>(error.InnerException);
    }

    [Fact]
    public async Task WaitForConsumedAsync_Should_StopWaiting_When_BrokerDeadLettersWithoutPayloadAtConsume()
    {
        // arrange
        var tracker = new MessageTracker();
        await using var session = tracker.BeginSession(TimeSpan.FromSeconds(10));
        var error = new InvalidOperationException("payment provider rejected the booking");
        tracker.Record(new TrackedMessage
        {
            Host = "audit",
            Bus = "default",
            Stage = MessageStage.ConsumeStarted,
            MessageId = "m1",
            MessageType = typeof(Booked),
            ConsumerType = typeof(RejectingHandler),
            ConsumerName = "RejectingHandler",
            Endpoint = "audit-queue"
        });
        tracker.Record(new TrackedMessage
        {
            Host = "audit",
            Bus = "default",
            Stage = MessageStage.Delivery,
            Delivery = MessageDeliveryKind.DeadLettered,
            MessageId = "m1",
            Message = new Booked(9, 1m),
            Endpoint = "audit-queue",
            Error = error
        });

        // act
        var aborted = await Assert.ThrowsAsync<MessageTrackingException>(
            () => session.WaitForConsumedAsync<Booked, RejectingHandler>(
                b => b.Id == 9,
                cancellationToken: TestContext.Current.CancellationToken));

        // assert
        Assert.Same(error, aborted.InnerException);
    }

    [Fact]
    public async Task Published_Should_ExcludeScheduledMessage_When_ItIsDueLater()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 9, 0, 0, TimeSpan.Zero));
        await using var host = await InMemoryTestHost.StartAsync(
            b =>
            {
                b.Services.AddSingleton<TimeProvider>(time);
                b.AddTestEventHandler<Booked>(_ => { });
            },
            ct);

        // act
        var run = await host.RunAsync(
            async bus => await bus.SchedulePublishAsync(
                new Booked(6, 1m),
                time.GetUtcNow().AddDays(1),
                ct),
            s_noDeadline,
            ct);

        // assert
        run.ShouldNotHavePublished<Booked>();
        Assert.Equal(new Booked(6, 1m), run.ShouldHaveScheduled<Booked>());
        Assert.Single(run.Scheduled);
        Assert.Empty(run.Consumed);
    }

    [Fact]
    public async Task ContinueAsync_Should_FollowParkedMessage_When_FakeTimeAdvances()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 9, 0, 0, TimeSpan.Zero));
        await using var host = await InMemoryTestHost.StartAsync(
            b =>
            {
                b.Services.AddSingleton<TimeProvider>(time);
                b.AddTestEventHandler<Booked>(_ => { });
            },
            ct);
        var scheduled = await host.RunAsync(
            async bus => await bus.SchedulePublishAsync(
                new Booked(7, 1m),
                time.GetUtcNow().AddHours(1),
                ct),
            s_noDeadline,
            ct);

        // act
        var released = await scheduled.ContinueAsync(
            () =>
            {
                time.Advance(TimeSpan.FromHours(1));
                return ValueTask.CompletedTask;
            },
            ct);

        // assert
        Assert.Equal(new Booked(7, 1m), released.ShouldHaveConsumed<Booked>());
        Assert.Single(released.Deliveries(MessageDeliveryKind.ScheduleReleased));
        Assert.Empty(released.Scheduled);
    }

    [Fact]
    public async Task Consumed_Should_ExcludeAttempt_When_OuterMiddlewareFailsAfterHandler()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddResilience(p => p.On<InvalidOperationException>().Discard())
                .AddTestEventHandler<Booked>(_ => { })
                .UseConsume(
                    new ConsumerMiddlewareConfiguration(
                        (_, next) => async context =>
                        {
                            await next(context);
                            throw new InvalidOperationException("audit write failed");
                        },
                        "Audit"),
                    before: "Instrumentation"),
            ct);

        // act
        var run = await host.RunAsync(
            bus => bus.PublishAsync(new Booked(8, 1m), ct),
            s_noDeadline with { AllowFailures = true },
            ct);

        // assert
        Assert.Empty(run.Consumed<Booked>());
        Assert.Equal(["audit write failed"], run.Failed.Select(m => m.Error?.Message));
        Assert.Throws<MessageTrackingException>(run.ShouldHaveNoFailures);
    }

    [Fact]
    public async Task RequestAsync_Should_MentionAssignableResponder_When_OnlyBaseTypeIsConfigured()
    {
        // arrange
        var bus = new TestMessageBus().Respond<Quote, decimal>(_ => 1m);

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await bus.RequestAsync(
                new ExpressQuote(),
                TestContext.Current.CancellationToken));

        // assert
        Assert.Equal(
            "No response configured for ExpressQuote. Call Respond<ExpressQuote, Decimal> before "
                + "making the request. A responder for Quote exists, but responders match the "
                + "exact request type.",
            error.Message);
    }

    [Fact]
    public void RequireSuccess_Should_Throw_When_StepFaultedWithoutException()
    {
        // arrange
        var step = new SagaStepResult<SagaStateBase>(
            Guid.NewGuid(),
            SagaOutcome.Faulted,
            null,
            null,
            [],
            null);

        // act
        var error = Assert.Throws<SagaAssertionException>(step.RequireSuccess);

        // assert
        Assert.Equal(
            "The saga step faulted without an exception in state '<none>'.",
            error.Message);
    }

    [Fact]
    public async Task RunAsync_Should_LeaveSagaStepsOutOfTheTimeline_When_ASagaRuns()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var steps = new SagaStepCounter();
        await using var host = await InMemoryTestHost.StartAsync(
            b => b
                .AddDiagnosticEventListener(steps)
                .AddSaga<RunMembershipTests.LoanSaga>()
                .AddTestRequestHandler<RunMembershipTests.Find, RunMembershipTests.Book>(
                    f => new RunMembershipTests.Book(f.Id)),
            ct);

        // act
        var run = await host.RunAsync(
            async bus => await bus.RequestAsync(new RunMembershipTests.Borrow(25), ct),
            s_noDeadline,
            ct);

        // assert
        Assert.Equal(2, steps.Count);
        Assert.Equal(
            0,
            run.Timeline.Count(m => m.Delivery == MessageDeliveryKind.SagaTransitioned));
    }

    [Fact]
    public async Task RunAsync_Should_LeaveSagaConflictsOutOfTheTimeline_When_AStepConflicts()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var storage = new InMemorySagaStateStorage();
        var conflicts = new SagaConflictCounter();
        await using var host = await InMemoryTestHost.StartAsync(
            b =>
            {
                b.Services.AddSingleton(storage);
                b.AddDiagnosticEventListener(conflicts)
                    .AddSaga(() => new ContendedSaga(storage));
            },
            ct);
        await host.RunAsync(
            bus => bus.PublishAsync(new Opened(s_orderId), ct),
            s_noDeadline,
            ct);

        // act
        var run = await host.RunAsync(
            bus => bus.PublishAsync(new Paid(s_orderId), ct),
            s_noDeadline with { AllowFailures = true },
            ct);

        // assert
        Assert.Equal(1, conflicts.Count);
        Assert.Equal(
            0,
            run.Timeline.Count(m => m.Delivery == MessageDeliveryKind.SagaConflict));
    }

    [Fact]
    public async Task RunAsync_Should_LeaveCircuitWaitsOutOfTheTimeline_When_ACircuitIsOpen()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 9, 0, 0, TimeSpan.Zero));
        var waits = new CircuitWaitSkipper(time);
        await using var host = await InMemoryTestHost.StartAsync(
            b =>
            {
                b.Services.AddSingleton<TimeProvider>(time);
                b.AddDiagnosticEventListener(waits)
                    .AddCircuitBreaker(o =>
                    {
                        o.FailureRatio = 1.0;
                        o.MinimumThroughput = 2;
                    })
                    .AddTestEventHandler<Booked>(
                        m =>
                        {
                            if (m.Amount < 0)
                            {
                                throw new InvalidOperationException("declined");
                            }
                        });
            },
            ct);
        await host.RunAsync(
            async bus =>
            {
                await bus.PublishAsync(new Booked(1, -1m), ct);
                await bus.PublishAsync(new Booked(2, -1m), ct);
            },
            s_noDeadline with { AllowFailures = true },
            ct);

        // act
        var run = await host.RunAsync(
            bus => bus.PublishAsync(new Booked(3, 1m), ct),
            s_noDeadline,
            ct);

        // assert
        Assert.Equal(new Booked(3, 1m), run.ShouldHaveConsumed<Booked>());
        Assert.Equal(1, waits.Count);
        Assert.Equal(0, run.Timeline.Count(m => m.Delivery == MessageDeliveryKind.CircuitOpen));
    }

    public sealed record Booked(int Id, decimal Amount);

    public sealed record Opened(Guid OrderId);

    public sealed record Paid(Guid OrderId) : ICorrelatable
    {
        public Guid? CorrelationId => OrderId;
    }

    // Another writer changes the state while its first payment step runs.
    private sealed class ContendedSaga(InMemorySagaStateStorage storage) : Saga<SagaStateBase>
    {
        private int _steps;

        protected override void Configure(ISagaDescriptor<SagaStateBase> descriptor)
        {
            descriptor
                .Initially()
                .OnEvent<Opened>()
                .StateFactory(e => new SagaStateBase { Id = e.OrderId })
                .TransitionTo("Open");

            descriptor
                .During("Open")
                .OnEvent<Paid>()
                .Then(
                    (state, _) =>
                    {
                        if (Interlocked.Increment(ref _steps) == 1)
                        {
                            var other = new SagaStateBase { Id = state.Id, State = "Open" };
                            storage.Save(Name, state.Id, other);
                        }
                    })
                .TransitionTo("Closed");

            descriptor.Finally("Closed");
        }
    }

    private sealed class SagaConflictCounter
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.SagaConflict)
            {
                Interlocked.Increment(ref _count);
            }
        }
    }

    public record Quote : IEventRequest<decimal>;

    public sealed record ExpressQuote : Quote;

    public sealed class RejectingHandler : IEventHandler<Booked>
    {
        public ValueTask HandleAsync(Booked message, CancellationToken cancellationToken)
            => throw new InvalidOperationException("payment provider rejected the booking");
    }

    // Moves the clock to the end of each wait at an open circuit.
    private sealed class CircuitWaitSkipper(FakeTimeProvider time)
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.CircuitOpen)
            {
                Interlocked.Increment(ref _count);
                time.Advance(delivery.Delay!.Value);
            }
        }
    }

    private sealed class SagaStepCounter
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.SagaTransitioned)
            {
                Interlocked.Increment(ref _count);
            }
        }
    }
}
