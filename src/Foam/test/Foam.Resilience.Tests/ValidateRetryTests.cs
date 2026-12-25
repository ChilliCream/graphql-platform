using static Foam.Flow;
using static Foam.Resilience.Schedule;
using static Foam.Resilience.Tests.Steps;

namespace Foam.Resilience.Tests;

public sealed class ValidateRetryTests
{
    [Theory]
    [InlineData("synchronous")]
    [InlineData("asynchronous")]
    [InlineData("mixed")]
    public async Task RunAsync_Should_RetryEachBranch_When_EveryValidateBranchIsARetry(string leaves)
    {
        // arrange
        var first = new Attempts();
        var second = new Attempts();
        IStep<int> step = leaves switch
        {
            "synchronous" => ValidateSynchronous(first, second),
            "asynchronous" => ValidateAsynchronous(first, second),
            _ => ValidateMixed(first, second)
        };

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(23, result.Value);
        Assert.Equal((2, 2), (first.Count, second.Count));
    }

    [Fact]
    public async Task RunAsync_Should_ReturnBothValues_When_TheValidatedRetriesAreNotMapped()
    {
        // arrange
        var first = new Attempts();
        var second = new Attempts();

        // act
        var result = await TestExecutor.ExecuteAsync(
            ValidatePair(first, second),
            cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal((2, 3), result.Value);
        Assert.Equal((2, 2), (first.Count, second.Count));
    }

    [Fact]
    public async Task RunAsync_Should_ReturnValidationFailed_When_TheRetriedBranchesKeepFailing()
    {
        // arrange
        var first = new Attempts();
        var second = new Attempts();

        // act
        var result = await TestExecutor.ExecuteAsync(
            ValidateRefused(first, second),
            cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(new ValidationFailed([new Unavailable(), new Unavailable()]), result.Error.Value);
        Assert.Equal((2, 2), (first.Count, second.Count));
    }
}

[Step]
public partial record FailAlways(Attempts Attempts)
{
    private Result<int> Execute()
    {
        Attempts.Count++;
        return Error(new Unavailable());
    }
}

[Step]
public partial record ValidateSynchronous(Attempts First, Attempts Second)
{
    private IStep<int> Execute()
        => Validate(
                FailOnce(First, 2).Retry(On<Unavailable>(Recurs(1))),
                FailOnce(Second, 3).Retry(On<Unavailable>(Recurs(1))))
            .Map((a, b) => a * 10 + b);
}

[Step]
public partial record ValidateAsynchronous(Attempts First, Attempts Second)
{
    private IStep<int> Execute()
        => Validate(
                FailOnceLater(First, 2).Retry(On<Unavailable>(Recurs(1))),
                FailOnceLater(Second, 3).Retry(On<Unavailable>(Recurs(1))))
            .Map((a, b) => a * 10 + b);
}

[Step]
public partial record ValidateMixed(Attempts First, Attempts Second)
{
    private IStep<int> Execute()
        => Validate(
                FailOnce(First, 2).Retry(On<Unavailable>(Recurs(1))),
                FailOnceLater(Second, 3).Retry(On<Unavailable>(Recurs(1))))
            .Map((a, b) => a * 10 + b);
}

[Step]
public partial record ValidatePair(Attempts First, Attempts Second)
{
    private IStep<(int, int)> Execute()
        => Validate(
            FailOnce(First, 2).Retry(On<Unavailable>(Recurs(1))),
            FailOnce(Second, 3).Retry(On<Unavailable>(Recurs(1))));
}

[Step]
public partial record ValidateRefused(Attempts First, Attempts Second)
{
    private IStep<int> Execute()
        => Validate(
                FailAlways(First).Retry(On<Unavailable>(Recurs(1))),
                FailAlways(Second).Retry(On<Unavailable>(Recurs(1))))
            .Map((a, b) => a * 10 + b);
}
