using System.Collections.Concurrent;
using static Foam.Flow;
using static Foam.Resilience.Tests.Steps;

namespace Foam.Resilience.Tests;

public sealed class StepListenerTests
{
    private static readonly TimeSpan s_duration = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_Should_ReportTheStoppedStepAsCanceled_When_ATimeoutExpires(bool fromApplication)
    {
        // arrange
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new ManualTimeProvider();
        var listener = new Outcomes();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IStep<int> step = fromApplication ? new WaitForever(entered).Timeout(s_duration) : TimedWait(entered);
        var executor = new StepExecutor(new StepRuntime(listener));

        // act
        var run = executor.ExecuteAsync(Provide(step, (TimeProvider)clock), cancellationToken).AsTask();
        await entered.Task.WaitAsync(cancellationToken);
        clock.Advance(s_duration);
        var result = await run.WaitAsync(cancellationToken);

        // assert
        Assert.Equal(new TimedOut(s_duration), result.Error.Value);
        Assert.Equal(["canceled WaitForever", "failed Timeout TimedOut"], listener.Events);
    }

    private sealed class Outcomes : StepListener
    {
        private readonly ConcurrentQueue<string> _events = new();

        public string[] Events => [.. _events];

        public override bool CanHandle(StepInfo step) => step.Name is "WaitForever" or "Timeout";

        public override void StepError(StepInfo step, Failure failure)
            => _events.Enqueue($"failed {step.Name} {failure.Type.Name}");

        public override void StepError(StepInfo step, Exception exception)
            => _events.Enqueue($"threw {step.Name} {exception.GetType().Name}");

        public override void StepCanceled(StepInfo step) => _events.Enqueue($"canceled {step.Name}");
    }
}

[Step]
internal sealed partial record WaitForever(TaskCompletionSource Entered)
{
    private async Task<int> Execute(CancellationToken cancellationToken)
    {
        Entered.SetResult();
        await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, cancellationToken);
        return 0;
    }
}

[Step]
internal sealed partial record TimedWait(TaskCompletionSource Entered)
{
    private IStep<int> Execute() => WaitForever(Entered).Timeout(TimeSpan.FromSeconds(5));
}
