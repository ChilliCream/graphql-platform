using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit.Sdk;

namespace Mocha.Testing.Tests;

public sealed class RunLifecycleTests
{
    private static readonly TimeSpan s_deadline = TimeSpan.FromMinutes(1);
    private static readonly TestRunOptions s_options = new() { Timeout = s_deadline };

    private const string WorkOutsideRuns =
        "Work was recorded outside a run, so no run waited for it or checked its failures. "
        + "Start it inside RunAsync or ContinueAsync, or keep the run that causes it "
        + "open until the work has finished.";

    private const string WorkLeftRunning =
        "Work that an earlier run left running when it ended is still running. A run cannot "
        + "start until that work has finished.";

    [Fact]
    public async Task RunAsync_Should_FailNextRunOnHost_When_BackgroundWorkPublishedBetweenRuns()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var jobs = Channel.CreateUnbounded<int>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<Reserved>((m, c) => jobs.Writer.WriteAsync(m.Id, c).AsTask())
                .AddTestEventHandler<LateNotice>(_ => { }),
            ct);
        await using var session = host.Tracker.BeginSession(s_deadline);
        var worker = Task.Run(
            async () =>
            {
                var id = await jobs.Reader.ReadAsync(ct);
                await release.Task;
                await using var scope = host.Services.CreateAsyncScope();
                await scope.ServiceProvider
                    .GetRequiredService<IMessageBus>()
                    .PublishAsync(new LateNotice(id), ct);
            },
            ct);
        var first = await host.RunAsync(
            bus => bus.PublishAsync(new Reserved(1), ct),
            s_options,
            ct);
        release.SetResult();
        await worker;
        await session.WaitForSettledAsync<LateNotice>(ct);

        // act
        var next = await Record.ExceptionAsync(
            () => host.RunAsync(_ => ValueTask.CompletedTask, s_options, ct));
        var afterReport = await host.RunAsync(_ => ValueTask.CompletedTask, s_options, ct);

        // assert
        first.ShouldNotHavePublished<LateNotice>();
        var outside = Assert.IsType<MessageTrackingException>(next);
        Assert.Equal(WorkOutsideRuns, outside.Headline());
        Assert.Contains(" Dispatched LateNotice ", outside.DiagnosticOutput);
        Assert.Empty(afterReport.Timeline);
    }

    [Fact]
    public async Task DisposeAsync_Should_KeepTheTestsOwnFailure_When_HostHasUnobservedWork()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<Reserved>(_ => { }),
            ct);
        await using var session = host.Tracker.BeginSession(s_deadline);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider
                .GetRequiredService<IMessageBus>()
                .PublishAsync(new Reserved(2), ct);
        }

        await session.WaitForSettledAsync<Reserved>(ct);
        var failure = new XunitException("the assertion the test made");

        // act
        var observed = await Record.ExceptionAsync(
            async () =>
            {
                await using (host)
                {
                    throw failure;
                }
            });

        // assert
        Assert.Equal(
            [new Reserved(2)],
            session.Snapshot().Published<Reserved>().Select(m => m.Message));
        Assert.NotNull(observed);
        Assert.Same(failure, observed);
    }

    [Fact]
    public async Task RunAsync_Should_RefuseNextRun_When_CancelledRunsActionIsStillRunning()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<Reserved>(_ => { }),
            ct);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var first = host.RunAsync(
            async _ =>
            {
                entered.SetResult();
                await release.Task;
                finished.SetResult();
            },
            s_options with { StopTimeout = TimeSpan.Zero },
            cancellation.Token);
        await entered.Task.WaitAsync(ct);
        await cancellation.CancelAsync();
        var cancelled = await Record.ExceptionAsync(() => first);

        // act
        Exception? refusal;
        bool actionWasRunning;
        try
        {
            refusal = await Record.ExceptionAsync(
                () => host.RunAsync(_ => ValueTask.CompletedTask, s_options, ct));
            actionWasRunning = !finished.Task.IsCompleted;
        }
        finally
        {
            release.TrySetResult();
        }

        await finished.Task.WaitAsync(ct);

        // assert
        Assert.IsType<OperationCanceledException>(cancelled, exactMatch: false);
        Assert.True(actionWasRunning);
        var refused = Assert.IsType<MessageTrackingException>(refusal);
        Assert.Equal(WorkLeftRunning, refused.Headline());
        Assert.Equal(
            "Still running:" + Environment.NewLine
                + "  (the action of an earlier run)" + Environment.NewLine,
            refused.DiagnosticOutput);
    }

    [Fact]
    public async Task RunAsync_Should_RefuseNextRun_When_FailedRunsSiblingIsStillRunning()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await InMemoryTestHost.StartAsync(
            b => b
                .AddTestEventHandler<Reserved>(
                    async _ =>
                    {
                        entered.TrySetResult();
                        await release.Task;
                        finished.TrySetResult();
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

        // act
        Exception? failure;
        Exception? refusal;
        bool siblingWasRunning;
        try
        {
            failure = await Record.ExceptionAsync(
                () => host.RunAsync(
                    bus => bus.PublishAsync(new Reserved(3), ct),
                    s_options with { StopTimeout = TimeSpan.Zero },
                    ct));
            refusal = await Record.ExceptionAsync(
                () => host.RunAsync(_ => ValueTask.CompletedTask, s_options, ct));
            siblingWasRunning = entered.Task.IsCompleted && !finished.Task.IsCompleted;
        }
        finally
        {
            release.TrySetResult();
        }

        await session.WaitForCountAsync(
            m => m.Delivery == MessageDeliveryKind.Acknowledged,
            2,
            "both subscribers acknowledged",
            ct);

        // assert
        Assert.Equal(
            "declined",
            Assert.IsType<MessageTrackingException>(failure).InnerException?.Message);
        Assert.True(siblingWasRunning);
        var refused = refusal as MessageTrackingException;
        var slow = session.Snapshot().Timeline.First(
            m => m is { Stage: MessageStage.ConsumeStarted, ConsumerName: "slow" });
        Assert.Equal(WorkLeftRunning, refused?.Headline());
        Assert.Contains(
            $"  #{slow.Sequence} Reserved {slow.MessageId}: consumer slow still running",
            refused?.DiagnosticOutput.Split(Environment.NewLine) ?? []);
    }

    [Fact]
    public async Task RunAsync_Should_ReportFailure_When_ItReleasesMessageParkedByEarlierRun()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2027-01-01T00:00:00Z"));
        await using var host = await InMemoryTestHost.StartAsync(
            b =>
            {
                b.Services.AddSingleton<TimeProvider>(clock);
                b.AddResilience(p => p.On<InvalidOperationException>().Discard())
                    .AddTestEventHandler<Reserved>(
                        _ => throw new InvalidOperationException("late failure"),
                        "reader");
            },
            ct);
        var parking = await host.RunAsync(
            async bus => await bus.SchedulePublishAsync(
                new Reserved(4),
                clock.GetUtcNow().AddHours(1),
                ct),
            s_options,
            ct);
        await using var session = host.Tracker.BeginSession(s_deadline);

        // act
        var releasing = await host.RunAsync(
            async _ =>
            {
                clock.Advance(TimeSpan.FromHours(2));
                await session.WaitForDeliveryAsync(
                    MessageDeliveryKind.Acknowledged,
                    cancellationToken: ct);
            },
            s_options with { AllowFailures = true },
            ct);

        // assert
        Assert.Equal(typeof(Reserved), Assert.Single(parking.Scheduled).MessageType);
        Assert.Equal(["late failure"], session.Snapshot().Failed.Select(m => m.Error?.Message));
        Assert.Equal(["late failure"], releasing.Failed.Select(m => m.Error?.Message));
        Assert.Empty(releasing.Scheduled);
    }

    public sealed record Reserved(int Id);

    public sealed record LateNotice(int Id);
}
