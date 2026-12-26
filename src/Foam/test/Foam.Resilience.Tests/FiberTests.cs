using static Foam.Flow;
using static Foam.Resilience.Schedule;

namespace Foam.Resilience.Tests;

public class FiberTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retry_Should_ReturnTheThirdResult_When_TheChildRetries(bool useExecutor)
    {
        // arrange
        var read = new Read();
        IStep<int> work = read.Retry(On<Busy>(Recurs(2)));

        // act
        var cancellationToken = TestContext.Current.CancellationToken;
        var result = useExecutor
            ? await new StepExecutor().ExecuteAsync(work, cancellationToken)
            : await work.RunAsync(StepRuntime.Default.CreateContext(cancellationToken: cancellationToken));

        // assert
        Assert.Same(Retry<int, Busy>.Plan, work.Plan);
        Assert.Equal(3, result.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Timeout_Should_RetryTheChild_When_ItEnclosesRetry(bool useExecutor)
    {
        // arrange
        IStep<int> work = new Read().Retry(On<Busy>(Recurs(2))).Timeout(TimeSpan.FromMinutes(1));

        // act
        var cancellationToken = TestContext.Current.CancellationToken;
        var result = useExecutor
            ? await new StepExecutor().ExecuteAsync(work, cancellationToken)
            : await work.RunAsync(StepRuntime.Default.CreateContext(cancellationToken: cancellationToken));

        // assert
        Assert.Same(Timeout<int>.Plan, work.Plan);
        Assert.Equal(3, result.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_Should_RespectTheTransactionBoundary_When_RetryWrapsTheTransactionOrItsWork(
        bool retryCommit)
    {
        // arrange
        var calls = new List<string>();
        var attempts = 0;
        var work = new ActionStep<int>(context =>
        {
            var lease = context.GetScoped<int>();
            calls.Add($"write {lease}");
            return Ok(lease);
        });
        IStep<int> plan = retryCommit
            ? Transaction(work).Retry(On<Busy>(Recurs(1)))
            : Transaction(work.Retry(On<Busy>(Recurs(1))));
        string[] expectedCalls = retryCommit
            ? ["begin", "write 1", "commit 1", "release 1", "begin", "write 2", "commit 2", "release 2"]
            : ["begin", "write 1", "commit 1", "release 1"];

        // act
        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(retryCommit, result.IsOk);
        Assert.Equal(
            (retryCommit ? 2 : (int?)null, retryCommit ? null : typeof(Busy)),
            result.IsOk ? (result.Value, null) : (null, result.Error.Value.GetType()));
        Assert.Equal(expectedCalls, calls);

        IStep<int> Transaction(IStep<int> next)
            => Using(
                new ActionStep<int>(_ =>
                {
                    calls.Add("begin");
                    return Ok(++attempts);
                }),
                lease =>
                    Provide(next, lease)
                        .Do(
                            new ActionStep<Unit>(_ =>
                            {
                                calls.Add($"commit {lease}");
                                return lease == 1 ? Error(new Busy()) : Ok();
                            })),
                lease => new ActionStep<Unit>(_ =>
                {
                    calls.Add($"release {lease}");
                    return Ok();
                }));
    }

    private sealed class ActionStep<T>(Func<StepContext, Result<T>> run) : IStep<T>
    {
        private static readonly Plan<ActionStep<T>, T> s_plan = new(
            PlanNode.LeafAsync<ActionStep<T>, T>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<T> IStep<T>.Plan => s_plan;

        private ValueTask<Result<T>> Execute(StepContext context) => new(run(context));
    }

    private sealed record Busy;

    private sealed class Read : IStep<int>
    {
        private static readonly Plan<Read, int> s_plan = new(
            PlanNode.LeafAsync<Read, int>(static (ref step, context) => step.Execute(context), CallContract.Empty, []));

        private int _calls;

        IPlan<int> IStep<int>.Plan => s_plan;

        private ValueTask<Result<int>> Execute(StepContext context)
            => new(++_calls < 3 ? Error(new Busy()) : Ok(_calls));
    }
}
