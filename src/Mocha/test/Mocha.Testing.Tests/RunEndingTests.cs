using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.InMemory;

namespace Mocha.Testing.Tests;

public sealed class RunEndingTests
{
    private static readonly TimeSpan s_deadline = TimeSpan.FromMinutes(1);

    private static readonly TestRunOptions s_options = new()
    {
        Timeout = s_deadline,
        StopTimeout = s_deadline
    };

    private const string WorkOutsideRuns =
        "Work was recorded outside a run, so no run waited for it or checked its failures. "
        + "Start it inside RunAsync or ContinueAsync, or keep the run that causes it "
        + "open until the work has finished.";

    [Fact]
    public async Task RunAsync_Should_CancelTheActionsToken_When_DeadlinePasses()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var stoppedByToken = false;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<Reserved>(_ => { }, "desk"),
            ct);

        // act
        var error = await Record.ExceptionAsync(
            () => host.RunAsync(
                async (_, token) =>
                {
                    try
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, token);
                    }
                    finally
                    {
                        stoppedByToken = token.IsCancellationRequested;
                    }
                },
                s_options with { Timeout = TimeSpan.FromMilliseconds(50) },
                ct));
        var next = await host.RunAsync(bus => bus.PublishAsync(new Reserved(1), ct), s_options, ct);

        // assert
        Assert.True(stoppedByToken);
        Assert.Equal(
            "The run did not complete within 00:00:00.0500000. Still in flight:"
                + Environment.NewLine
                + "  (the action itself)"
                + Environment.NewLine,
            Assert.IsType<MessageTrackingException>(error).Headline());
        Assert.Equal(["desk"], next.Consumed<Reserved>().Select(m => m.ConsumerName));
    }

    [Fact]
    public async Task RunAsync_Should_CancelTheActionsToken_When_HandlerFails()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var stoppedByToken = false;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<Reserved>(
                _ => throw new InvalidOperationException("declined"),
                "desk"),
            ct);

        // act
        var error = await Record.ExceptionAsync(
            () => host.RunAsync(
                async (bus, token) =>
                {
                    await bus.PublishAsync(new Reserved(2), ct);
                    try
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, token);
                    }
                    finally
                    {
                        stoppedByToken = token.IsCancellationRequested;
                    }
                },
                s_options,
                ct));

        // assert
        Assert.True(stoppedByToken);
        var failed = Assert.IsType<MessageTrackingException>(error);
        Assert.Equal(
            "The run failed: Reserved HandlerFailed at desk: InvalidOperationException: declined. "
                + "Set TestRunOptions.AllowFailures to assert on failures instead.",
            failed.Headline());
        Assert.Equal("declined", failed.InnerException?.Message);
    }

    [Fact]
    public async Task RunAsync_Should_ReportTheTimeout_When_ActionsCancellationCallbackThrows()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<Reserved>(_ => { }, "desk"),
            ct);

        // act
        var error = await Record.ExceptionAsync(
            () => host.RunAsync(
                (_, token) => WaitWithThrowingCallbackAsync(token),
                s_options with { Timeout = TimeSpan.FromMilliseconds(50) },
                ct));

        // assert
        Assert.Equal(
            "The run did not complete within 00:00:00.0500000. Still in flight:"
                + Environment.NewLine
                + "  (the action itself)"
                + Environment.NewLine,
            Assert.IsType<MessageTrackingException>(error).Headline());
    }

    [Fact]
    public async Task RunAsync_Should_ReportTheFailure_When_ActionsCancellationCallbackThrows()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<Reserved>(
                _ => throw new InvalidOperationException("declined"),
                "desk"),
            ct);

        // act
        var error = await Record.ExceptionAsync(
            () => host.RunAsync(
                async (bus, token) =>
                {
                    await bus.PublishAsync(new Reserved(4), ct);
                    await WaitWithThrowingCallbackAsync(token);
                },
                s_options,
                ct));

        // assert
        Assert.Equal(
            "The run failed: Reserved HandlerFailed at desk: InvalidOperationException: declined. "
                + "Set TestRunOptions.AllowFailures to assert on failures instead.",
            Assert.IsType<MessageTrackingException>(error).Headline());
    }

    [Fact]
    public async Task RunAsync_Should_CancelTheActionsTokenAndWaitForIt_When_CallerCancels()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stoppedByToken = false;
        await using var host = await SessionHost.StartAsync(
            b => b.AddTestEventHandler<Reserved>(_ => { }, "desk"),
            ct);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var run = host.Tracker.RunAsync(
            async token =>
            {
                entered.SetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
                finally
                {
                    stoppedByToken = token.IsCancellationRequested;
                }
            },
            s_options,
            cancellation.Token);
        await entered.Task.WaitAsync(ct);

        // act
        await cancellation.CancelAsync();
        var error = await Record.ExceptionAsync(() => run);
        var next = await host.Tracker.RunAsync(
            () => host.Bus.PublishAsync(new Reserved(3), ct),
            s_options,
            ct);

        // assert
        Assert.True(stoppedByToken);
        Assert.Equal(
            cancellation.Token,
            Assert.IsType<OperationCanceledException>(error, exactMatch: false).CancellationToken);
        Assert.Equal(["desk"], next.Consumed<Reserved>().Select(m => m.ConsumerName));
    }

    [Fact]
    public async Task RunAsync_Should_LeaveTrackerUsable_When_FailedRunsSiblingFinishesWithinTheBound()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await InMemoryTestHost.StartAsync(
            b => b
                .AddTestEventHandler<Reserved>(
                    async _ =>
                    {
                        entered.TrySetResult();
                        await release.Task;
                    },
                    "slow")
                .AddTestEventHandler<Reserved>(
                    async _ =>
                    {
                        await entered.Task;
                        throw new InvalidOperationException("declined");
                    },
                    "failing")
                .AddTestEventHandler<LateNotice>(_ => { }, "desk"),
            ct);

        // act
        var failure = await Record.ExceptionAsync(
            () => host.RunAsync(
                (bus, token) =>
                {
                    token.Register(() => release.TrySetResult());
                    return bus.PublishAsync(new Reserved(4), ct);
                },
                s_options,
                ct));
        var next = await host.RunAsync(
            bus => bus.PublishAsync(new LateNotice(4), ct),
            s_options,
            ct);
        var unreported = Record.Exception(host.ShouldHaveNoWorkOutsideRuns);

        // assert
        var failed = Assert.IsType<MessageTrackingException>(failure);
        Assert.Equal("declined", failed.InnerException?.Message);
        Assert.Contains(
            failed.DiagnosticOutput.Split(Environment.NewLine),
            line => line.Contains(" Consumed Reserved ") && line.Contains(" -> slow "));
        Assert.Equal(["desk"], next.Consumed<LateNotice>().Select(m => m.ConsumerName));
        Assert.Null(unreported);
    }

    [Fact]
    public async Task RunAsync_Should_ReportLeftoverWorkOnce_When_ItFinishesAfterTheRunEnded()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await InMemoryTestHost.StartAsync(
            b => b
                .AddTestEventHandler<Reserved>(
                    async _ =>
                    {
                        entered.TrySetResult();
                        await release.Task;
                    },
                    "slow")
                .AddTestEventHandler<Reserved>(
                    async _ =>
                    {
                        await entered.Task;
                        throw new InvalidOperationException("declined");
                    },
                    "failing"),
            ct);
        await using var session = host.Tracker.BeginSession(s_deadline);
        var failure = await Record.ExceptionAsync(
            () => host.RunAsync(
                bus => bus.PublishAsync(new Reserved(5), ct),
                s_options with { StopTimeout = TimeSpan.Zero },
                ct));
        release.SetResult();
        await session.WaitForCountAsync(
            m => m.Delivery == MessageDeliveryKind.Acknowledged,
            2,
            "both subscribers acknowledged",
            ct);

        // act
        var reported = await Record.ExceptionAsync(
            () => host.RunAsync(_ => ValueTask.CompletedTask, s_options, ct));
        var afterReport = await host.RunAsync(_ => ValueTask.CompletedTask, s_options, ct);

        // assert
        Assert.IsType<MessageTrackingException>(failure);
        var outside = Assert.IsType<MessageTrackingException>(reported);
        Assert.Equal(WorkOutsideRuns, outside.Headline());
        Assert.Contains(
            outside.DiagnosticOutput.Split(Environment.NewLine),
            line => line.Contains(" Consumed Reserved ") && line.Contains(" -> slow "));
        Assert.Empty(afterReport.Timeline);
    }

    [Fact]
    public async Task RunAsync_Should_AdoptWorkInFlight_When_FirstRunOpens()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<Reserved>(
                async _ =>
                {
                    entered.TrySetResult();
                    await release.Task;
                },
                "slow"),
            ct);
        await PublishOutsideAsync(host.Services, new Reserved(6), ct);
        await entered.Task.WaitAsync(ct);

        // act
        var run = host.RunAsync(_ => ValueTask.CompletedTask, s_options, ct);
        var completedWhileHeld = run.IsCompleted;
        release.SetResult();
        var result = await run;
        var unreported = Record.Exception(host.ShouldHaveNoWorkOutsideRuns);

        // assert
        Assert.False(completedWhileHeld);
        Assert.Equal(["slow"], result.Consumed<Reserved>().Select(m => m.ConsumerName));
        Assert.Single(result.Deliveries(MessageDeliveryKind.Acknowledged));
        Assert.Empty(result.Published<Reserved>());
        Assert.Null(unreported);
    }

    [Fact]
    public async Task RunAsync_Should_FailNextRun_When_ApplicationPublishedAfterTheRunOnItsOwnProvider()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var provider = new ServiceCollection()
            .AddMessageBus()
            .AddInMemory()
            .AddMessageTracking(tracker)
            .AddTestEventHandler<Reserved>(_ => { }, "desk")
            .AddTestEventHandler<LateNotice>(_ => { }, "mail")
            .Services
            .BuildServiceProvider();
        await using var running = await provider.StartMessageBusAsync(ct);
        await using var session = tracker.BeginSession(s_deadline);
        var first = await tracker.RunAsync(
            () => PublishOutsideAsync(provider, new Reserved(7), ct),
            s_options,
            ct);
        await PublishOutsideAsync(provider, new LateNotice(7), ct);
        await session.WaitForSettledAsync<LateNotice>(ct);

        // act
        var next = await Record.ExceptionAsync(
            () => tracker.RunAsync(() => default, s_options, ct));
        var afterReport = await tracker.RunAsync(() => default, s_options, ct);

        // assert
        first.ShouldNotHavePublished<LateNotice>();
        var outside = Assert.IsType<MessageTrackingException>(next);
        Assert.Equal(WorkOutsideRuns, outside.Headline());
        Assert.Contains(" Dispatched LateNotice ", outside.DiagnosticOutput);
        Assert.Empty(afterReport.Timeline);
    }

    [Fact]
    public async Task ShouldHaveNoWorkOutsideRuns_Should_ReportOnce_When_ApplicationPublishedAfterTheRun()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var provider = new ServiceCollection()
            .AddMessageBus()
            .AddInMemory()
            .AddMessageTracking(tracker)
            .AddTestEventHandler<LateNotice>(_ => { }, "mail")
            .Services
            .BuildServiceProvider();
        await using var running = await provider.StartMessageBusAsync(ct);
        await using var session = tracker.BeginSession(s_deadline);
        await tracker.RunAsync(() => default, s_options, ct);
        await PublishOutsideAsync(provider, new LateNotice(8), ct);
        await session.WaitForSettledAsync<LateNotice>(ct);

        // act
        var reported = Record.Exception(tracker.ShouldHaveNoWorkOutsideRuns);
        var again = Record.Exception(tracker.ShouldHaveNoWorkOutsideRuns);
        var next = await tracker.RunAsync(() => default, s_options, ct);

        // assert
        var outside = Assert.IsType<MessageTrackingException>(reported);
        Assert.Equal(WorkOutsideRuns, outside.Headline());
        Assert.Contains(" Dispatched LateNotice ", outside.DiagnosticOutput);
        Assert.Null(again);
        Assert.Empty(next.Timeline);
    }

    [Fact]
    public async Task ShouldHaveNoWorkOutsideRuns_Should_Report_When_HostPublishedAndNeverOpenedARun()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<Reserved>(_ => { }, "desk"),
            ct);
        await using var session = host.Tracker.BeginSession(s_deadline);
        await PublishOutsideAsync(host.Services, new Reserved(9), ct);
        await session.WaitForSettledAsync<Reserved>(ct);

        // act
        var reported = Record.Exception(host.ShouldHaveNoWorkOutsideRuns);
        var again = Record.Exception(host.ShouldHaveNoWorkOutsideRuns);

        // assert
        Assert.Equal(
            WorkOutsideRuns,
            Assert.IsType<MessageTrackingException>(reported).Headline());
        Assert.Null(again);
    }

    [Fact]
    public async Task RunAsync_Should_ClearEarlierWorkSilently_When_FirstRunOpens()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<Reserved>(_ => { }, "desk"),
            ct);
        await using var session = host.Tracker.BeginSession(s_deadline);
        await PublishOutsideAsync(host.Services, new Reserved(9), ct);
        await session.WaitForSettledAsync<Reserved>(ct);

        // act
        var first = await host.RunAsync(_ => ValueTask.CompletedTask, s_options, ct);
        var afterFirstRun = Record.Exception(host.ShouldHaveNoWorkOutsideRuns);

        // assert
        Assert.Empty(first.Timeline);
        Assert.Null(afterFirstRun);
    }

    [Fact]
    public async Task ShouldHaveNoWorkOutsideRuns_Should_ListTheFirstEvents_When_ManyWereRecorded()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<Reserved>(_ => { }, "desk"),
            ct);
        await using var session = host.Tracker.BeginSession(s_deadline);
        await host.RunAsync(_ => ValueTask.CompletedTask, s_options, ct);
        for (var i = 0; i < 10; i++)
        {
            await PublishOutsideAsync(host.Services, new Reserved(10 + i), ct);
        }

        await session.WaitForCountAsync(
            m => m.Delivery == MessageDeliveryKind.Acknowledged,
            10,
            "every message acknowledged",
            ct);
        var recorded = session.Snapshot().Timeline;

        // act
        var reported = Assert.Throws<MessageTrackingException>(host.ShouldHaveNoWorkOutsideRuns);

        // assert
        var lines = reported.DiagnosticOutput.Split(
            Environment.NewLine,
            StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(
            recorded.Take(50).Select(m => $"#{m.Sequence} "),
            lines.Skip(1).Take(50).Select(line => line[..(line.IndexOf(' ') + 1)]));
        Assert.Equal($"({recorded.Count - 50} later events omitted)", lines[^1]);
        Assert.Equal(52, lines.Length);
    }

    [Fact]
    public async Task ContinueAsync_Should_PassATokenToTheAction_When_ActionAcceptsOne()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var stoppedByToken = false;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<Reserved>(_ => { }, "desk"),
            ct);
        var first = await host.RunAsync(
            bus => bus.PublishAsync(new Reserved(20), ct),
            s_options,
            ct);

        // act
        var error = await Record.ExceptionAsync(
            () => first.ContinueAsync(
                async token =>
                {
                    try
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, token);
                    }
                    finally
                    {
                        stoppedByToken = token.IsCancellationRequested;
                    }
                },
                s_options with { Timeout = TimeSpan.FromMilliseconds(50) },
                ct));

        // assert
        Assert.True(stoppedByToken);
        Assert.Equal(
            "The run did not complete within 00:00:00.0500000. Still in flight:"
                + Environment.NewLine
                + "  (the action itself)"
                + Environment.NewLine,
            Assert.IsType<MessageTrackingException>(error).Headline());
    }

    [Fact]
    public async Task RunAsync_Should_RejectOptions_When_StopTimeoutIsNegative()
    {
        // arrange
        var tracker = new MessageTracker();
        var options = s_options with { StopTimeout = TimeSpan.FromSeconds(-1) };

        // act
        var error = await Record.ExceptionAsync(
            () => tracker.RunAsync(() => default, options, TestContext.Current.CancellationToken));

        // assert
        Assert.IsType<ArgumentOutOfRangeException>(error);
    }

    private static async ValueTask PublishOutsideAsync<T>(
        IServiceProvider services,
        T message,
        CancellationToken cancellationToken)
        where T : notnull
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider
            .GetRequiredService<IMessageBus>()
            .PublishAsync(message, cancellationToken);
    }

    private static async ValueTask WaitWithThrowingCallbackAsync(CancellationToken token)
    {
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var completes = token.Register(() => stopped.TrySetResult());
        await using var throws = token.Register(
            () => throw new InvalidOperationException("the callback failed"));
        await stopped.Task;
    }

    public sealed record Reserved(int Id);

    public sealed record LateNotice(int Id);
}
