using static Foam.Flow;

namespace Foam.Resilience.Tests;

public sealed class ParallelForEachTimeoutTests
{
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan s_duration = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_ReturnTimedOut_When_TheTimeoutIsAroundTheLoopOrInItsBody(bool insideBody)
    {
        // arrange
        var clock = new ManualTimeProvider();
        var entered = new[] { Gate(), Gate() };
        var blocked = Gate();
        Func<int, IStep<int>> body = item => new Item(entered[item], blocked.Task);
        var loop = insideBody
            ? ParallelForEach([0, 1], item => body(item).Timeout(s_duration), 2)
            : ParallelForEach([0, 1], body, 2).Timeout(s_duration);
        var run = TestExecutor
            .ExecuteAsync(Provide(loop, (TimeProvider)clock), cancellationToken: TestContext.Current.CancellationToken)
            .AsTask();
        await entered[0].Task.WaitAsync(s_limit, TestContext.Current.CancellationToken);
        await entered[1].Task.WaitAsync(s_limit, TestContext.Current.CancellationToken);

        // act
        clock.Advance(s_duration);
        var result = await run.WaitAsync(s_limit, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(new TimedOut(s_duration), result.Error.Value);
    }

    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed record Item(TaskCompletionSource Entered, Task Blocked) : IStep<int>
    {
        private static readonly Plan<Item, int> s_plan = new(
            PlanNode.LeafAsync<Item, int>(static (ref step, context) => step.Execute(context), CallContract.Empty, []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private async ValueTask<Result<int>> Execute(StepContext context)
        {
            Entered.SetResult();
            await Blocked.WaitAsync(context.CancellationToken);
            return Ok(1);
        }
    }
}
