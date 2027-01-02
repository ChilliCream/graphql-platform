using static Foam.Flow;
using static Foam.Resilience.Schedule;

namespace Foam.Resilience.Tests;

public sealed class WhenAllRetryTests
{
    [Theory]
    [InlineData("synchronous")]
    [InlineData("asynchronous")]
    [InlineData("mixed")]
    public async Task RunAsync_Should_RetryEachBranch_When_EveryWhenAllBranchIsARetry(string leaves)
    {
        // arrange
        var first = new Attempts();
        var second = new Attempts();
        IStep<int> step = leaves switch
        {
            "synchronous" => new SumSynchronous(first, second),
            "asynchronous" => new SumAsynchronous(first, second),
            _ => new SumMixed(first, second)
        };

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(23, result.Value);
        Assert.Equal((2, 2), (first.Count, second.Count));
    }

    [Fact]
    public async Task RunAsync_Should_ReturnBothValues_When_TheRetriedBranchesAreNotMapped()
    {
        // arrange
        var first = new Attempts();
        var second = new Attempts();

        // act
        var result = await TestExecutor.ExecuteAsync(
            new PairSynchronous(first, second),
            cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal((2, 3), result.Value);
        Assert.Equal((2, 2), (first.Count, second.Count));
    }
}

public sealed class Attempts
{
    public int Count { get; set; }
}

public sealed record Unavailable;

[Step]
public partial record FailOnce(Attempts Attempts, int Value)
{
    private Result<int> Execute() => ++Attempts.Count == 1 ? Error(new Unavailable()) : Ok(Value);
}

[Step]
public partial record FailOnceLater(Attempts Attempts, int Value)
{
    private async Task<Result<int>> Execute()
    {
        await Task.Yield();
        return ++Attempts.Count == 1 ? Error(new Unavailable()) : Ok(Value);
    }
}

[Step]
public partial record SumSynchronous(Attempts First, Attempts Second)
{
    private IStep<int> Execute()
        => WhenAll(
                new FailOnce(First, 2).Retry(On<Unavailable>(Recurs(1))),
                new FailOnce(Second, 3).Retry(On<Unavailable>(Recurs(1))))
            .Map((a, b) => a * 10 + b);
}

[Step]
public partial record SumAsynchronous(Attempts First, Attempts Second)
{
    private IStep<int> Execute()
        => WhenAll(
                new FailOnceLater(First, 2).Retry(On<Unavailable>(Recurs(1))),
                new FailOnceLater(Second, 3).Retry(On<Unavailable>(Recurs(1))))
            .Map((a, b) => a * 10 + b);
}

[Step]
public partial record SumMixed(Attempts First, Attempts Second)
{
    private IStep<int> Execute()
        => WhenAll(
                new FailOnce(First, 2).Retry(On<Unavailable>(Recurs(1))),
                new FailOnceLater(Second, 3).Retry(On<Unavailable>(Recurs(1))))
            .Map((a, b) => a * 10 + b);
}

[Step]
public partial record PairSynchronous(Attempts First, Attempts Second)
{
    private IStep<(int, int)> Execute()
        => WhenAll(
            new FailOnce(First, 2).Retry(On<Unavailable>(Recurs(1))),
            new FailOnce(Second, 3).Retry(On<Unavailable>(Recurs(1))));
}
