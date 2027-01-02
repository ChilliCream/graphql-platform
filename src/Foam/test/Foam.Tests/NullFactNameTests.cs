using Foam.Testing;
using static Foam.Flow;

namespace Foam.Tests;

// The copy of a branch states its condition again. Here a name of the condition means something else in the copy.
// This project treats warnings as errors.
public sealed class NullFactNameTests
{
    [Theory]
    [InlineData(new[] { 1, 2 }, 212)]
    [InlineData(new[] { 2 }, 0)]
    public async Task Run_Should_ReadTheMember_When_AQueryVariableOfTheConditionHasItsName(int[] items, int expected)
        => await AssertValue(NullFactQueryMember.Plan, new(items), expected);

    [Theory]
    [InlineData(new[] { 1, 2 }, 212)]
    [InlineData(new int[0], 0)]
    public async Task Run_Should_ReadTheMember_When_AnOuterConditionDeclaresItsName(int[] items, int expected)
        => await AssertValue(NullFactOuterQueryMember.Plan, new(items), expected);

    [Theory]
    [InlineData(new[] { 1, 2 }, 3)]
    [InlineData(new[] { 1, 2 }, 1)]
    [InlineData(new int[0], 3)]
    public async Task Run_Should_ReadTheOuterVariable_When_AQueryOfTheConditionDeclaresItsName(int[] items, int number)
    {
        var expected =
            (from item in items where item is var number && number > 0 select item).Any() && number > 1 ? number : 0;

        await AssertValue(NullFactOuterVariable.Plan, new(items, number), expected);
    }

    [Theory]
    [InlineData(new[] { 1, 2 }, 3)]
    [InlineData(new[] { 1, 2 }, 1)]
    [InlineData(new int[0], 3)]
    public async Task Run_Should_ReadTheOuterVariable_When_AQueryOfAnOuterConditionDeclaresItsName(
        int[] items,
        int number)
    {
        var expected = (from item in items where item is var number && number > 0 select item).Any()
            ? number > 1 && items.Length > 0
                ? items.Length
                : 1
            : 0;

        await AssertValue(NullFactLaterOuterVariable.Plan, new(items, number), expected);
    }

    private static async Task AssertValue<TStep>(Plan<TStep, int> plan, TStep step, int expected)
        where TStep : IStep<int>
    {
        var compiled = await StepRuntime.Default.ExecuteAsync(plan, step, default);
        var walked = await StepRuntime.Default.ExecuteAsync(plan.WithoutCompiledMethods(), step, default);

        Assert.Equal(expected, compiled.Value);
        Assert.Equal(expected, walked.Value);
    }
}

public static partial class NullFactSteps
{
    [Step]
    public sealed partial record NullFactNumber(int Value)
    {
        private int Execute() => Value;
    }
}

[Step]
public sealed partial record NullFactQueryMember(int[] Items)
{
    private int Size => 1;

    private IStep<int> Execute()
        => (from item in Items join Size in new[] { Size } on item equals Size select Size).Any()
            ? NullFactSteps.NullFactNumber(21).Then(Size => Ok(Size * 10 + Items.Length))
            : Ok(0);
}

[Step]
public sealed partial record NullFactOuterQueryMember(int[] Items)
{
    private int Size => 1;

    private IStep<int> Execute()
        => (from Size in Items where Size > 0 select Size).Any()
            ? Size == 1 && Items.Length > 0
                ? NullFactSteps.NullFactNumber(21).Then(Size => Ok(Size * 10 + Items.Length))
                : Ok(1)
            : Ok(0);
}

[Step]
public sealed partial record NullFactOuterVariable(int[] Items, int Number)
{
    private IStep<int> Execute()
        => NullFactSteps
            .NullFactNumber(Number)
            .Then<int, int>(number =>
                (from item in Items where item is var number && number > 0 select item).Any() && number > 1
                    ? NullFactSteps.NullFactNumber(number)
                    : Ok(0)
            );
}

[Step]
public sealed partial record NullFactLaterOuterVariable(int[] Items, int Number)
{
    private IStep<int> Execute()
        => NullFactSteps
            .NullFactNumber(Number)
            .Then<int, int>(number =>
                (from item in Items where item is var number && number > 0 select item).Any()
                    ? number > 1 && Items.Length > 0
                        ? NullFactSteps.NullFactNumber(Items.Length)
                        : Ok(1)
                    : Ok(0)
            );
}
