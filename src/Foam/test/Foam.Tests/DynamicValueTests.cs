using static Foam.Flow;
using static Foam.Tests.DynamicValuesExtensions;

namespace Foam.Tests;

// A generated helper that takes a dynamic argument binds at run time, where its call can fail.
public sealed class DynamicValueTests
{
    [Theory]
    [InlineData(4)]
    [InlineData(null)]
    public async Task Run_Should_GiveTheValueOfPlainCSharp_When_APatternVariableIsDynamic(object? value)
        => await AssertPlain(
            DynamicPattern.Plan,
            static source => new(source),
            static source => source.Read() is var read ? Number((int?)read) : 0,
            value);

    [Theory]
    [InlineData(4)]
    [InlineData(null)]
    public async Task Run_Should_GiveTheValueOfPlainCSharp_When_AConditionInsideADynamicPatternReadsIt(object? value)
        => await AssertPlain(
            DynamicNestedPattern.Plan,
            static source => new(source),
            static source =>
                source.Read() is var read
                    ? read == null
                        ? 1
                        : Number((int?)read)
                    : 0,
            value);

    [Theory]
    [InlineData(4)]
    [InlineData(2)]
    public async Task Run_Should_GiveTheValueOfPlainCSharp_When_AConditionIsDynamic(object? value)
        => await AssertPlain(
            DynamicCondition.Plan,
            static source => new(source),
            static source => source.Read() > 3 ? Number(source.Last) : 1,
            value);

    [Theory]
    [InlineData(4)]
    [InlineData(2)]
    public async Task Run_Should_GiveTheValueOfPlainCSharp_When_AConditionReadsADynamicMemberOfAStepResult(
        object? value)
        => await AssertPlain(
            DynamicMember.Plan,
            static source => new(source),
            static source => new DynamicBox(source.Read()) is var box && box.Value > 3 ? Number((int?)box.Value) : 1,
            value);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Run_Should_UseOperatorTrue_When_ADynamicConditionHasNoConversionToBool(bool value)
        => await AssertPlain(
            DynamicTruth.Plan,
            static source => new(source),
            static source => source.Read() ? 4 : 1,
            new DynamicTruthValue(value));

    [Theory]
    [InlineData(7)]
    [InlineData(9)]
    public async Task Run_Should_GiveTheValueOfPlainCSharp_When_ASwitchOverADynamicVariableDeclaresManyVariables(
        object? value)
        => await AssertPlain(
            DynamicSwitch.Plan,
            static source => new(source),
            static source =>
                source.Read() is int read
                    ? read < 8
                        ? read
                        : -read
                    : 0,
            value);

    private static async Task AssertPlain<TStep>(
        Plan<TStep, int> plan,
        Func<DynamicSource, TStep> create,
        Func<DynamicSource, int> plain,
        object? value)
        where TStep : IStep<int>
    {
        // arrange
        var expected = new DynamicSource(value);
        var compiled = new DynamicSource(value);
        var walked = new DynamicSource(value);
        var nodes = plan.RewriteWithoutCompiledMethods();

        // act
        var compiledResult = await StepRuntime.Default.ExecuteAsync(plan, create(compiled), default);
        var walkedResult = await StepRuntime.Default.ExecuteAsync(nodes, create(walked), default);

        // assert
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.False(nodes.Root.HasCompiledMethod);
        Assert.Equal(plain(expected), compiledResult.Value);
        Assert.Equal(compiledResult.Value, walkedResult.Value);
        // A condition that the plan states again for the compiler must not run again.
        Assert.Equal(expected.Reads, compiled.Reads);
        Assert.Equal(expected.Reads, walked.Reads);
    }

    private static int Number(int? value) => value ?? -1;
}

public sealed class DynamicSource(object? value)
{
    public int Reads { get; private set; }

    public int? Last => value as int?;

    public dynamic? Read()
    {
        Reads++;
        return value;
    }
}

public sealed class DynamicTruthValue(bool value)
{
    public static bool operator true(DynamicTruthValue truth) => truth.Value;

    public static bool operator false(DynamicTruthValue truth) => !truth.Value;

    private bool Value { get; } = value;
}

public sealed record DynamicBox(dynamic? Value);

public static partial class DynamicValues
{
    [Step]
    public sealed partial record DynamicNumber(int? Value)
    {
        private int Execute() => Value ?? -1;
    }
}

[Step]
public sealed partial record DynamicReadBox(DynamicSource Source)
{
    private DynamicBox Execute() => new(Source.Read());
}

[Step]
public sealed partial record DynamicPattern(DynamicSource Source)
{
    private IStep<int> Execute() => Source.Read() is var read ? DynamicNumber((int?)read) : Ok(0);
}

[Step]
public sealed partial record DynamicNestedPattern(DynamicSource Source)
{
    private IStep<int> Execute()
        => Source.Read() is var read
            ? read == null
                ? Ok(1)
                : DynamicNumber((int?)read)
            : Ok(0);
}

[Step]
public sealed partial record DynamicCondition(DynamicSource Source)
{
    private IStep<int> Execute() => Source.Read() > 3 ? DynamicNumber(Source.Last) : Ok(1);
}

[Step]
public sealed partial record DynamicMember(DynamicSource Source)
{
    private IStep<int> Execute()
        => new DynamicReadBox(Source).Then(box => box.Value > 3 ? DynamicNumber((int?)box.Value) : DynamicNumber(1));
}

[Step]
public sealed partial record DynamicTruth(DynamicSource Source)
{
    private IStep<int> Execute() => Source.Read() ? DynamicNumber(4) : Ok(1);
}

[Step]
public sealed partial record DynamicSwitch(DynamicSource Source)
{
    // Eight variables make a tuple whose last member exists for the compiler only.
    private IStep<int> Execute()
        => Source.Read() is var read
            ? read switch
            {
                int a when a == 0 => DynamicNumber(a),
                int b when b == 1 => DynamicNumber(b),
                int c when c == 2 => DynamicNumber(c),
                int d when d == 3 => DynamicNumber(d),
                int e when e == 4 => DynamicNumber(e),
                int f when f == 5 => DynamicNumber(f),
                int g when g < 8 => DynamicNumber(g),
                int h => DynamicNumber(-h),
                _ => Ok(0)
            }
            : Ok(0);
}
