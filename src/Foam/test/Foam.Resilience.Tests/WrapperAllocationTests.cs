#if !DEBUG
using Foam.Tests;
#endif
using static Foam.Flow;
using static Foam.Resilience.Tests.Steps;

namespace Foam.Resilience.Tests;

public sealed class WrapperAllocationTests
{
    // The figures are those of an optimized build.
#if !DEBUG
    private const int Iterations = 1024;

    [Fact]
    public void RunAsync_Should_NotBoxTheRetry_When_ItIsACompiledChild()
    {
        // arrange
        var request = new CompiledRetryChild();
        Assert.True(CompiledRetryChild.Plan.Root.HasCompiledMethod);

        // act
        var bytes = Measure(() => request.RunAsync(default));

        // assert
        Assert.Equal(80 * Iterations, bytes);
    }

    [Fact]
    public void RunAsync_Should_NotBoxTheTimeout_When_ItIsACompiledChild()
    {
        // arrange
        var request = new CompiledTimeoutChild();
        Assert.True(CompiledTimeoutChild.Plan.Root.HasCompiledMethod);

        // act
        var bytes = Measure(() => request.RunAsync(default));

        // assert
        Assert.Equal(600 * Iterations, bytes);
    }

    [Fact]
    public void CallAsync_Should_NotBoxTheRetry_When_CalledOnTheStruct()
    {
        // arrange
        var retry = (Retry<int, string>)ReadWrappedValue(1).Retry(Schedule.On<string>(Schedule.Recurs(1)));

        // act
        var bytes = Measure(() =>
            default(StepContext).CallAsync<int, Retry<int, string>>(retry, typeof(WrapperAllocationTests), 1)
        );

        // assert
        Assert.Equal(0, bytes);
    }

    [Fact]
    public void CallAsync_Should_NotBoxTheTimeout_When_CalledOnTheStruct()
    {
        // arrange
        var timeout = (Timeout<int>)ReadWrappedValue(1).Timeout(TimeSpan.FromMinutes(1));

        // act
        var bytes = Measure(() =>
            default(StepContext).CallAsync<int, Timeout<int>>(timeout, typeof(WrapperAllocationTests), 1)
        );

        // assert
        Assert.Equal(544 * Iterations, bytes);
    }

    private static long Measure(Func<ValueTask<Result<int>>> run)
        => Allocations.MeasureSmallestRound(
            () =>
            {
                var pending = run();
                return pending.IsCompletedSuccessfully && pending.Result.IsOk;
            },
            Iterations);
#endif
}

[Step]
internal sealed partial record ReadWrappedValue(int Value)
{
    private Result<int> Execute() => Value < 0 ? Error("The value is negative.") : Ok(Value);
}

[Step]
internal sealed partial record CompiledRetryChild
{
    private IStep<int> Execute()
        => ReadWrappedValue(1).Retry(Schedule.On<string>(Schedule.Recurs(1))).Map(static value => value + 1);
}

[Step]
internal sealed partial record CompiledTimeoutChild
{
    private IStep<int> Execute() => ReadWrappedValue(1).Timeout(TimeSpan.FromMinutes(1)).Map(static value => value + 1);
}
