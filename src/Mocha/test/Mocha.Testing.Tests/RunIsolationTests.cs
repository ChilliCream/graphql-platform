using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Testing.Tests;

public sealed class RunIsolationTests
{
    private static readonly TestRunOptions s_noDeadline = new() { Timeout = TimeSpan.FromDays(1) };

    private const string WorkOutsideRuns =
        "Work was recorded outside a run, so no run waited for it or checked its failures. "
        + "Start it inside RunAsync or ContinueAsync, or keep the run that causes it "
        + "open until the work has finished.";

    [Fact]
    public async Task RunAsync_Should_WaitForEverySubscriber_When_SiblingIsStillRunning()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var gates = new Gates();
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<OrderPlaced>(_ => { }, "fast")
                .AddTestEventHandler<OrderPlaced>(o => gates.HoldAsync(o.Id), "slow"),
            ct);

        // act
        var run = host.RunAsync(bus => bus.PublishAsync(new OrderPlaced(1), ct), s_noDeadline, ct);
        await gates.Started(1).WaitAsync(ct);
        var completedWhileHeld = run.IsCompleted;
        gates.Release(1);
        var result = await run;

        // assert
        Assert.False(completedWhileHeld);
        Assert.Equal(
            ["fast", "slow"],
            result.Consumed<OrderPlaced>().Select(m => m.ConsumerName).Order());
        result.ShouldHaveNoFailures();
    }

    [Fact]
    public async Task RunAsync_Should_WaitForQueuedMessage_When_ReceiveHasNotStarted()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<OrderPlaced>(_ => { })
                .UseReceive(
                    new ReceiveMiddlewareConfiguration(
                        (_, next) => async context =>
                        {
                            arrived.TrySetResult();
                            await release.Task;
                            await next(context);
                        },
                        "Gate"),
                    before: "ReceiveInstrumentation"),
            ct);

        // act
        var run = host.RunAsync(bus => bus.PublishAsync(new OrderPlaced(2), ct), s_noDeadline, ct);
        await arrived.Task.WaitAsync(ct);
        var completedWhileQueued = run.IsCompleted;
        release.SetResult();
        var result = await run;

        // assert
        Assert.False(completedWhileQueued);
        Assert.Equal(new OrderPlaced(2), result.ShouldHaveConsumed<OrderPlaced>());
        Assert.Single(result.Deliveries(MessageDeliveryKind.Enqueued));
        Assert.Single(result.Deliveries(MessageDeliveryKind.Acknowledged));
    }

    [Fact]
    public async Task RunAsync_Should_IgnoreAnotherRunsFailure_When_CausalRunsOverlapOnOneHost()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var gates = new Gates();
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddRequestHandler<PlaceOrderHandler>()
                .AddTestEventHandler<OrderPlaced>(async o =>
                {
                    await gates.HoldAsync(o.Id);
                    if (o.Id == 2)
                    {
                        throw new InvalidOperationException("payment declined for order 2");
                    }
                }),
            ct);
        var causal = s_noDeadline with { Attribution = RunAttribution.Causal };
        gates.Release(2);

        // act
        var first = host.RunAsync(bus => bus.SendAsync(new PlaceOrder(1), ct), causal, ct);
        await gates.Started(1).WaitAsync(ct);
        var second = await Assert.ThrowsAsync<MessageTrackingException>(
            () => host.RunAsync(bus => bus.SendAsync(new PlaceOrder(2), ct), causal, ct));
        var firstCompletedEarly = first.IsCompleted;
        gates.Release(1);
        var result = await first;

        // assert
        Assert.Equal(
            "The run failed: OrderPlaced HandlerFailed at TestOrderPlacedEventHandler1: "
                + "InvalidOperationException: payment declined for order 2. "
                + "Set TestRunOptions.AllowFailures to assert on failures instead.",
            second.Headline());
        Assert.False(firstCompletedEarly);
        result.ShouldHaveNoFailures();
        Assert.Equal(
            [new OrderPlaced(1)],
            result.Timeline.Select(m => m.Message).OfType<OrderPlaced>().Distinct());
        Assert.Equal(new OrderPlaced(1), result.ShouldHaveConsumed<OrderPlaced>());
    }

    [Fact]
    public async Task RunAsync_Should_FailOnFirstFailure_When_RetriesWouldTakeLonger()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddResilience(p => p.On<InvalidOperationException>()
                    .Retry(5, TimeSpan.FromDays(1), RetryBackoffType.Constant))
                .AddTestEventHandler<OrderPlaced>(
                    _ => throw new InvalidOperationException("inventory service unavailable")),
            ct);

        // act
        var error = await Assert.ThrowsAsync<MessageTrackingException>(
            () => host.RunAsync(
                bus => bus.PublishAsync(new OrderPlaced(3), ct),
                s_noDeadline with { StopTimeout = TimeSpan.Zero },
                ct));

        // assert
        Assert.Equal(
            "The run failed: OrderPlaced HandlerFailed at TestOrderPlacedEventHandler1: "
                + "InvalidOperationException: inventory service unavailable. "
                + "Set TestRunOptions.AllowFailures to assert on failures instead.",
            error.Headline());
        Assert.Equal("inventory service unavailable", error.InnerException?.Message);
    }

    [Fact]
    public async Task RunAsync_Should_ReportParkedRedelivery_When_FailuresAreAllowed()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddResilience(p => p.On<InvalidOperationException>()
                    .Retry(1, TimeSpan.Zero, RetryBackoffType.Constant)
                    .ThenRedeliver([TimeSpan.FromHours(1)]))
                .AddTestEventHandler<OrderPlaced>(_ => throw new InvalidOperationException("declined")),
            ct);

        // act
        var run = await host.RunAsync(
            bus => bus.PublishAsync(new OrderPlaced(4), ct),
            s_noDeadline with { AllowFailures = true },
            ct);

        // assert
        Assert.Equal(2, run.Failed<OrderPlaced>().Count(m => m.Stage == MessageStage.Failed));
        Assert.Single(run.Deliveries(MessageDeliveryKind.Redelivered));
        Assert.Equal(typeof(OrderPlaced), Assert.Single(run.Scheduled).MessageType);
        Assert.Empty(run.Consumed);
    }

    [Fact]
    public async Task RunAsync_Should_NotAttributeLaterWork_When_ActionLeavesBackgroundTask()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<OrderPlaced>(_ => { }),
            ct);
        Task? background = null;

        // act
        var run = await host.RunAsync(
            bus =>
            {
                background = Task.Run(async () =>
                {
                    await release.Task;
                    await bus.PublishAsync(new OrderPlaced(99), CancellationToken.None);
                }, CancellationToken.None);
                return bus.PublishAsync(new OrderPlaced(5), ct);
            },
            s_noDeadline,
            ct);
        release.SetResult();
        await background!;
        var leak = Assert.Throws<MessageTrackingException>(host.ShouldHaveNoWorkOutsideRuns);

        // assert
        Assert.Equal(new OrderPlaced(5), run.ShouldHaveConsumed<OrderPlaced>());
        Assert.Equal(
            [new OrderPlaced(5)],
            run.Timeline.Select(m => m.Message).OfType<OrderPlaced>().Distinct());
        Assert.Equal(
            WorkOutsideRuns,
            leak.Headline());
        Assert.Contains(" DispatchStarted OrderPlaced ", leak.DiagnosticOutput);
    }

    [Fact]
    public async Task DisposeAsync_Should_NotThrow_When_MessageIsDispatchedOutsideARun()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<OrderPlaced>(_ => { }),
            ct);
        await host.RunAsync(bus => bus.PublishAsync(new OrderPlaced(6), ct), s_noDeadline, ct);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider
                .GetRequiredService<IMessageBus>()
                .PublishAsync(new OrderPlaced(60), ct);
        }

        // act
        var error = await Record.ExceptionAsync(() => host.DisposeAsync().AsTask());

        // assert
        Assert.Null(error);
        Assert.Contains(
            new OrderPlaced(60),
            host.Tracker.Snapshot().Published<OrderPlaced>().Select(m => m.Message));
        Assert.Equal(
            WorkOutsideRuns,
            Assert.Throws<MessageTrackingException>(host.ShouldHaveNoWorkOutsideRuns).Headline());
    }

    [Fact]
    public async Task RunAsync_Should_KeepFullHistory_When_RunExceedsTrackerCapacity()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker(capacity: 16);
        await using var host = await SessionHost.StartAsync(
            b => b.AddTestEventHandler<OrderPlaced>(_ => { }),
            ct,
            tracker);

        // act
        var run = await tracker.RunAsync(
            async () =>
            {
                for (var i = 0; i < 40; i++)
                {
                    await host.Bus.PublishAsync(new OrderPlaced(i), ct);
                }
            },
            s_noDeadline,
            ct);

        // assert
        Assert.Equal(40, run.Consumed<OrderPlaced>().Count);
        Assert.Throws<MessageTrackingException>(tracker.Snapshot);
    }

    [Fact]
    public async Task RunAsync_Should_FailWithWorkInFlight_When_DeadlinePasses()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var gates = new Gates();
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<OrderPlaced>(o => gates.HoldAsync(o.Id), "stuck"),
            ct);

        // act
        var error = await Assert.ThrowsAsync<MessageTrackingException>(
            () => host.RunAsync(
                bus => bus.PublishAsync(new OrderPlaced(7), ct),
                new TestRunOptions
                {
                    Timeout = TimeSpan.FromMilliseconds(100),
                    StopTimeout = TimeSpan.Zero
                },
                ct));
        gates.Release(7);

        // assert
        Assert.Equal(
            "The run did not complete within 00:00:00.1000000. Still in flight:",
            error.Headline().Split(Environment.NewLine)[0]);
    }

    public sealed record PlaceOrder(int Id);

    public sealed record OrderPlaced(int Id);

    public sealed class PlaceOrderHandler(IMessageBus bus) : IEventRequestHandler<PlaceOrder>
    {
        public ValueTask HandleAsync(PlaceOrder request, CancellationToken cancellationToken)
            => bus.PublishAsync(new OrderPlaced(request.Id), cancellationToken);
    }

    private sealed class Gates
    {
        private readonly Dictionary<
            int,
            (TaskCompletionSource Started, TaskCompletionSource Release)> _gates = [];

        public Task Started(int id) => Get(id).Started.Task;

        public void Release(int id) => Get(id).Release.TrySetResult();

        public async Task HoldAsync(int id)
        {
            var gate = Get(id);
            gate.Started.TrySetResult();
            await gate.Release.Task;
        }

        private (TaskCompletionSource Started, TaskCompletionSource Release) Get(int id)
        {
            lock (_gates)
            {
                if (!_gates.TryGetValue(id, out var gate))
                {
                    gate = (
                        new(TaskCreationOptions.RunContinuationsAsynchronously),
                        new(TaskCreationOptions.RunContinuationsAsynchronously));
                    _gates[id] = gate;
                }

                return gate;
            }
        }
    }
}
