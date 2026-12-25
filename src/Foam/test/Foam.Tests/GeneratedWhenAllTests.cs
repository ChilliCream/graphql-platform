using Foam.Testing;
using static Foam.Flow;

namespace Foam.Tests;

public sealed class GeneratedWhenAllTests
{
    [Fact]
    public async Task RunAsync_Should_KeepTupleOrder_When_BranchesHaveDifferentTypes()
    {
        await AssertParity(new GeneratedWhenAllPair(), GeneratedWhenAllPair.Plan, (7, "right"));
    }

    [Fact]
    public async Task RunAsync_Should_UnpackTupleInMapAndDo_When_ThreeBranchesReturn()
    {
        await AssertParity(new GeneratedWhenAllTriple(), GeneratedWhenAllTriple.Plan, "7:right:False");
    }

    [Fact]
    public async Task RunAsync_Should_UnpackTupleInThen_When_FourBranchesReturn()
    {
        await AssertParity(new GeneratedWhenAllQuad(), GeneratedWhenAllQuad.Plan, (7, "right", false, 4L));
    }

    [Fact]
    public async Task RunAsync_Should_CaptureOuterSlots_When_TheContinuationStartsAnotherGroup()
    {
        await AssertParity(new GeneratedWhenAllNested(3), GeneratedWhenAllNested.Plan, 22);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(3, 13)]
    public async Task RunAsync_Should_KeepForEachAndRecursiveLinks_When_BranchesShareTheLoopSlot(
        int depth,
        int expected)
    {
        var plan = GeneratedWhenAllRecursive.Plan;
        Assert.Contains("ForEach", plan.ToText());
        Assert.Contains("(recursive link)", plan.ToText());
        await AssertParity(new GeneratedWhenAllRecursive(depth), plan, expected);
    }

    private static async Task AssertParity<TStep, TValue>(TStep request, Plan<TStep, TValue> plan, TValue expected)
        where TStep : IStep<TValue>
    {
        var walk = plan.WithoutCompiledMethods();
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.False(walk.Root.HasCompiledMethod);
        Assert.Equal(expected, (await StepRuntime.Default.ExecuteAsync(plan, request, default)).Value);
        Assert.Equal(expected, (await StepRuntime.Default.ExecuteAsync(walk, request, default)).Value);
    }
}

[Step]
public partial record GeneratedWhenAllPair
{
    private IStep<(int, string)> Execute() => WhenAll(second: Ok("right"), first: Ok(7));
}

[Step]
public partial record GeneratedWhenAllTriple
{
    private IStep<string> Execute()
        => WhenAll(Ok(7), Ok("right"), Ok(false))
            .Do((number, text, flag) => Ok())
            .Map((number, text, flag) => $"{number}:{text}:{flag}");
}

[Step]
public partial record GeneratedWhenAllQuad
{
    private IStep<(int, string, bool, long)> Execute()
        => WhenAll(Ok(7), Ok("right"), Ok(false), Ok(4L))
            .Then((int number, string text, bool flag, long other) => Ok((number, text, flag, other)));
}

[Step]
public partial record GeneratedWhenAllNested(int Offset)
{
    private IStep<int> Execute()
        => Ok(Offset)
            .Then(offset =>
                WhenAll(Ok(2), WhenAll(Ok(offset), Ok(5)).Map((a, b) => a + b))
                    .Then(
                        (left, right) =>
                            WhenAll(Ok(left + offset), Ok(right + left), Ok(7)).Map((a, b, c) => a + b + c))
            );
}

[Step]
public sealed partial record GeneratedWhenAllRecursive(int Depth)
{
    private IStep<int> Execute()
        => Depth == 0
            ? Ok(1)
            : ForEach(new[] { Depth - 1 }, depth => WhenAll(Steps.GeneratedWhenAllRecursive(depth), Ok(depth + 3)))
                .Map(results => results.Sum(pair => pair.Item1 + pair.Item2));
}
