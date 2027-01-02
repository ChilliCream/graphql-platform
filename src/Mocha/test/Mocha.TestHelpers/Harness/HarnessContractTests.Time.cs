using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Events;
using Mocha.Testing;
using Xunit;

namespace Mocha.TestHelpers;

public abstract partial class HarnessContractTests
{
    private static readonly TimeSpan s_retryDelay = new(0, 5, 12);

    [Fact]
    public async Task AdvanceToNextRetryAsync_Should_RunEveryAttempt_When_TheDefaultPolicyRetries()
    {
        // arrange
        var host = await StartTimedHostAsync(
                new FakeTimeProvider(),
                builder =>
                {
                    builder.Services.AddSingleton(new Gates());
                    builder.AddResilience();
                    builder.AddEventHandler<FailingPlacedOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        await host.Harness
            .AdvanceToNextRetryAsync<OrderPlaced>(TestToken)
            .ConfigureAwait(false);
        await host.Harness
            .AdvanceToNextRetryAsync<OrderPlaced>(TestToken)
            .ConfigureAwait(false);
        await host.Harness
            .AdvanceToNextRetryAsync<OrderPlaced>(TestToken)
            .ConfigureAwait(false);
        await host.Harness
            .AdvanceToNextRedeliveryAsync<OrderPlaced>(TestToken)
            .ConfigureAwait(false);

        // assert
        Assert.Equal([1, 2, 3, 4, 5], host.Harness.Failed<OrderPlaced>().Select(x => x.Attempt));
    }

    [Fact]
    public async Task AdvanceAsync_Should_GiveEachAttemptItsDueTime_When_RetriesFollowEachOther()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var timeline = new Timeline(clock);
        var host = await StartTimedHostAsync(
                clock,
                builder =>
                {
                    builder.Services.AddSingleton(timeline);
                    builder.AddResilience(
                        policy => policy
                            .On<InvalidOperationException>()
                            .Retry(
                                [
                                    TimeSpan.FromSeconds(1),
                                    TimeSpan.FromSeconds(2),
                                    TimeSpan.FromSeconds(4)
                                ]));
                    builder.AddEventHandler<TimedFailingOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);

        // act
        await host.Harness
            .AdvanceAsync(TimeSpan.FromSeconds(60), TestToken)
            .ConfigureAwait(false);

        // assert
        Assert.Equal(
            [
                ("o1", TimeSpan.Zero),
                ("o1", TimeSpan.FromSeconds(1)),
                ("o1", TimeSpan.FromSeconds(3)),
                ("o1", TimeSpan.FromSeconds(7))
            ],
            timeline.Entries);
        Assert.Equal(TimeSpan.FromSeconds(60), timeline.Elapsed);
    }

    [Fact]
    public async Task AdvanceAsync_Should_DeliverEachAtItsTime_When_TwoMessagesAreScheduled()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var timeline = new Timeline(clock);
        var host = await StartTimedHostAsync(
                clock,
                builder =>
                {
                    builder.Services.AddSingleton(timeline);
                    builder.AddEventHandler<TimedOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        // Not a whole number of milliseconds or microseconds.
        var early = TimeSpan.FromHours(1) + TimeSpan.FromTicks(2_507);
        await ScheduleOrderAsync(host, "late", timeline.At(TimeSpan.FromHours(2)))
            .ConfigureAwait(false);
        await ScheduleOrderAsync(host, "early", timeline.At(early)).ConfigureAwait(false);

        // act
        await host.Harness
            .AdvanceAsync(TimeSpan.FromHours(3), TestToken)
            .ConfigureAwait(false);

        // assert
        Assert.Equal([("early", early), ("late", TimeSpan.FromHours(2))], timeline.Entries);
        Assert.Equal(2, host.Harness.Scheduled<OrderPlaced>().Count);
    }

    [Fact]
    public async Task AdvanceAsync_Should_DeliverTheMessage_When_AHandlerSchedulesItOnTheWay()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var timeline = new Timeline(clock);
        var host = await StartTimedHostAsync(
                clock,
                builder =>
                {
                    builder.Services.AddSingleton(timeline);
                    builder.AddEventHandler<SchedulingOrderHandler>();
                    builder.AddEventHandler<TimedShippedHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await ScheduleOrderAsync(host, "o1", timeline.At(TimeSpan.FromHours(1)))
            .ConfigureAwait(false);

        // act
        await host.Harness
            .AdvanceAsync(TimeSpan.FromHours(3), TestToken)
            .ConfigureAwait(false);

        // assert
        Assert.Equal([("shipped o1", TimeSpan.FromHours(2))], timeline.Entries);
    }

    [Fact]
    public async Task AdvanceAsync_Should_RunBoth_When_TwoRetriesAreDueAtTheSameTime()
    {
        // arrange
        var gates = new Gates();
        using var together = new Barrier(2);
        var host = await StartTimedHostAsync(
                new FakeTimeProvider(),
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.Services.AddSingleton(together);
                    builder.AddResilience(
                        policy => policy
                            .On<InvalidOperationException>()
                            .Retry([s_retryDelay]));
                    builder.AddEventHandler<MeetingOnRetryOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await PublishOrderAsync(host, "o2").ConfigureAwait(false);

        // act
        await host.Harness.AdvanceAsync(s_retryDelay, TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(
            ["failed o1", "failed o2", "met o1", "met o2"],
            gates.Handled.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AdvanceToNextRetryAsync_Should_StopAtTheEarliest_When_TwoRetriesAreParked()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var timeline = new Timeline(clock);
        var host = await StartTimedHostAsync(
                clock,
                builder =>
                {
                    builder.Services.AddSingleton(timeline);
                    builder.AddResilience(
                        policy => policy
                            .On<InvalidOperationException>()
                            .Retry([TimeSpan.FromSeconds(10)]));
                    builder.AddEventHandler<TimedFailingOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        clock.Advance(TimeSpan.FromSeconds(4));
        await PublishOrderAsync(host, "o2").ConfigureAwait(false);

        // act
        await host.Harness
            .AdvanceToNextRetryAsync<OrderPlaced>(TestToken)
            .ConfigureAwait(false);

        // assert
        Assert.Equal(
            [
                ("o1", TimeSpan.Zero),
                ("o2", TimeSpan.FromSeconds(4)),
                ("o1", TimeSpan.FromSeconds(10))
            ],
            timeline.Entries);
        Assert.Equal(TimeSpan.FromSeconds(10), timeline.Elapsed);
    }

    [Fact]
    public async Task AdvanceToNextRetryAsync_Should_FindTheRetry_When_TheTypeIsABaseType()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var timeline = new Timeline(clock);
        var host = await StartTimedHostAsync(
                clock,
                builder =>
                {
                    builder.Services.AddSingleton(timeline);
                    builder.AddResilience(
                        policy => policy
                            .On<InvalidOperationException>()
                            .Retry([s_retryDelay]));
                    builder.AddEventHandler<FailingCancelledHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await host
            .RunAsync(bus => bus.PublishAsync(new OrderCancelled("o1"), TestToken))
            .ConfigureAwait(false);

        // act
        await host.Harness
            .AdvanceToNextRetryAsync<OrderEvent>(TestToken)
            .ConfigureAwait(false);

        // assert
        Assert.Equal([("o1", TimeSpan.Zero), ("o1", s_retryDelay)], timeline.Entries);
    }

    [Fact]
    public async Task AdvanceToNextRedeliveryAsync_Should_RunWhatIsDue_When_AScheduleComesFirst()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var timeline = new Timeline(clock);
        var host = await StartTimedHostAsync(
                clock,
                builder =>
                {
                    builder.Services.AddSingleton(timeline);
                    AddRedeliveryWithoutJitter(builder, TimeSpan.FromMinutes(5));
                    builder.AddEventHandler<TimedFailingOrderHandler>();
                    builder.AddEventHandler<TimedShippedHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host
            .RunAsync(
                async bus => await bus
                    .SchedulePublishAsync(
                        new OrderShipped("o2"),
                        timeline.At(TimeSpan.FromMinutes(1)),
                        TestToken)
                    .ConfigureAwait(false))
            .ConfigureAwait(false);

        // act
        await host.Harness
            .AdvanceToNextRedeliveryAsync<OrderPlaced>(TestToken)
            .ConfigureAwait(false);

        // assert
        Assert.Equal(
            [
                ("o1", TimeSpan.Zero),
                ("shipped o2", TimeSpan.FromMinutes(1)),
                ("o1", TimeSpan.FromMinutes(5))
            ],
            timeline.Entries);
    }

    [Fact]
    public async Task AdvanceToNext_Should_Throw_When_NothingIsParked()
    {
        // arrange
        var host = await StartTimedHostAsync(new FakeTimeProvider(), static _ => { })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        var retry = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.AdvanceToNextRetryAsync<OrderPlaced>(TestToken))
            .ConfigureAwait(false);
        var redelivery = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.AdvanceToNextRedeliveryAsync<OrderPlaced>(TestToken))
            .ConfigureAwait(false);

        // assert
        Assert.Equal(
            "harness.AdvanceToNextRetryAsync<HarnessContractTests.OrderPlaced>() found no parked "
            + "retry of HarnessContractTests.OrderPlaced.\nNothing is parked.",
            retry.Message);
        Assert.Equal(
            "harness.AdvanceToNextRedeliveryAsync<HarnessContractTests.OrderPlaced>() found no "
            + "parked redelivery of HarnessContractTests.OrderPlaced.\nNothing is parked.",
            redelivery.Message);
    }

    [Fact]
    public async Task AdvanceToNextRetryAsync_Should_ListWhatIsParked_When_OnlyARedeliveryWaits()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var timeline = new Timeline(clock);
        var host = await StartTimedHostAsync(
                clock,
                builder =>
                {
                    builder.Services.AddSingleton(timeline);
                    AddRedeliveryWithoutJitter(builder, s_retryDelay);
                    builder.AddEventHandler<TimedFailingOrderHandler>();
                    builder.AddEventHandler<ReminderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await ScheduleReminderAsync(host, timeline.At(TimeSpan.FromDays(1))).ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);

        // act
        var error = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.AdvanceToNextRetryAsync<OrderPlaced>(TestToken))
            .ConfigureAwait(false);

        // assert
        Assert.Equal(
            "harness.AdvanceToNextRetryAsync<HarnessContractTests.OrderPlaced>() found no parked "
            + "retry of HarnessContractTests.OrderPlaced.\n"
            + "Parked instead:\n\n"
            + "  HarnessContractTests.OrderPlaced  redelivery, due in 5 min 12 s\n"
            + "  HarnessContractTests.PaymentReminder  scheduled, due in 1 d",
            error.Message);
        Assert.Equal(TimeSpan.Zero, timeline.Elapsed);
    }

    [Fact]
    public async Task AdvanceToNext_Should_ListWhatIsParked_When_OnlyARetryWaits()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var timeline = new Timeline(clock);
        var host = await StartTimedHostAsync(
                clock,
                builder =>
                {
                    builder.Services.AddSingleton(timeline);
                    builder.AddResilience(
                        policy => policy
                            .On<InvalidOperationException>()
                            .Retry([s_retryDelay]));
                    builder.AddEventHandler<TimedFailingOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);

        // act
        var redelivery = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.AdvanceToNextRedeliveryAsync<OrderPlaced>(TestToken))
            .ConfigureAwait(false);
        var otherType = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.AdvanceToNextRetryAsync<PaymentReminder>(TestToken))
            .ConfigureAwait(false);

        // assert
        const string parked =
            "Parked instead:\n\n  HarnessContractTests.OrderPlaced  retry, due in 5 min 12 s";
        Assert.Equal(
            "harness.AdvanceToNextRedeliveryAsync<HarnessContractTests.OrderPlaced>() found no "
            + "parked redelivery of HarnessContractTests.OrderPlaced.\n" + parked,
            redelivery.Message);
        Assert.Equal(
            "harness.AdvanceToNextRetryAsync<HarnessContractTests.PaymentReminder>() found no "
            + "parked retry of HarnessContractTests.PaymentReminder.\n" + parked,
            otherType.Message);
    }

    [Fact]
    public async Task Advance_Should_Throw_When_TheHostUsesTheSystemClock()
    {
        // arrange
        var host = await StartHostAsync(ContractTopology.Conventions, static _ => { })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        var amount = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.AdvanceAsync(TimeSpan.FromSeconds(1), TestToken))
            .ConfigureAwait(false);
        var retry = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.AdvanceToNextRetryAsync<OrderPlaced>(TestToken))
            .ConfigureAwait(false);
        var redelivery = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.AdvanceToNextRedeliveryAsync<OrderPlaced>(TestToken))
            .ConfigureAwait(false);

        // assert
        const string rest =
            " needs a test clock, but this host uses the system clock.\n"
            + "Register one: services.AddSingleton<TimeProvider>(new FakeTimeProvider());";
        Assert.Equal("harness.AdvanceAsync()" + rest, amount.Message);
        Assert.Equal(
            "harness.AdvanceToNextRetryAsync<HarnessContractTests.OrderPlaced>()" + rest,
            retry.Message);
        Assert.Equal(
            "harness.AdvanceToNextRedeliveryAsync<HarnessContractTests.OrderPlaced>()" + rest,
            redelivery.Message);
    }

    [Fact]
    public async Task AdvanceAsync_Should_MoveNothing_When_TheAmountIsBelowZero()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var start = clock.GetUtcNow();
        var host = await StartTimedHostAsync(clock, static _ => { }).ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        var error = await Assert
            .ThrowsAsync<ArgumentOutOfRangeException>(
                () => host.Harness.AdvanceAsync(TimeSpan.FromTicks(-1), TestToken))
            .ConfigureAwait(false);
        await host.Harness.AdvanceAsync(TimeSpan.Zero, TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal("amount", error.ParamName);
        Assert.Equal(start, clock.GetUtcNow());
    }

    [Fact]
    public async Task AdvanceAsync_Should_EndTheWaitWithATimeout_When_ARequestIsNeverAnswered()
    {
        // arrange
        var gates = new Gates();
        var host = await StartTimedHostAsync(
                new FakeTimeProvider(),
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.AddEventHandler<TimingOutOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        host.Harness.On<ChargeCardRequest>().NeverReply();
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        await host.Harness
            .AdvanceAsync(TimeSpan.FromMinutes(2), TestToken)
            .ConfigureAwait(false);

        // assert
        Assert.Equal(["ResponseTimeoutException o1"], gates.Handled);
    }

    [Fact]
    public async Task AdvanceToNextRetryAsync_Should_RunTheRetry_When_ALaterMessageWasHandled()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var timeline = new Timeline(clock);
        var host = await StartTimedHostAsync(
                clock,
                builder =>
                {
                    builder.Services.AddSingleton(timeline);
                    builder.AddResilience(
                        policy => policy
                            .On<InvalidOperationException>()
                            .Retry([s_retryDelay]));
                    builder.AddEventHandler<FailingFirstOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        await PublishOrderAsync(host, "o2").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        var beforeTheClockMoved = timeline.Entries;

        // act
        await host.Harness
            .AdvanceToNextRetryAsync<OrderPlaced>(TestToken)
            .ConfigureAwait(false);

        // assert
        Assert.Equal([("o1", TimeSpan.Zero), ("o2", TimeSpan.Zero)], beforeTheClockMoved);
        Assert.Equal(
            [("o1", TimeSpan.Zero), ("o2", TimeSpan.Zero), ("o1", s_retryDelay)],
            timeline.Entries);
    }

    [Fact]
    public async Task AdvanceAsync_Should_NameTheParkedRetry_When_ItHoldsTheOnlyPlace()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var timeline = new Timeline(clock);
        var host = await StartTimedHostAsync(
                clock,
                builder =>
                {
                    builder.Services.AddSingleton(timeline);
                    builder.AddConcurrencyLimiter(o => o.MaxConcurrency = 1);
                    builder.AddResilience(
                        policy => policy
                            .On<InvalidOperationException>()
                            .Retry([s_retryDelay]));
                    builder.AddEventHandler<FailingFirstOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        await PublishOrderAsync(host, "o2").ConfigureAwait(false);

        // act
        var error = await Assert
            .ThrowsAnyAsync<OperationCanceledException>(
                () => host.Harness.AdvanceAsync(s_retryDelay, new CancellationToken(true)))
            .ConfigureAwait(false);
        // The test moves the clock itself, which frees the place.
        clock.Advance(s_retryDelay);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        var queue = host.Services
            .GetRequiredService<IMessagingRuntime>()
            .Transports
            .Single()
            .ReceiveEndpoints
            .Single(e => e.Kind == ReceiveEndpointKind.Default)
            .Name;
        Assert.Equal(
            "The wait was cancelled while the host was still busy.\n\n"
            + "  HarnessContractTests.OrderPlaced  published outside a handler\n"
            + $"  └─ retry waiting, holds a place of '{queue}'\n"
            + "  HarnessContractTests.OrderPlaced  published outside a handler\n"
            + $"  └─ queued on '{queue}'",
            error.Message);
        Assert.Equal(3, timeline.Entries.Count);
    }

    [Fact]
    public async Task AdvanceAsync_Should_LeaveAUsableHarness_When_ItIsCancelled()
    {
        // arrange
        var gates = new Gates();
        var host = await StartTimedHostAsync(
                new FakeTimeProvider(),
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.Services.AddSingleton(new CallCounter());
                    builder.AddResilience(
                        policy => policy
                            .On<InvalidOperationException>()
                            .Retry([s_retryDelay]));
                    builder.AddEventHandler<HeldOnRetryOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var advance = host.Harness.AdvanceAsync(s_retryDelay, cancellation.Token);
        await gates.Started("o1").WaitAsync(TestToken).ConfigureAwait(false);

        // act
        await cancellation.CancelAsync().ConfigureAwait(false);
        var error = await Assert
            .ThrowsAnyAsync<OperationCanceledException>(() => advance)
            .ConfigureAwait(false);
        gates.Release("o1");
        await host.Harness.AdvanceAsync(TimeSpan.Zero, TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(
            "The wait was cancelled while the host was still busy.\n\n"
            + "  HarnessContractTests.OrderPlaced  published outside a handler\n"
            + "  └─ HeldOnRetryOrderHandler  running for <time> s, attempt 2",
            RunningTime().Replace(error.Message, "<time> s"));
        Assert.Single(host.Harness.Consumed<OrderPlaced>());
    }

    [Fact]
    public async Task AdvanceAsync_Should_DeliverTheMessage_When_ItWaitsAtTheCircuitBreaker()
    {
        // arrange
        var gates = new Gates();
        var host = await StartTimedHostAsync(
                new FakeTimeProvider(),
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.Services.AddSingleton(new CallCounter());
                    builder.AddCircuitBreaker(
                        o =>
                        {
                            o.FailureRatio = 1;
                            o.MinimumThroughput = 2;
                            o.SamplingDuration = TimeSpan.FromSeconds(30);
                            o.BreakDuration = TimeSpan.FromSeconds(30);
                        });
                    builder.AddEventHandler<FailingTwiceOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        await PublishOrderAsync(host, "o2").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        await PublishOrderAsync(host, "o3").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        var whileOpen = gates.Handled;

        // act
        await host.Harness
            .AdvanceAsync(TimeSpan.FromSeconds(30), TestToken)
            .ConfigureAwait(false);

        // assert
        Assert.Empty(whileOpen);
        Assert.Equal(["handled o3"], gates.Handled);
    }

    [Fact]
    public async Task AdvanceAsync_Should_DeliverTheMessage_When_ItWaitsAtTheTransportBreaker()
    {
        // arrange
        var gates = new Gates();
        var recorder = new DeliveryRecorder();
        var failures = 10;
        var host = await StartTimedHostAsync(
                new FakeTimeProvider(),
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.AddDiagnosticEventListener(recorder);
                    // Fails inside the transport breaker, until its default options open the circuit.
                    builder.ConfigureMessageBus(
                        x => x.UseReceive(
                            new(
                                (_, next) => context => Interlocked.Decrement(ref failures) >= 0
                                    ? throw new InvalidOperationException("The transport failed.")
                                    : next(context),
                                "Failing"),
                            after: "TransportCircuitBreaker"));
                    builder.AddEventHandler<HandledOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        for (var i = 0; i < 10; i++)
        {
            await PublishOrderAsync(host, "failing").ConfigureAwait(false);
        }

        // Each failed message is released for a redelivery or leaves its queue.
        await recorder
            .WaitAsync(
                facts => facts.Count(
                    f => f.Kind is MessageDeliveryKind.Released
                        or MessageDeliveryKind.Discarded
                        or MessageDeliveryKind.Acknowledged) >= 10,
                TestToken)
            .ConfigureAwait(false);
        // The circuit stays open, and the failed messages are gone.
        await host.Harness.ResetAsync(TestToken).ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        var error = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.AdvanceToNextRetryAsync<OrderPlaced>(TestToken))
            .ConfigureAwait(false);

        // act
        await host.Harness
            .AdvanceAsync(TimeSpan.FromSeconds(10), TestToken)
            .ConfigureAwait(false);

        // assert
        Assert.Equal(
            "harness.AdvanceToNextRetryAsync<HarnessContractTests.OrderPlaced>() found no parked "
            + "retry of HarnessContractTests.OrderPlaced.\n"
            + "Parked instead:\n\n"
            + "  HarnessContractTests.OrderPlaced  circuit breaker, due in 10 s",
            error.Message);
        Assert.Equal(["handled o1"], gates.Handled);
    }

    private Task<HarnessHost> StartTimedHostAsync(
        FakeTimeProvider clock,
        Action<IMessageBusHostBuilder> configure)
        => StartHostAsync(
            ContractTopology.Conventions,
            builder =>
            {
                builder.Services.AddSingleton<TimeProvider>(clock);
                configure(builder);
            });

    private static Task ScheduleOrderAsync(HarnessHost host, string orderId, DateTimeOffset due)
        => host.RunAsync(
            async bus => await bus
                .SchedulePublishAsync(new OrderPlaced(orderId), due, TestToken)
                .ConfigureAwait(false));

    private static Task ScheduleReminderAsync(HarnessHost host, DateTimeOffset due)
        => host.RunAsync(
            async bus => await bus
                .SchedulePublishAsync(new PaymentReminder("o1"), due, TestToken)
                .ConfigureAwait(false));

    // A configured redelivery has jitter, which leaves its due time to chance.
    private static void AddRedeliveryWithoutJitter(
        IMessageBusHostBuilder builder,
        TimeSpan delay)
        => builder.ConfigureMessageBus(
            x => x.ConfigureFeature(
                features =>
                {
                    var feature = features.GetOrSet<ExceptionPolicyFeature>();
                    feature.Configure(
                        policy => policy.On<InvalidOperationException>().Redeliver([delay]));
                    var rule = Assert.Single(feature.Rules);
                    rule.Redelivery = new RedeliveryPolicyConfig
                    {
                        Intervals = [delay],
                        Attempts = 1,
                        UseJitter = false
                    };
                }));

    public sealed record PaymentReminder(string OrderId);

    /// <summary>
    /// Lists what the handlers did, each with the time on the clock since the test started.
    /// </summary>
    public sealed class Timeline(FakeTimeProvider clock)
    {
        private readonly DateTimeOffset _start = clock.GetUtcNow();
        private readonly List<(string Name, TimeSpan At)> _entries = [];

        public TimeSpan Elapsed => clock.GetUtcNow() - _start;

        public IReadOnlyList<(string Name, TimeSpan At)> Entries
        {
            get
            {
                lock (_entries)
                {
                    return [.. _entries];
                }
            }
        }

        public DateTimeOffset At(TimeSpan offset) => _start + offset;

        public void Record(string name)
        {
            lock (_entries)
            {
                _entries.Add((name, Elapsed));
            }
        }
    }

    public sealed class TimedOrderHandler(Timeline timeline) : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            timeline.Record(message.OrderId);
            return default;
        }
    }

    public sealed class TimedShippedHandler(Timeline timeline) : IEventHandler<OrderShipped>
    {
        public ValueTask HandleAsync(OrderShipped message, CancellationToken cancellationToken)
        {
            timeline.Record($"shipped {message.OrderId}");
            return default;
        }
    }

    public sealed class TimedFailingOrderHandler(Timeline timeline) : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            timeline.Record(message.OrderId);
            throw new InvalidOperationException("declined");
        }
    }

    public sealed class FailingCancelledHandler(Timeline timeline) : IEventHandler<OrderCancelled>
    {
        public ValueTask HandleAsync(OrderCancelled message, CancellationToken cancellationToken)
        {
            timeline.Record(message.OrderId);
            throw new InvalidOperationException("declined");
        }
    }

    // Fails the first time it gets the order "o1".
    public sealed class FailingFirstOrderHandler(Timeline timeline) : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            var isFirst = timeline.Entries.All(e => e.Name != message.OrderId);
            timeline.Record(message.OrderId);

            return isFirst && message.OrderId == "o1"
                ? throw new InvalidOperationException("declined")
                : default;
        }
    }

    public sealed class ReminderHandler : IEventHandler<PaymentReminder>
    {
        public ValueTask HandleAsync(PaymentReminder message, CancellationToken cancellationToken)
            => default;
    }

    public sealed class SchedulingOrderHandler(IMessageBus bus, TimeProvider clock)
        : IEventHandler<OrderPlaced>
    {
        public async ValueTask HandleAsync(
            OrderPlaced message,
            CancellationToken cancellationToken)
            => await bus
                .SchedulePublishAsync(
                    new OrderShipped(message.OrderId),
                    clock.GetUtcNow().AddHours(1),
                    cancellationToken)
                .ConfigureAwait(false);
    }

    // Its retries block their threads until both have started.
    public sealed class MeetingOnRetryOrderHandler(Gates gates, Barrier together)
        : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            if (!gates.Handled.Contains($"failed {message.OrderId}"))
            {
                gates.Record($"failed {message.OrderId}");
                throw new InvalidOperationException("declined");
            }

            together.SignalAndWait(cancellationToken);
            gates.Record($"met {message.OrderId}");
            return default;
        }
    }

    public sealed class HeldOnRetryOrderHandler(Gates gates, CallCounter calls)
        : IEventHandler<OrderPlaced>
    {
        public async ValueTask HandleAsync(
            OrderPlaced message,
            CancellationToken cancellationToken)
        {
            if (calls.Next() == 1)
            {
                throw new InvalidOperationException("declined");
            }

            await gates
                .HoldAsync(message.OrderId, $"held {message.OrderId}", cancellationToken)
                .ConfigureAwait(false);
        }
    }

    public sealed class FailingTwiceOrderHandler(Gates gates, CallCounter calls)
        : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            if (calls.Next() <= 2)
            {
                throw new InvalidOperationException("declined");
            }

            gates.Record($"handled {message.OrderId}");
            return default;
        }
    }

    public sealed class HandledOrderHandler(Gates gates) : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            gates.Record($"handled {message.OrderId}");
            return default;
        }
    }

    public sealed class TimingOutOrderHandler(Gates gates, IMessageBus bus)
        : IEventHandler<OrderPlaced>
    {
        public async ValueTask HandleAsync(
            OrderPlaced message,
            CancellationToken cancellationToken)
        {
            try
            {
                await bus
                    .RequestAsync(new ChargeCardRequest(message.OrderId), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ResponseTimeoutException)
            {
                gates.Record($"{nameof(ResponseTimeoutException)} {message.OrderId}");
            }
        }
    }
}
