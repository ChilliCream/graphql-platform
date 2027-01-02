using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Events;
using Mocha.Sagas;
using Mocha.TestHelpers;
using Mocha.Transport.InMemory;

namespace Mocha.Testing.Tests.Harness;

/// <summary>
/// Sagas on a host that has nothing else, where the harness answers every request of the saga.
/// </summary>
public sealed class SagaAloneTests
{
    private static readonly Guid s_orderId = new("0199b000-0000-7000-8000-000000000001");

    private static CancellationToken CT => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PlaceOrder_Should_CancelTheOrder_When_TheCardIsDeclined()
    {
        // arrange
        await using var provider = await StartAsync(bus => bus.AddSaga<OrderSaga>());
        var harness = HarnessOf(provider);
        harness.On<ChargeCardRequest>().Reply(new ChargeCardResponse.Declined("no funds"));
        harness.On<CancelOrderRequest>().Acknowledge();

        // act
        var response = await RequestOrderAsync(provider, CT);
        await harness.WaitUntilIdleAsync(CT);

        // assert
        Assert.IsType<PlaceOrderResponse.Rejected>(response);
        Assert.Single(harness.Requested<CancelOrderRequest>());
        Assert.Empty(harness.Sent<CancelOrderRequest>());
        var steps = harness.Transitioned<OrderState>();
        Assert.Equal(["Charging", "Cancelling", "Rejected"], steps.Select(x => x.To));
        Assert.Equal(s_orderId, steps[^1].State.OrderId);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_FailAtOnce_When_NothingAnswersARequestOfTheSaga()
    {
        // arrange
        await using var provider = await StartAsync(bus => bus.AddSaga<OrderSaga>());
        var harness = HarnessOf(provider);
        harness.On<ChargeCardRequest>().Reply(new ChargeCardResponse.Declined("no funds"));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(CT);
        var request = RequestOrderAsync(provider, cancellation.Token);

        // act
        var error = await Assert.ThrowsAsync<MessageBusTestHarnessException>(
            () => harness.WaitUntilIdleAsync(CT));

        // assert
        Assert.Equal(
            "SagaAloneTests.CancelOrderRequest was sent by order-saga, but nothing answers it:\n"
            + $"no handler in '{ServiceNameOf(provider)}', and no "
            + "harness.On<SagaAloneTests.CancelOrderRequest>() in this test.",
            error.Message);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
    }

    [Fact]
    public async Task PlaceOrder_Should_CancelTheOrder_When_TheChargeFails()
    {
        // arrange
        await using var provider = await StartAsync(bus => bus.AddSaga<OrderSaga>());
        var harness = HarnessOf(provider);
        harness.On<ChargeCardRequest>().Fail(new InvalidOperationException("down"));
        harness.On<CancelOrderRequest>().Acknowledge();

        // act
        var response = await RequestOrderAsync(provider, CT);
        await harness.WaitUntilIdleAsync(CT);

        // assert
        Assert.IsType<PlaceOrderResponse.Rejected>(response);
        Assert.Equal(
            ["Charging", "Cancelling", "Rejected"],
            harness.Transitioned<OrderState>().Select(x => x.To));
        harness.Verify();
    }

    [Fact]
    public async Task Verify_Should_PrintTheFaultReply_When_TheSagaHasNoOnFault()
    {
        // arrange
        await using var provider = await StartAsync(bus => bus.AddSaga<ChargingSaga>());
        var harness = HarnessOf(provider);
        harness.On<ChargeCardRequest>().Fail(new InvalidOperationException("down"));
        await SendAsync(provider, bus => bus.SendAsync(new PlaceOrderRequest(s_orderId), CT));
        await harness.WaitUntilIdleAsync(CT);

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(harness.Verify);

        // assert
        Assert.Equal(
            "No handler matched a message and the test never read harness.Skipped<T>().\n\n"
            + "  NotAcknowledgedEvent  replied outside a handler\n"
            + "  └─ skipped, no handler matched",
            error.Message);
        Assert.Single(harness.Skipped<NotAcknowledgedEvent>());
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Return_When_ARequestOfTheSagaIsNeverAnswered()
    {
        // arrange
        await using var provider = await StartAsync(bus => bus.AddSaga<OrderSaga>());
        var harness = HarnessOf(provider);
        harness.On<ChargeCardRequest>().NeverReply();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(CT);
        var request = RequestOrderAsync(provider, cancellation.Token);

        // act
        await harness.WaitUntilIdleAsync(CT);

        // assert
        Assert.False(request.IsCompleted);
        Assert.Equal(
            [(StateNames.Initial, "Charging")],
            harness.Transitioned<OrderState>().Select(x => (x.From, x.To)));
        harness.Verify();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
    }

    [Fact]
    public async Task Scheduled_Should_HoldTheTimeout_When_TheSagaHasOne()
    {
        // arrange
        await using var provider = await StartAsync(bus => bus.AddSaga<OrderSaga>());
        var harness = HarnessOf(provider);
        harness.On<ChargeCardRequest>().Reply(new ChargeCardResponse.Accepted());

        // act
        await RequestOrderAsync(provider, CT);
        await harness.WaitUntilIdleAsync(CT);

        // assert
        var timeout = Assert.Single(harness.Scheduled<SagaTimedOutEvent>());
        Assert.Equal(s_orderId, timeout.Message.SagaId);
        Assert.Equal(["Charging", "Placed"], harness.Transitioned<OrderState>().Select(x => x.To));
    }

    [Fact]
    public async Task AdvanceAsync_Should_TimeOutTheSaga_When_NoReplyComesInTime()
    {
        // arrange
        await using var provider = await StartAsync(
            bus =>
            {
                bus.Services.AddSingleton<TimeProvider>(new FakeTimeProvider());
                bus.AddSaga<OrderSaga>();
            });
        var harness = HarnessOf(provider);
        harness.On<ChargeCardRequest>().NeverReply();
        await SendAsync(provider, bus => bus.SendAsync(new PlaceOrderRequest(s_orderId), CT));
        await harness.WaitUntilIdleAsync(CT);

        // act
        await harness.AdvanceAsync(TimeSpan.FromHours(1), CT);

        // assert
        Assert.Single(harness.Consumed<SagaTimedOutEvent>());
        Assert.Equal(
            ["Charging", StateNames.TimedOut],
            harness.Transitioned<OrderState>().Select(x => x.To));
    }

    [Fact]
    public async Task Transitioned_Should_KeepTheState_When_TheSagaGoesOn()
    {
        // arrange
        await using var provider = await StartAsync(bus => bus.AddSaga<OrderSaga>());
        var harness = HarnessOf(provider);
        harness.On<ChargeCardRequest>().Reply(new ChargeCardResponse.Declined("no funds"));
        harness.On<CancelOrderRequest>().NeverReply();
        await SendAsync(provider, bus => bus.SendAsync(new PlaceOrderRequest(s_orderId), CT));
        await harness.WaitUntilIdleAsync(CT);
        var charging = harness.Transitioned<OrderState>()[0].State;

        // act
        await SendAsync(provider, bus => bus.PublishAsync(new OrderAbandoned(s_orderId), CT));
        await harness.WaitUntilIdleAsync(CT);

        // assert
        Assert.Equal(("Charging", null), (charging.State, charging.Reason));
        Assert.Equal("Rejected", harness.Transitioned<OrderState>()[^1].To);
    }

    [Fact]
    public async Task Transitioned_Should_ListOneStep_When_TheTransitionFailsAndIsRetried()
    {
        // arrange
        var failures = new Failures(1);
        await using var provider = await StartAsync(
            bus =>
            {
                bus.AddSaga(() => new CountingSaga(failures));
                bus.AddResilience(
                    policy => policy
                        .On<InvalidOperationException>()
                        .Retry(1, TimeSpan.Zero, RetryBackoffType.Constant));
            });
        var harness = HarnessOf(provider);

        // act
        await SendAsync(provider, bus => bus.PublishAsync(new CountingStarted(s_orderId), CT));
        await harness.WaitUntilIdleAsync(CT);

        // assert
        Assert.Single(harness.Failed<CountingStarted>());
        Assert.Equal(
            [("Counting", 1)],
            harness.Transitioned<CountingState>().Select(x => (x.To, x.State.Count)));
    }

    [Fact]
    public async Task Transitioned_Should_ListTheStep_When_TheFirstMessageCompletesTheSaga()
    {
        // arrange
        await using var provider = await StartAsync(
            bus => bus.AddSaga(() => new CountingSaga(new Failures(0))));
        var harness = HarnessOf(provider);

        // act
        await SendAsync(provider, bus => bus.PublishAsync(new CountingSkipped(s_orderId), CT));
        await harness.WaitUntilIdleAsync(CT);

        // assert
        Assert.Equal(
            [(StateNames.Initial, "Counted")],
            harness.Transitioned<CountingState>().Select(x => (x.From, x.To)));
        harness.Verify();
    }

    [Fact]
    public async Task Transitioned_Should_ListNoFurtherStep_When_AReplyArrivesAgain()
    {
        // arrange
        await using var provider = await StartAsync(bus => bus.AddSaga<OrderSaga>());
        var harness = HarnessOf(provider);
        harness.On<ChargeCardRequest>().Reply(new ChargeCardResponse.Accepted());
        await RequestOrderAsync(provider, CT);
        await harness.WaitUntilIdleAsync(CT);
        var reply = Assert.Single(harness.Consumed<ChargeCardResponse>());

        // act
        await harness.RedeliverAsync(reply, CT);
        await harness.WaitUntilIdleAsync(CT);

        // assert
        Assert.Equal(2, harness.Consumed<ChargeCardResponse>().Count);
        Assert.Equal(["Charging", "Placed"], harness.Transitioned<OrderState>().Select(x => x.To));
        harness.Verify();
    }

    [Fact]
    public async Task Transitioned_Should_ListOnePath_When_TwoOverlappingRepliesConflict()
    {
        // arrange
        var overlap = new Overlap();
        await using var provider = await StartAsync(
            bus => bus.AddSaga(() => new ParallelSaga(overlap)));
        var harness = HarnessOf(provider);
        harness.On<ReserveRequest>().Reply(new ReserveResponse());
        harness.On<PrintRequest>().Reply(new PrintResponse());

        // act
        await SendAsync(provider, bus => bus.PublishAsync(new ParallelStarted(s_orderId), CT));
        await harness.WaitUntilIdleAsync(CT);

        // assert
        Assert.Empty(harness.Failed());
        var steps = harness.Transitioned<ParallelState>();
        // Either reply can win, so only the chain of the states is fixed.
        Assert.Equal(
            [StateNames.Initial, .. steps.SkipLast(1).Select(x => x.To)],
            steps.Select(x => x.From));
        Assert.Equal((3, "Done"), (steps.Count, steps[^1].To));
        harness.Verify();
    }

    [Fact]
    public async Task Transitioned_Should_FollowTheStates_When_ReportsArriveOutOfOrder()
    {
        // arrange
        var cancellationToken = CT;
        using var lastStepRecorded = new ManualResetEventSlim();
        var services = new ServiceCollection();
        services.AddInMemorySagas();
        // Before the listener of the harness, so the step of the first reply reaches it last.
        services.AddMessageBus().AddDiagnosticEventListener(
            new StepListener(
                step =>
                {
                    if (step.From == "AwaitingBoth")
                    {
                        lastStepRecorded.Wait(cancellationToken);
                    }
                }));
        services.AddMessageBusTestHarness();
        var bus = services.AddMessageBus();
        // Behind it, so the harness has recorded a step that this listener sees.
        bus.AddDiagnosticEventListener(
            new StepListener(
                step =>
                {
                    if (step.To == "Done")
                    {
                        lastStepRecorded.Set();
                    }
                }));
        var overlap = new Overlap();
        bus.AddSaga(() => new ParallelSaga(overlap));
        bus.AddInMemory();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        var harness = HarnessOf(provider);
        await harness.StartAsync(CT);
        harness.On<ReserveRequest>().Reply(new ReserveResponse());
        harness.On<PrintRequest>().Reply(new PrintResponse());

        // act
        await SendAsync(provider, b => b.PublishAsync(new ParallelStarted(s_orderId), CT));
        await harness.WaitUntilIdleAsync(CT);

        // assert
        var steps = harness.Transitioned<ParallelState>();
        Assert.Equal(
            [StateNames.Initial, .. steps.SkipLast(1).Select(x => x.To)],
            steps.Select(x => x.From));
        Assert.Equal((3, "Done"), (steps.Count, steps[^1].To));
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_WaitForTheRepeat_When_AStepConflicts()
    {
        // arrange
        var contention = new Contention();
        await using var provider = await StartAsync(
            bus => bus.AddSaga(() => new ContendedSaga(contention)));
        var harness = HarnessOf(provider);
        contention.Storage = provider.GetRequiredService<InMemorySagaStateStorage>();
        await SendAsync(provider, bus => bus.PublishAsync(new CountingStarted(s_orderId), CT));
        await harness.WaitUntilIdleAsync(CT);
        await SendAsync(provider, bus => bus.PublishAsync(new CountingClosed(s_orderId), CT));
        await contention.Repeating.Task.WaitAsync(TimeSpan.FromSeconds(30), CT);

        // act
        var idle = harness.WaitUntilIdleAsync(CT);
        var endedDuringTheRepeat = idle.IsCompleted;
        contention.Release.Set();
        await idle;

        // assert
        Assert.False(endedDuringTheRepeat);
        Assert.Empty(harness.Failed());
        Assert.Single(harness.Consumed<CountingClosed>());
        harness.Verify();
    }

    [Fact]
    public async Task ToString_Should_GiveTheSameText_When_TheScenarioRunsTwice()
    {
        // arrange
        const string expected =
            "AcknowledgedEvent  replied\n"
            + "└─ order-saga  consumed, attempt 1\n"
            + "     moved from Cancelling to Rejected\n"
            + "SagaAloneTests.ChargeCardResponse.Declined  replied\n"
            + "  {\"Reason\":\"no funds\"}\n"
            + "└─ order-saga  consumed, attempt 1\n"
            + "     moved from Charging to Cancelling\n"
            + "   └─ SagaAloneTests.CancelOrderRequest  requested\n"
            + "        {\"OrderId\":\"0199b000-0000-7000-8000-000000000001\"}\n"
            + "SagaAloneTests.PlaceOrderRequest  requested\n"
            + "  {\"OrderId\":\"0199b000-0000-7000-8000-000000000001\"}\n"
            + "└─ order-saga  consumed, attempt 1\n"
            + "     moved from __Initial to Charging\n"
            + "   ├─ SagaAloneTests.ChargeCardRequest  requested\n"
            + "   │    {\"OrderId\":\"0199b000-0000-7000-8000-000000000001\"}\n"
            + "   ├─ SagaAloneTests.PlaceOrderResponse.Rejected  replied\n"
            + "   │    {}\n"
            + "   └─ SagaTimedOutEvent  scheduled";

        // act
        var first = await RunDeclinedOrderAsync();
        var second = await RunDeclinedOrderAsync();

        // assert
        Assert.Equal(expected, first);
        Assert.Equal(expected, second);
    }

    private static async Task<string> RunDeclinedOrderAsync()
    {
        await using var provider = await StartAsync(bus => bus.AddSaga<OrderSaga>());
        var harness = HarnessOf(provider);
        harness.On<ChargeCardRequest>().Reply(new ChargeCardResponse.Declined("no funds"));
        harness.On<CancelOrderRequest>().Acknowledge();
        await RequestOrderAsync(provider, CT);
        await harness.WaitUntilIdleAsync(CT);

        return harness.ToString();
    }

    private static async Task<ServiceProvider> StartAsync(Action<IMessageBusHostBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddInMemorySagas();
        services.AddMessageBusTestHarness();
        var bus = services.AddMessageBus();
        configure(bus);
        bus.AddInMemory();

        var provider = services.BuildServiceProvider(validateScopes: true);
        await HarnessOf(provider).StartAsync(CT);
        return provider;
    }

    private static MessageBusTestHarness HarnessOf(ServiceProvider provider)
        => provider.GetRequiredService<MessageBusTestHarness>();

    private static string ServiceNameOf(ServiceProvider provider)
    {
        var host = provider.GetRequiredService<IMessagingRuntime>().Host;
        return host.ServiceName ?? host.AssemblyName!;
    }

    private static async Task SendAsync(ServiceProvider provider, Func<IMessageBus, ValueTask> send)
    {
        await using var scope = provider.CreateAsyncScope();
        await send(scope.ServiceProvider.GetRequiredService<IMessageBus>());
    }

    private static async Task<PlaceOrderResponse> RequestOrderAsync(
        ServiceProvider provider,
        CancellationToken cancellationToken)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider
            .GetRequiredService<IMessageBus>()
            .RequestAsync(new PlaceOrderRequest(s_orderId), cancellationToken);
    }

    public sealed record PlaceOrderRequest(Guid OrderId) : IEventRequest<PlaceOrderResponse>;

    public abstract record PlaceOrderResponse
    {
        public sealed record Accepted : PlaceOrderResponse;

        public sealed record Rejected : PlaceOrderResponse;
    }

    public sealed record ChargeCardRequest(Guid OrderId) : IEventRequest<ChargeCardResponse>;

    public abstract record ChargeCardResponse
    {
        public sealed record Accepted : ChargeCardResponse;

        public sealed record Declined(string Reason) : ChargeCardResponse;
    }

    public sealed record CancelOrderRequest(Guid OrderId) : IEventRequest;

    public sealed record OrderAbandoned(Guid? CorrelationId) : ICorrelatable;

    public sealed class OrderState : SagaStateBase
    {
        public Guid OrderId { get; set; }

        public string? Reason { get; set; }
    }

    /// <summary>
    /// A saga without <c>OnFault</c>, which waits for ever when its request fails.
    /// </summary>
    public sealed class ChargingSaga : Saga<OrderState>
    {
        protected override void Configure(ISagaDescriptor<OrderState> descriptor)
        {
            descriptor
                .Initially()
                .OnRequest<PlaceOrderRequest>()
                .StateFactory(r => new OrderState { Id = r.OrderId, OrderId = r.OrderId })
                .Send(state => new ChargeCardRequest(state.OrderId))
                .TransitionTo("Charging");

            descriptor
                .During("Charging")
                .OnReply<ChargeCardResponse.Accepted>()
                .TransitionTo("Placed");

            descriptor.Finally("Placed").Respond(_ => new PlaceOrderResponse.Accepted());
        }
    }

    public sealed class OrderSaga : Saga<OrderState>
    {
        protected override void Configure(ISagaDescriptor<OrderState> descriptor)
        {
            descriptor.Timeout(TimeSpan.FromHours(1));
            descriptor.DuringAny().OnTimeout().TransitionTo(StateNames.TimedOut);

            descriptor
                .Initially()
                .OnRequest<PlaceOrderRequest>()
                .StateFactory(r => new OrderState { Id = r.OrderId, OrderId = r.OrderId })
                .Send(state => new ChargeCardRequest(state.OrderId))
                .TransitionTo("Charging");

            descriptor
                .During("Charging")
                .OnReply<ChargeCardResponse.Accepted>()
                .TransitionTo("Placed");

            descriptor
                .During("Charging")
                .OnReply<ChargeCardResponse.Declined>()
                .Then((state, declined) => state.Reason = declined.Reason)
                .Send(state => new CancelOrderRequest(state.OrderId))
                .TransitionTo("Cancelling");

            descriptor
                .During("Charging")
                .OnFault()
                .Send(state => new CancelOrderRequest(state.OrderId))
                .TransitionTo("Cancelling");

            descriptor.During("Cancelling").OnReply<AcknowledgedEvent>().TransitionTo("Rejected");

            descriptor.During("Cancelling").OnEvent<OrderAbandoned>().TransitionTo("Rejected");

            descriptor.Finally("Placed").Respond(_ => new PlaceOrderResponse.Accepted());

            descriptor.Finally("Rejected").Respond(_ => new PlaceOrderResponse.Rejected());
        }
    }

    public sealed record CountingStarted(Guid Id);

    public sealed record CountingSkipped(Guid Id);

    public sealed class CountingState : SagaStateBase
    {
        public int Count { get; set; }
    }

    /// <summary>
    /// Lets the first calls fail.
    /// </summary>
    public sealed class Failures(int count)
    {
        private int _remaining = count;

        public void ThrowIfAnyIsLeft()
        {
            if (Interlocked.Decrement(ref _remaining) >= 0)
            {
                throw new InvalidOperationException("The transition failed.");
            }
        }
    }

    public sealed class CountingSaga(Failures failures) : Saga<CountingState>
    {
        protected override void Configure(ISagaDescriptor<CountingState> descriptor)
        {
            descriptor
                .Initially()
                .OnEvent<CountingStarted>()
                .StateFactory(e => new CountingState { Id = e.Id })
                .Then(
                    (state, _) =>
                    {
                        state.Count++;
                        failures.ThrowIfAnyIsLeft();
                    })
                .TransitionTo("Counting");

            descriptor
                .Initially()
                .OnEvent<CountingSkipped>()
                .StateFactory(e => new CountingState { Id = e.Id })
                .TransitionTo("Counted");

            descriptor.During("Counting").OnEvent<CountingSkipped>().TransitionTo("Counted");

            descriptor.Finally("Counted");
        }
    }

    public sealed record ParallelStarted(Guid Id);

    public sealed record ReserveRequest : IEventRequest<ReserveResponse>;

    public sealed record ReserveResponse;

    public sealed record PrintRequest : IEventRequest<PrintResponse>;

    public sealed record PrintResponse;

    public sealed class ParallelState : SagaStateBase;

    /// <summary>
    /// Holds two replies until each has loaded the state that the other one changes.
    /// </summary>
    public sealed class Overlap
    {
        private readonly Barrier _barrier = new(2);

        public void Wait() => _barrier.SignalAndWait(TestContext.Current.CancellationToken);
    }

    public sealed record CountingClosed(Guid Id) : ICorrelatable
    {
        public Guid? CorrelationId => Id;
    }

    /// <summary>
    /// Lets another writer change the state under the first run of a step, and holds the repeat.
    /// </summary>
    public sealed class Contention
    {
        private int _runs;

        public InMemorySagaStateStorage Storage { get; set; } = null!;

        public TaskCompletionSource Repeating { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ManualResetEventSlim Release { get; } = new();

        public void Run(string sagaName, CountingState state)
        {
            if (Interlocked.Increment(ref _runs) == 1)
            {
                var other = new CountingState { Id = state.Id, State = "Open" };
                Storage.Save(sagaName, state.Id, other);
                return;
            }

            Repeating.TrySetResult();
            Release.Wait(TestContext.Current.CancellationToken);
        }
    }

    public sealed class ContendedSaga(Contention contention) : Saga<CountingState>
    {
        protected override void Configure(ISagaDescriptor<CountingState> descriptor)
        {
            descriptor
                .Initially()
                .OnEvent<CountingStarted>()
                .StateFactory(e => new CountingState { Id = e.Id })
                .TransitionTo("Open");

            descriptor
                .During("Open")
                .OnEvent<CountingClosed>()
                .Then((state, _) => contention.Run(Name, state))
                .TransitionTo("Closed");

            descriptor.Finally("Closed");
        }
    }

    private sealed class StepListener(Action<SagaStep> onStep)
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.SagaStep is { } step)
            {
                onStep(step);
            }
        }
    }

    public sealed class ParallelSaga(Overlap overlap) : Saga<ParallelState>
    {
        protected override void Configure(ISagaDescriptor<ParallelState> descriptor)
        {
            descriptor
                .Initially()
                .OnEvent<ParallelStarted>()
                .StateFactory(e => new ParallelState { Id = e.Id })
                .Send(_ => new ReserveRequest())
                .Send(_ => new PrintRequest())
                .TransitionTo("AwaitingBoth");

            descriptor
                .During("AwaitingBoth")
                .OnReply<ReserveResponse>()
                .Then((_, _) => overlap.Wait())
                .TransitionTo("AwaitingPrint");

            descriptor
                .During("AwaitingBoth")
                .OnReply<PrintResponse>()
                .Then((_, _) => overlap.Wait())
                .TransitionTo("AwaitingReservation");

            descriptor.During("AwaitingPrint").OnReply<PrintResponse>().TransitionTo("Done");

            descriptor
                .During("AwaitingReservation")
                .OnReply<ReserveResponse>()
                .TransitionTo("Done");

            descriptor.Finally("Done");
        }
    }
}
