namespace Foam.Analyzers.Tests;

/// <summary>
/// Roslyn throws when it analyzes the pattern in these programs. A failure inside a lambda damages the state that
/// Roslyn shares between all compilations of the process, so the tests run after the parallel ones.
/// </summary>
[Collection(nameof(UnbindableConditionTests))]
public sealed class FailingPatternTests
{
    private const string Pattern = "Pair and object and (7, 1)";

    [Theory]
    // Roslyn knows the type of the value, so the authored lambda fails.
    [InlineData($"Ok(new Either(4)).Then(D => D is {Pattern} ? S.Take(1) : S.Take(2))")]
    [InlineData($"Ok(new Named()).Then(D => D is {Pattern} ? S.Take(1) : S.Take(2))")]
    [InlineData($"S.Give(new Either(4)).Then((Either D) => D is {Pattern} ? S.Take(1) : S.Take(2))")]
    [InlineData($"S.Give(new Either(4)).Map((Either D) => D is {Pattern} ? 1 : 2)")]
    [InlineData($"S.Take(1).Then(_ => new Either(Id) is var D && D is {Pattern} ? S.Take(1) : S.Take(2))")]
    [InlineData($"S.Take(1).Map(_ => new Holder() is {{ Value: {Pattern} }} ? 1 : 2)")]
    [InlineData($"S.Take(1).Map(_ => new Either(Id) switch {{ {Pattern} => 1, _ => 2 }})")]
    [InlineData(
        $"S.Take(1).Map(_ => {{ switch (new Either(Id)) {{ case {Pattern}: return 1; default: return 2; }} }})")]
    // Only the plan knows the type of the value, so the lambda fails in which Foam binds the expression again.
    [InlineData($"S.Give(new Either(4)).Map(D => D.N > 1 && D is {Pattern}).Map(b => b ? 1 : 2)")]
    [InlineData($"S.Give(new Either(4)).Then(D => S.Give(D.N > 1 && D is {Pattern})).Map(b => b ? 1 : 2)")]
    [InlineData($"S.Give(new Named()).Map(D => {{ var found = D is {Pattern}; return found ? 1 : 2; }})")]
    [InlineData($"S.Give(new Named()).Then(D => D is {Pattern} and var z ? S.Take(z is null ? 1 : 2) : S.Take(2))")]
    [InlineData($"S.Give(new Named()).Then(D => D is {Pattern} and var z && z is not null ? S.Take(1) : S.Take(2))")]
    [InlineData($"S.Give(new Holder()).Then(D => S.Both(D.Total(), D.Value is {Pattern})).Map(b => 1)")]
    public void Generate_Should_GiveTheSameOutput_When_RoslynFailsOnAnEarlierComposition(string body)
        => AssertLeavesOtherCompositionsAlone(Compose(body));

    [Fact]
    public void Generate_Should_GiveTheSameOutput_When_RoslynFailsOnAnEarlierLeaf()
        => AssertLeavesOtherCompositionsAlone(
            $$"""
            {{Compose("S.Take(1)")}}
            public sealed record Unmatched : Error;
            [Step] public partial record Match(Either Value)
            {
                private Result<int> Execute()
                {
                    Func<Either, bool> matches = D => D is {{Pattern}};
                    return matches(Value) ? 1 : Error(new Unmatched());
                }
            }
            """);

    [Fact]
    public void Generate_Should_NameThePattern_When_RoslynFailsOnIt()
    {
        // arrange
        var test = new CompilationTest(Compose($"Ok(new Either(4)).Then(D => D is {Pattern} ? S.Take(1) : S.Take(2))"));

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", diagnostic.Id);
        Assert.StartsWith(
            "'S.Composition' cannot compose 'Pair and object and (7, 1)'. "
                + "The C# compiler fails when it analyzes a pattern in this expression. "
                + "Remove 'object' from behind the type that the pattern tests for, "
                + "for example write 'Pair and (7, 1)' for 'Pair and object and (7, 1)'.",
            diagnostic.GetMessage(),
            StringComparison.Ordinal);
        Assert.Equal(
            Pattern,
            test.Compilation.SyntaxTrees.Single()
                .GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
    }

    [Theory]
    [InlineData(
        $"Ok(new Either(4)).Then(d => d is {Pattern} ? S.Take(1) : S.Take(2))",
        "The C# compiler fails when it analyzes a pattern in this expression.")]
    [InlineData(
        "from prior in S.Take(7).Map(value => value is { } number ? number : 0) from int value in new(1) select value",
        "C# finds no type for the source of 'from int value' yet.")]
    public void Generate_Should_NotWarnAboutRecovery_When_TheCalleeHasAFailingPattern(string body, string message)
    {
        // arrange
        var test = new CompilationTest(
            Compose(body)
                + "\n"
                + """
                [Step] public sealed partial record Caller
                {
                    private IStep<int> Execute() => S.Composition(1).OrElse(_ => Ok(0));
                }
                """);

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", diagnostic.Id);
        Assert.Contains(message, diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData($"S.Give(new Named()).Map(D => D is {Pattern} ? D : D).Map(D => 1)")]
    [InlineData($"S.Give(new Holder()).Then(D => S.Both(D.Total(), D.Value is {Pattern})).Map(b => 1)")]
    public void Generate_Should_ReportTheExpression_When_OnlyThePlanKnowsTheTypeOfTheValue(string body)
    {
        // arrange
        var test = new CompilationTest(Compose(body));

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", diagnostic.Id);
        Assert.Contains(
            "The C# compiler fails when it analyzes a pattern in this expression.",
            diagnostic.GetMessage(),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData($"Ok((object)new Pair(7, 1)).Then(D => D is {Pattern} ? S.Take(1) : S.Take(2))")]
    [InlineData($"S.Give((object)new Pair(7, 1)).Map(D => D is {Pattern} ? 1 : 2)")]
    [InlineData("Ok(new Named()).Then(D => D is object and object and (7, 1) ? S.Take(1) : S.Take(2))")]
    public void Generate_Should_Compose_When_RoslynCanAnalyzeThePattern(string body)
        => new CompilationTest(Compose(body)).Run().AssertValid();

    private static void AssertLeavesOtherCompositionsAlone(string failing)
    {
        // arrange
        var other = Compose(
            "S.Give(new Pair(3, 1)).Then(D => D is { A: > 1 } x && x.A > Id ? S.Take(x.A) : S.Take(D.B)).Map(y => y + 3)");
        var expected = Generate();

        // act
        var exception = Record.Exception(() => new CompilationTest(failing).Run());

        // assert
        Assert.Equal(expected, Generate());
        Assert.Null(exception);

        string[] Generate()
        {
            var run = new CompilationTest(other).Run();
            Assert.Empty(run.GeneratorDiagnostics);
            return run.Result.GeneratedSources.Select(static source => source.SourceText.ToString()).ToArray();
        }
    }

    private static string Compose(string body)
        => $$"""
            using System;
            using Foam;
            using static Foam.Flow;
            [System.Runtime.CompilerServices.Union]
            public readonly struct Either
            {
                public int N { get; }
                public Either(object value) => N = 5;
                public Either(int value) => N = value;
                public object Value => new Pair(7, 1);
                public bool HasValue => true;
                public bool TryGetValue(out object value) { value = Value; return true; }
            }
            public union Named(Pair, string);
            public record Pair(int A, int B);
            public sealed class Holder { public Named Value => new Pair(7, 1); public long Total() => 1; }
            public static class HolderExtensions { public static int Total<T>(this T holder) => 1; }
            public static partial class S
            {
                [Step] public partial record Give<T>(T Value) { private T Execute() => Value; }
                [Step] public partial record Both<TFirst, TSecond>(TFirst First, TSecond Second) { private TFirst Execute() => First; }
                [Step] public partial record Take(int Value) { private int Execute() => Value; }
                [Step] public partial record Composition(int Id) { private IStep<int> Execute() => {{body}}; }
            }
            """;
}
