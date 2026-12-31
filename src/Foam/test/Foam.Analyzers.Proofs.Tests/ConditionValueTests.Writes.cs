using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public partial class ConditionValueTests
{
    [Theory]
    [InlineData("Ok(current = Other).Then(_ => Read(current))")]
    [InlineData("Ok(((current, current) = (Other, Other)).Item1).Then(_ => Read(current))")]
    [InlineData("Ok(Reset(ref current, Other)).Then(_ => Read(current))")]
    [InlineData("Ok(ResetOut(out current, Other)).Then(_ => Read(current))")]
    [InlineData("Read(current).Then(_ => Ok((current = Other).Value))")]
    [InlineData("Read(current).Map(value => Apply(() => (current = Other).Value))")]
    [InlineData("Ok(current = Other).Then(_ => Check(current)).Then(_ => Read(current))")]
    public async Task Link_Should_RejectAPrecondition_When_TheNameIsWrittenAnywhere(string continuation)
    {
        // arrange
        var source = Imports + $$"""
            [Step] public sealed partial record Pipeline(Cents Amount, Cents Other)
            {
                private IStep<int> Execute()
                    => Ok(Amount).Then(current => Check(current).Then(_ => {{continuation}}));

                private static bool Reset(ref Cents target, Cents value)
                {
                    target = value;
                    return true;
                }

                private static bool ResetOut(out Cents target, Cents value)
                {
                    target = value;
                    return true;
                }

                private static int Apply(System.Func<int> callback) => callback();
            }
            """;
        var (test, _) = CreateTest(source, useMetadata: false);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        Assert.Equal(["FOAM201", "FOAM401"],
            diagnostics.Select(diagnostic => diagnostic.Id).Order());
    }

    [Theory]
    [InlineData("current.Count = 1")]
    [InlineData("current.Count += 1")]
    [InlineData("++current.Count")]
    [InlineData("current.Count--")]
    public async Task Link_Should_RejectAPrecondition_When_AStructMemberIsWritten(string write)
    {
        // arrange
        var source = Imports + $$"""
            public struct Counter { public int Count; }

            public static partial class S
            {
                [Step] public sealed partial record CheckCount([Ensures<Positive>] Counter Value)
                {
                    private static bool IsPositive([Proves<Positive>] Counter value) => value.Count > 0;

                    private IStep<Unit> Execute() => IsPositive(Value) ? Ok() : Error(new NonPositive());
                }

                [Step] public sealed partial record ReadCount([Requires<Positive>] Counter Value)
                {
                    private Result<int> Execute() => Ok(Value.Count);
                }
            }

            [Step] public sealed partial record Pipeline(Counter Value)
            {
                private IStep<int> Execute() => Ok(Value).Then((Counter current) =>
                    S.CheckCount(current).Then(_ => Ok({{write}})).Then(_ => S.ReadCount(current)));
            }
            """;
        var (test, _) = CreateTest(source, useMetadata: false);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        Assert.Equal(["FOAM201", "FOAM401"], diagnostics.Select(diagnostic => diagnostic.Id).Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_KeepTheCheckedInput_When_ACallbackWritesAShadowingName(bool useMetadata)
    {
        // arrange
        var source = Imports + """
            [Step] public sealed partial record Pipeline(Cents Amount, Cents Other)
            {
                private IStep<int> Execute() => Check(this.Amount).Then(_ =>
                    Ok(Apply(() =>
                    {
                        var Amount = Other;
                        Amount = new Cents(Amount.Value + 1);
                        return Amount.Value;
                    }))).Then(_ => Read(Amount));

                private static int Apply(System.Func<int> callback) => callback();
            }
            """;
        var (test, _) = CreateTest(source, useMetadata);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_RefreshTheMissingCondition_When_AWriteIsEdited(bool useMetadata)
    {
        // arrange
        var source = Imports + """
            [Step] public sealed partial record Pipeline(Cents Amount, Cents Other)
            {
                private IStep<int> Execute() => Ok(Amount).Then(current =>
                    Check(current).Then(_ => Ok(current)).Then(_ => Read(current)));
            }
            """;
        var (test, _) = CreateTest(source, useMetadata);
        var before = test.Run();

        // act
        test.Replace("Steps.cs", source.Replace("_ => Ok(current)", "_ => Ok(current = Other)", StringComparison.Ordinal));
        var edited = test.Run();
        var fresh = test.RunFresh();
        test.Replace("Steps.cs", source);
        var restored = test.Run();

        // assert
        Assert.Empty(await before.AnalyzeAsync());
        Assert.Equal(["FOAM201", "FOAM401"], (await edited.AnalyzeAsync()).Select(diagnostic => diagnostic.Id).Order());
        Assert.Equal(["FOAM201", "FOAM401"], (await fresh.AnalyzeAsync()).Select(diagnostic => diagnostic.Id).Order());
        Assert.Empty(await restored.AnalyzeAsync());
    }

    [Fact]
    public async Task Link_Should_KeepStructFacts_When_OnlyAReferencedObjectIsWritten()
    {
        // arrange
        var source = Imports + """
            public sealed class Label { public int Number { get; set; } }
            public readonly record struct Counter(int Count, Label Label);

            public static partial class S
            {
                [Step] public sealed partial record CheckCount([Ensures<Positive>] Counter Value)
                {
                    private static bool IsPositive([Proves<Positive>] Counter value) => value.Count > 0;

                    private IStep<Unit> Execute() => IsPositive(Value) ? Ok() : Error(new NonPositive());
                }

                [Step] public sealed partial record ReadCount([Requires<Positive>] Counter Value)
                {
                    private Result<int> Execute() => Ok(Value.Count);
                }
            }

            [Step] public sealed partial record Pipeline(Counter Value)
            {
                private IStep<int> Execute() => Ok(Value).Then((Counter current) =>
                    S.CheckCount(current).Then(_ => Ok(current.Label.Number = 0))
                        .Then(_ => S.ReadCount(current)));
            }
            """;
        var (test, _) = CreateTest(source, useMetadata: false);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Link_Should_KeepStructFacts_When_AGuessedIndexOnlyReadsTheStruct()
    {
        // arrange
        var source = Imports + """
            public sealed class Names { public int First() => 0; }
            public readonly record struct Other(int Count);
            public static class OtherExtensions { public static int First(this Other other) => 1; }
            public struct Counter
            {
                public int Count;
                public readonly int Length => Count;
                public readonly int this[int index] => Count + index;
                public int Slice(int start, int length) => Count = start + length;
            }

            public static partial class S
            {
                [Step] public sealed partial record GetNames(int Id) { private Names Execute() => new(); }
                [Step] public sealed partial record GetCounter(int Id)
                {
                    private Counter Execute() => new() { Count = Id };
                }

                [Step] public sealed partial record CheckCount([Ensures<Positive>] Counter Value)
                {
                    private static bool IsPositive([Proves<Positive>] Counter value) => value.Count > 0;

                    private IStep<Unit> Execute() => IsPositive(Value) ? Ok() : Error(new NonPositive());
                }

                [Step] public sealed partial record ReadCount([Requires<Positive>] Counter Value)
                {
                    private Result<int> Execute() => Ok(Value.Count);
                }
            }

            [Step] public sealed partial record Pipeline(int Id)
            {
                private IStep<int> Execute() => S.GetNames(Id).Then(names => S.GetCounter(Id).Then(current =>
                    S.CheckCount(current).Then(_ => S.GetNames(current[names.First()]))
                        .Then(_ => S.ReadCount(current))));
            }
            """;
        var (test, _) = CreateTest(source, useMetadata: false);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Link_Should_AcceptAPrecondition_When_TheReplacementHasAFreshName()
    {
        // arrange
        var source = Imports + """
            [Step] public sealed partial record Pipeline(Cents Amount, Cents Other)
            {
                private IStep<int> Execute() => Ok(Amount).Then(current =>
                    Ok(Other).Then(replacement => Check(replacement).Then(_ => Read(replacement))));
            }
            """;
        var (test, _) = CreateTest(source, useMetadata: false);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(diagnostics);
    }
}
