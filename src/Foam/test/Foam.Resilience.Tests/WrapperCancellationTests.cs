using Foam.Testing;
using static Foam.Flow;
using static Foam.Resilience.Schedule;
using static Foam.Resilience.Tests.Steps;

namespace Foam.Resilience.Tests;

public sealed class WrapperCancellationTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(-1)]
    public async Task RunAsync_Should_MatchTheWalk_When_AWrapperChildIsCanceled(int cancelAfter)
    {
        // arrange
        using var compiled = new WrapperCancellationProbe(cancelAfter);
        using var walked = new WrapperCancellationProbe(cancelAfter);
        var runs = new Queue<WrapperCancellationProbe>([compiled, walked]);

        // act
        var report = await PlanParity.CompareAsync(SweptRetry.Plan,
            () => runs.Dequeue().Observe(static p => new SweptRetry(p), "caller"));

        // assert
        Assert.True(report.HasCompiledRoot);
        report.EnsureEquivalent();
        if (cancelAfter == -1)
        {
            Assert.Equal(["build", "attempt", "resume:True"], compiled.Events);
            Assert.Equal(TaskStatus.Canceled, compiled.Task!.Status);
        }
    }

    [Theory]
    [InlineData("before")]
    [InlineData("caller")]
    [InlineData("timer")]
    public async Task RunAsync_Should_MatchTheWalk_When_TimeoutOrCallerCancels(string trigger)
    {
        // arrange
        using var compiled = new WrapperCancellationProbe(trigger == "before" ? 0 : -1);
        using var walked = new WrapperCancellationProbe(trigger == "before" ? 0 : -1);
        var runs = new Queue<WrapperCancellationProbe>([compiled, walked]);

        // act
        var report = await PlanParity.CompareAsync(SweptTimeout.Plan,
            () => runs.Dequeue().Observe(static p => new SweptTimeout(p), trigger));

        // assert
        Assert.True(report.HasCompiledRoot);
        report.EnsureEquivalent();
        if (trigger == "before")
        {
            Assert.Empty(compiled.Events);
            Assert.Equal(0, compiled.Clock.TimerCount);
        }
        else
        {
            Assert.Equal(["build", "attempt", "resume:True"], compiled.Events);
            Assert.Equal(1, compiled.Clock.TimerCount);
            Assert.Equal(0, compiled.Clock.PendingTimerCount);
        }
        if (trigger == "timer")
        {
            Assert.Equal(new TimedOut(WrapperCancellationProbe.Duration), (await compiled.Task!).Error.Value);
            Assert.False(compiled.CallerCanceled);
        }
        else
        {
            Assert.Equal(TaskStatus.Canceled, compiled.Task!.Status);
        }
    }
}

[Step]
internal sealed partial record SweptRetry(WrapperCancellationProbe Probe)
{
    private IStep<int> Execute() => GatedWrapperChild(Probe, Probe.Build()).Retry(On<VisibleChildBusy>(Recurs(1)));
}

[Step]
internal sealed partial record SweptTimeout(WrapperCancellationProbe Probe)
{
    private IStep<int> Execute()
        => Provide(
            GatedWrapperChild(Probe, Probe.Build()).Timeout(WrapperCancellationProbe.Duration),
            (TimeProvider)Probe.Clock);
}

[Step]
internal sealed partial record GatedWrapperChild(WrapperCancellationProbe Probe, int Marker)
{
    private async ValueTask<Result<int>> Execute(CancellationToken cancellationToken)
    {
        await Probe.Attempt(cancellationToken).ConfigureAwait(false);
        return Error(new VisibleChildBusy());
    }
}

internal sealed class WrapperCancellationProbe(int cancelAfter) : IDisposable
{
    internal static readonly TimeSpan Duration = TimeSpan.FromSeconds(5);
    private readonly CancellationTokenSource _caller = new();
    private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _entered;

    public ManualTimeProvider Clock { get; } = new();
    public List<string> Events { get; } = [];
    public Task<Result<int>>? Task { get; private set; }
    public bool CallerCanceled => _caller.IsCancellationRequested;

    public int Build()
    {
        Record("build");
        return 0;
    }

    public async ValueTask Attempt(CancellationToken token)
    {
        Record("attempt");
        if (cancelAfter == -1)
        {
            _entered = true;
            await _gate.Task.ConfigureAwait(false);
            Record($"resume:{token.IsCancellationRequested}");
            token.ThrowIfCancellationRequested();
        }
    }

    public PlanExecutionProbe<T> Observe<T>(Func<WrapperCancellationProbe, T> create, string trigger)
    {
        if (cancelAfter == 0)
        {
            _caller.Cancel();
        }
        return new(create(this), StepRuntime.Default.CreateContext(cancellationToken: _caller.Token))
        {
            EventSnapshot = () => Events,
            CompareCompletionAtReturn = cancelAfter == -1,
            ExceptionIdentity = error => error is OperationCanceledException ? "cancellation" : null,
            TaskDriver = task =>
            {
                Task = (Task<Result<int>>)task;
                if (cancelAfter == -1)
                {
                    Assert.True(_entered);
                    Assert.False(task.IsCompleted);
                    if (trigger == "timer")
                    {
                        Clock.Advance(Duration);
                    }
                    else
                    {
                        _caller.Cancel();
                    }
                    _gate.SetResult();
                }
            }
        };
    }

    private void Record(string name)
    {
        Events.Add(name);
        if (Events.Count == cancelAfter)
        {
            _caller.Cancel();
        }
    }

    public void Dispose() => _caller.Dispose();
}
