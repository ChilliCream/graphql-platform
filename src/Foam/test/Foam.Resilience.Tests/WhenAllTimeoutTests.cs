using static Foam.Flow;

namespace Foam.Resilience.Tests;

public sealed class WhenAllTimeoutTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TimeoutReturnsItsFailureWhetherOutsideTheGroupOrInOneBranch(bool insideBranch)
    {
        var clock = new ManualTimeProvider();
        var duration = TimeSpan.FromSeconds(5);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var siblingEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = new Branch(entered, blocked.Task);
        var sibling = new Branch(siblingEntered, blocked.Task);
        var group = insideBranch ? WhenAll(slow.Timeout(duration), sibling) : WhenAll(slow, sibling).Timeout(duration);
        var run = TestExecutor
            .ExecuteAsync(Provide(group, (TimeProvider)clock), cancellationToken: TestContext.Current.CancellationToken)
            .AsTask();
        var limit = TimeSpan.FromSeconds(10);
        await entered.Task.WaitAsync(limit, TestContext.Current.CancellationToken);
        await siblingEntered.Task.WaitAsync(limit, TestContext.Current.CancellationToken);

        clock.Advance(duration);

        Assert.Equal(
            new TimedOut(duration),
            (await run.WaitAsync(limit, TestContext.Current.CancellationToken)).Error.Value);
    }

    private sealed record Branch(TaskCompletionSource Entered, Task Blocked) : IStep<int>
    {
        private static readonly Plan<Branch, int> s_plan = new(
            PlanNode.LeafAsync<Branch, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private async ValueTask<Result<int>> Execute(StepContext context)
        {
            Entered.SetResult();
            await Blocked.WaitAsync(context.CancellationToken);
            return Ok(1);
        }
    }
}
