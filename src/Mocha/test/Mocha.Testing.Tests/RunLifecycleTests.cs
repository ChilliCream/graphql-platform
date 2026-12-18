using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.TestHelpers;
using Xunit.Sdk;

namespace Mocha.Testing.Tests;

public sealed class RunLifecycleTests
{
    private static readonly TimeSpan s_deadline = TimeSpan.FromMinutes(1);
    private static readonly TestRunOptions s_options = new() { Timeout = s_deadline };

    [Fact]
    [Trait("KnownDefect", "B1")]
    public async Task RunAsync_Should_FailNextRunOnHost_When_BackgroundWorkPublishedBetweenRuns()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var jobs = Channel.CreateUnbounded<int>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = await InMemoryTestHost.StartAsync(
            b => b.AddEventHandler<Reserved>((m, c) => jobs.Writer.WriteAsync(m.Id, c).AsTask())
                .AddEventHandler<LateNotice>(_ => { }),
            ct);
        await using var cleanup = host.DisposeIgnoringUnobservedWork();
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

        // assert
        first.ShouldNotHavePublished<LateNotice>();
        Assert.Equal(
            [new LateNotice(1)],
            session.Snapshot().Published<LateNotice>().Select(m => m.Message));
        await KnownDefect.ExpectAsync<XunitException>(
            "B1",
            () =>
            {
                Assert.NotNull(next);
                return Task.CompletedTask;
            });
    }

    [Fact]
    [Trait("KnownDefect", "B2")]
    public async Task DisposeAsync_Should_KeepTheTestsOwnFailure_When_HostHasUnobservedWork()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var host = await InMemoryTestHost.StartAsync(
            b => b.AddEventHandler<Reserved>(_ => { }),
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
        await KnownDefect.ExpectAsync<XunitException>(
            "B2",
            () =>
            {
                Assert.Same(failure, observed);
                return Task.CompletedTask;
            });
    }

    [Fact]
    [Trait("KnownDefect", "B10")]
    public async Task RunAsync_Should_RefuseNextRun_When_CancelledRunsActionIsStillRunning()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddEventHandler<Reserved>(_ => { }),
            ct);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var first = host.RunAsync(
            async _ =>
            {
                entered.SetResult();
                await release.Task;
                finished.SetResult();
            },
            s_options,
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
        Assert.NotNull(cancelled);
        Assert.True(actionWasRunning);
        await KnownDefect.ExpectAsync<XunitException>(
            "B10",
            () =>
            {
                Assert.NotNull(refusal);
                return Task.CompletedTask;
            });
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
                .AddEventHandler<Reserved>(
                    async _ =>
                    {
                        entered.TrySetResult();
                        await release.Task;
                        finished.TrySetResult();
                    },
                    "slow")
                .AddEventHandler<Reserved>(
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
                () => host.RunAsync(bus => bus.PublishAsync(new Reserved(3), ct), s_options, ct));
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
        Assert.Equal(
            "A run cannot start while work that an earlier run left running is still running. "
                + "Let that work finish, or start from a new tracker.",
            refused?.Headline());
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
                    .AddEventHandler<Reserved>(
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
