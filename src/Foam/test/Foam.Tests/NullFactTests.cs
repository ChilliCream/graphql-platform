using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Foam.Testing;
using static Foam.Flow;
using static Foam.Tests.NullFactsExtensions;

namespace Foam.Tests;

// This project treats warnings as errors, so these compositions also show that
// a branch copy sees the null check of its condition.
public sealed class NullFactTests
{
    [Theory]
    [InlineData(NullCheck.IsNull, null, 0)]
    [InlineData(NullCheck.IsNull, "four", 4)]
    [InlineData(NullCheck.IsNotNull, null, 0)]
    [InlineData(NullCheck.IsNotNull, "four", 4)]
    [InlineData(NullCheck.Equal, null, 0)]
    [InlineData(NullCheck.Equal, "four", 4)]
    [InlineData(NullCheck.NotEqual, null, 0)]
    [InlineData(NullCheck.NotEqual, "four", 4)]
    [InlineData(NullCheck.Pattern, null, 0)]
    [InlineData(NullCheck.Pattern, "four", 8)]
    [InlineData(NullCheck.OutVariable, null, 0)]
    [InlineData(NullCheck.OutVariable, "four", 4)]
    public async Task Run_Should_ReadTheValueAsAuthored_When_ABranchFollowsANullCheck(
        NullCheck check,
        string? name,
        int expected)
    {
        // arrange
        var compiled = new NullFactSource(name);
        var walked = new NullFactSource(name);

        // act
        var results = check switch
        {
            NullCheck.IsNull => await Compare(NullFactIsNull.Plan, new(compiled), new(walked)),
            NullCheck.IsNotNull => await Compare(NullFactIsNotNull.Plan, new(compiled), new(walked)),
            NullCheck.Equal => await Compare(NullFactEqual.Plan, new(compiled), new(walked)),
            NullCheck.NotEqual => await Compare(NullFactNotEqual.Plan, new(compiled), new(walked)),
            NullCheck.Pattern => await Compare(NullFactPattern.Plan, new(compiled), new(walked)),
            _ => await Compare(NullFactOutVariable.Plan, new(compiled), new(walked))
        };

        // assert
        Assert.Equal(expected, results.Compiled.Value);
        Assert.Equal(expected, results.Walked.Value);
        // The condition reads the value once and the taken branch once more.
        Assert.Equal(name is null ? 1 : 2, compiled.Reads);
        Assert.Equal(compiled.Reads, walked.Reads);
    }

    [Theory]
    [InlineData(null, 0, 1)]
    [InlineData("four", 8, 3)]
    public async Task Run_Should_ReadTheValueAsAuthored_When_ABranchRebindsACheckedName(
        string? name,
        int expected,
        int reads)
    {
        // arrange
        var compiled = new NullFactSource(name);
        var walked = new NullFactSource(name);

        // act
        var results = await Compare(NullFactRebound.Plan, new(compiled), new(walked));

        // assert
        Assert.Equal(expected, results.Compiled.Value);
        Assert.Equal(expected, results.Walked.Value);
        Assert.Equal(reads, compiled.Reads);
        Assert.Equal(reads, walked.Reads);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("four", 8)]
    public async Task Run_Should_PassTheValueOfTheCondition_When_TheFalseBranchReadsItsOutVariable(
        string? name,
        int expected)
    {
        // arrange
        var compiled = new NullFactSource(name);
        var walked = new NullFactSource(name);

        // act
        var results = await Compare(NullFactOutVariableInFalseBranch.Plan, new(compiled), new(walked));

        // assert
        Assert.Equal(expected, results.Compiled.Value);
        Assert.Equal(expected, results.Walked.Value);
        // Only the condition reads the value.
        Assert.Equal(1, compiled.Reads);
        Assert.Equal(1, walked.Reads);
    }

    [Theory]
    [InlineData(null, 2)]
    [InlineData("four", 4)]
    public async Task Run_Should_ReadTheValueAsAuthored_When_AnArgumentIsNamedLikeThePatternVariable(
        string? name,
        int expected)
    {
        // arrange
        var compiled = new NullFactSource(name);
        var walked = new NullFactSource(name);

        // act
        var results = await Compare(NullFactNamedArgument.Plan, new(compiled), new(walked));

        // assert
        Assert.Equal(expected, results.Compiled.Value);
        Assert.Equal(expected, results.Walked.Value);
        Assert.Equal(1, compiled.Reads);
        Assert.Equal(1, walked.Reads);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("four", "Source.Name.Length")]
    public async Task Run_Should_KeepTheAuthoredArgumentText_When_ABranchFollowsANullCheck(
        string? name,
        string expected)
    {
        // arrange
        var plan = NullFactArgumentText.Plan;
        var step = new NullFactArgumentText(new(name));

        // act
        var compiled = await StepRuntime.Default.ExecuteAsync(plan, step, default);
        var walked = await StepRuntime.Default.ExecuteAsync(plan.WithoutCompiledMethods(), step, default);

        // assert
        Assert.Equal(expected, compiled.Value);
        Assert.Equal(expected, walked.Value);
    }

    private static async Task<(Result<int> Compiled, Result<int> Walked)> Compare<TStep>(
        Plan<TStep, int> plan,
        TStep compiled,
        TStep walked)
        where TStep : IStep<int>
    {
        Assert.True(plan.Root.HasCompiledMethod);
        var nodes = plan.WithoutCompiledMethods();
        Assert.False(nodes.Root.HasCompiledMethod);
        return (
            await StepRuntime.Default.ExecuteAsync(plan, compiled, default),
            await StepRuntime.Default.ExecuteAsync(nodes, walked, default));
    }

    public enum NullCheck
    {
        IsNull,
        IsNotNull,
        Equal,
        NotEqual,
        Pattern,
        OutVariable
    }
}

public sealed class NullFactSource(string? name)
{
    public int Reads { get; private set; }

    public string? Name
    {
        get
        {
            Reads++;
            return name;
        }
    }

    public bool TryGet(out NullFactSource source)
    {
        source = this;
        return true;
    }

    public bool TryGetName([NotNullWhen(true)] out string? value)
    {
        value = Name;
        return value is not null;
    }
}

public static partial class NullFacts
{
    [Step]
    public sealed partial record NullFactLength(string Text)
    {
        private int Execute() => Text.Length;
    }
}

[Step]
public sealed partial record NullFactIsNull(NullFactSource Source)
{
    private IStep<int> Execute() => Source.Name is null ? Ok(0) : NullFactLength(Source.Name);
}

[Step]
public sealed partial record NullFactIsNotNull(NullFactSource Source)
{
    private IStep<int> Execute() => Source.Name is not null ? NullFactLength(Source.Name) : Ok(0);
}

[Step]
public sealed partial record NullFactEqual(NullFactSource Source)
{
    private IStep<int> Execute() => Source.Name == null ? Ok(0) : NullFactLength(Source.Name);
}

[Step]
public sealed partial record NullFactNotEqual(NullFactSource Source)
{
    private IStep<int> Execute() => Source.Name != null ? NullFactLength(Source.Name) : Ok(0);
}

[Step]
public sealed partial record NullFactPattern(NullFactSource Source)
{
    private IStep<int> Execute()
        => Source.Name is { } name ? NullFactLength(Source.Name).Map(length => length + name.Length) : Ok(0);
}

[Step]
public sealed partial record NullFactOutVariable(NullFactSource Source)
{
    private IStep<int> Execute()
        => Source.TryGet(out var found) && found.Name is not null ? NullFactLength(found.Name) : Ok(0);
}

[Step]
public sealed partial record NullFactOutVariableInFalseBranch(NullFactSource Source)
{
    private IStep<int> Execute()
        => !Source.TryGetName(out var name) ? Ok(0) : NullFactLength(name).Then(length => Ok(length + name.Length));
}

[Step]
public sealed partial record NullFactNamedArgument(NullFactSource Source)
{
    private IStep<int> Execute() => Source.Name is { } text ? NullFactLength(text) : NullFactLength(text: "no");
}

[Step]
public sealed partial record NullFactRebound(NullFactSource Source)
{
    private IStep<int> Execute()
        => Ok(Source.Name)
            .Then(text =>
                text is null || Source.Name is null
                    ? Ok(0)
                    : NullFactLength(text).Then(text => Ok(text + Source.Name.Length))
            );
}

[Step]
public sealed partial record NullFactArgumentText(NullFactSource Source)
{
    private IStep<string> Execute() => Source.Name is null ? Ok("") : Ok(Capture(Source.Name.Length));

    private static string Capture(int value, [CallerArgumentExpression(nameof(value))] string text = "") => text;
}
