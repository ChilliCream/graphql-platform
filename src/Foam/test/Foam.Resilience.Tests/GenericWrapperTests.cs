using static Foam.Flow;
using static Foam.Resilience.Schedule;

namespace Foam.Resilience.Tests;

public sealed class GenericWrapperTests
{
    [Fact]
    public async Task RunAsync_Should_ReturnTheValue_When_AGenericWrapperReceivesARetry()
    {
        // arrange
        var step = new BoxRetried();

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(5, result.Value);
    }

    [Fact]
    public async Task RunAsync_Should_ReturnTheValue_When_AGenericWrapperReceivesATimeout()
    {
        // arrange
        var step = new BoxTimed();

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(5, result.Value);
    }

    [Fact]
    public async Task RunAsync_Should_RetryTheWrapper_When_AGenericWrapperOfARetryIsRetried()
    {
        // arrange
        var attempts = new AttemptCounter();
        var step = new RetryBoxRetried(attempts);

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(4, result.Value);
        Assert.Equal(4, attempts.Count);
    }

    [Fact]
    public async Task RunAsync_Should_ReturnTheValue_When_AGenericWrapperOfATimeoutHasATimeout()
    {
        // arrange
        var step = new TimeBoxTimed();

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(5, result.Value);
    }
}

public sealed class AttemptCounter
{
    public int Count { get; set; }
}

[Step]
public partial record LaterValue(int Value)
{
    private async Task<Result<int>> Execute()
    {
        await Task.Yield();
        return Value > 0 ? Ok(Value) : Error(new Unavailable());
    }
}

[Step]
public partial record Boxed<T>(IStep<T> Child)
{
    private IStep<T> Execute() => Child.Map(value => (value, 1)).Map(pair => pair.value);
}

[Step]
public partial record BoxRetried
{
    private IStep<int> Execute()
        => new Boxed<int>(new LaterValue(2).Retry(On<Unavailable>(Recurs(1)))).Map(value => value + 3);
}

[Step]
public partial record BoxTimed
{
    private IStep<int> Execute()
        => new Boxed<int>(new LaterValue(2).Timeout(TimeSpan.FromMinutes(1))).Map(value => value + 3);
}

[Step]
public partial record SucceedAtFourthAttempt(AttemptCounter Attempts)
{
    private async Task<Result<int>> Execute()
    {
        await Task.Yield();
        Attempts.Count++;
        return Attempts.Count == 4 ? Ok(Attempts.Count) : Error(new Unavailable());
    }
}

[Step]
public partial record RetryBoxRetried(AttemptCounter Attempts)
{
    private IStep<int> Execute()
        => new Boxed<int>(new SucceedAtFourthAttempt(Attempts).Retry(On<Unavailable>(Recurs(1)))).Retry(
            On<Unavailable>(Recurs(1)));
}

[Step]
public partial record TimeBoxTimed
{
    private IStep<int> Execute()
        => new Boxed<int>(new LaterValue(5).Timeout(TimeSpan.FromMinutes(1))).Timeout(TimeSpan.FromMinutes(1));
}
