using static Foam.Flow;

namespace Foam.Tests;

public sealed class CompiledStructAllocationTests
{
    [Fact]
    public void RunAsync_Should_NotBoxTheLeaf_When_AReadonlyStepIsHoisted()
    {
        // arrange
        var request = new HoistedStructStep();
        Assert.True(HoistedStructStep.Plan.Root.HasCompiledMethod);

        // act
        var bytes = Measure(() => request.RunAsync(default));

        // assert
        Assert.Equal(0, bytes);
    }

    [Fact]
    public void RunAsync_Should_NotBoxTheLeaf_When_FinallyCapturesAReadonlyStep()
    {
        // arrange
        var request = new CapturedStructStep();
        Assert.True(CapturedStructStep.Plan.Root.HasCompiledMethod);

        // act
        var bytes = Measure(() => request.RunAsync(default));

        // assert
        Assert.Equal(0, bytes);
    }

    private static long Measure(Func<ValueTask<Result<int>>> run)
        => Allocations.MeasureSmallestRound(
            () =>
            {
                var pending = run();
                return pending.IsCompletedSuccessfully && pending.Result.Value == 42;
            },
            iterations: 4096);
}

internal static partial class AllocationSteps
{
    [Step]
    internal readonly partial record struct ReadAllocationValue(int Value)
    {
        private ValueTask<int> Execute() => ValueTask.FromResult(Value);
    }
}

[Step]
internal sealed partial record HoistedStructStep
{
    private IStep<int> Execute() => AllocationSteps.ReadAllocationValue(42).Then(static value => Ok(value));
}

[Step]
internal sealed partial record CapturedStructStep
{
    private IStep<int> Execute() => AllocationSteps.ReadAllocationValue(42).Finally(Ok());
}
