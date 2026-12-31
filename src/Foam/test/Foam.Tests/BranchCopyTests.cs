using Foam.Testing;
using static Foam.Flow;
using ExpectedNames = Foam.Tests.BranchNames;

namespace Foam.Tests;

// The copy of a branch reads the authored names. This project treats warnings as errors.
public sealed class BranchCopyTests
{
    [Theory]
    [InlineData("four", 214)]
    [InlineData("other", 0)]
    [InlineData(null, 0)]
    public async Task Run_Should_TestTheConstant_When_AVariableOfTheBranchHasTheNameOfItsType(
        string? text,
        int expected)
        => await AssertValue(BranchTypeConstant.Plan, new(text), expected);

    [Theory]
    [InlineData("four", 214)]
    [InlineData("other", 0)]
    public async Task Run_Should_TestTheConstant_When_AVariableOfTheBranchHasItsName(string text, int expected)
        => await AssertValue(BranchConstant.Plan, new(text), expected);

    [Theory]
    [InlineData("four")]
    [InlineData("other")]
    [InlineData(null)]
    public async Task Run_Should_TestTheConstant_When_ALocalOfTheBranchHasItsName(string? text)
    {
        var length = text is ExpectedNames.First ? 21 * 3 + text.Length : 0;
        var lengths = text is BranchNames.First ? 21 + "local".Length + text.Length : 0;

        await AssertValue(BranchBlockLocal.Plan, new(text), length);
        await AssertValue(BranchExpressionLocal.Plan, new(text, "local"), lengths);
    }

    [Theory]
    [InlineData("four", 4)]
    [InlineData(null, -1)]
    public async Task Run_Should_TakeTheOtherBranch_When_AConstantConditionExcludesOne(string? text, int expected)
        => await AssertValue(BranchThatNeverRuns.Plan, new(text), expected);

    [Theory]
    [InlineData("four", 6)]
    [InlineData(null, 0)]
    public async Task Run_Should_GiveTheName_When_TheBranchOnlyNamesAVariable(string? text, int expected)
        => await AssertValue(BranchThatNamesAVariable.Plan, new(text!), expected);

    private static async Task AssertValue<TStep>(Plan<TStep, int> plan, TStep step, int expected)
        where TStep : IStep<int>
    {
        var compiled = await StepRuntime.Default.ExecuteAsync(plan, step, default);
        var walked = await StepRuntime.Default.ExecuteAsync(plan.WithoutCompiledMethods(), step, default);

        Assert.Equal(expected, compiled.Value);
        Assert.Equal(expected, walked.Value);
    }
}

public static partial class BranchSteps
{
    [Step]
    public sealed partial record BranchLength(string Text)
    {
        private int Execute() => Text.Length;
    }
}

[Step]
public sealed partial record BranchTypeConstant(string? Text)
{
    private const string Expected = "four";

    private IStep<int> Execute()
        => Text is BranchTypeConstant.Expected
            ? NullFactSteps
                .NullFactNumber(21)
                .Then(BranchTypeConstant =>
                    BranchSteps.BranchLength(Text).Map(length => BranchTypeConstant * 10 + length)
                )
            : Ok(0);
}

[Step]
public sealed partial record BranchConstant(string? Text)
{
    private const string Expected = "four";

    private IStep<int> Execute()
        => Text is Expected
            ? NullFactSteps
                .NullFactNumber(21)
                .Then(Expected => BranchSteps.BranchLength(Text).Map(length => Expected * 10 + length))
            : Ok(0);
}

public static class BranchNames
{
    public const string First = "four";
}

[Step]
public sealed partial record BranchBlockLocal(string? Text)
{
    private IStep<int> Execute()
        => Text is ExpectedNames.First
            ? NullFactSteps
                .NullFactNumber(21)
                .Map(number =>
                {
                    var ExpectedNames = 3;
                    return number * ExpectedNames + Text.Length;
                })
            : Ok(0);
}

[Step]
public sealed partial record BranchExpressionLocal(string? Text, object Other)
{
    private IStep<int> Execute()
        => Text is BranchNames.First
            ? NullFactSteps
                .NullFactNumber(21)
                .Map(number => number + (Other is string BranchNames ? BranchNames.Length : 0) + Text.Length)
            : Ok(0);
}

[Step]
public sealed partial record BranchThatNeverRuns(string? Text)
{
    private const bool UsesNumber = false;

    private IStep<int> Execute()
        => Text is { } value
            ? UsesNumber
                ? BranchSteps.BranchLength(value).Then(length => NullFactSteps.NullFactNumber(length + value.Length))
                : BranchSteps.BranchLength(Text)
            : UsesNumber
                ? BranchSteps.BranchLength(Text)
                : Ok(-1);
}

#nullable disable
[Step]
public sealed partial record BranchThatNamesAVariable(string Text)
{
    private IStep<int> Execute() => Text is { } length ? BranchSteps.BranchLength(nameof(length)) : Ok(0);
}
