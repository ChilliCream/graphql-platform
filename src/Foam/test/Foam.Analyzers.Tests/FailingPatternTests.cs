using Foam.Analyzers.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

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
    [InlineData($"Ok(new Either(4)).Then(D => D is {Pattern} ? Steps.Take(1) : Steps.Take(2))")]
    [InlineData($"Ok(new Named()).Then(D => D is {Pattern} ? Steps.Take(1) : Steps.Take(2))")]
    [InlineData($"Steps.Give(new Either(4)).Then((Either D) => D is {Pattern} ? Steps.Take(1) : Steps.Take(2))")]
    [InlineData($"Steps.Give(new Either(4)).Map((Either D) => D is {Pattern} ? 1 : 2)")]
    [InlineData($"Steps.Take(1).Then(_ => new Either(Id) is var D && D is {Pattern} ? Steps.Take(1) : Steps.Take(2))")]
    [InlineData($"Steps.Take(1).Map(_ => new Holder() is {{ Value: {Pattern} }} ? 1 : 2)")]
    [InlineData($"Steps.Take(1).Map(_ => new Either(Id) switch {{ {Pattern} => 1, _ => 2 }})")]
    [InlineData($"Steps.Take(1).Map(_ => {{ switch (new Either(Id)) {{ case {Pattern}: return 1; default: return 2; }} }})")]
    // Only the plan knows the type of the value, so the lambda fails in which Foam binds the expression again.
    [InlineData($"Steps.Give(new Either(4)).Map(D => D.N > 1 && D is {Pattern}).Map(b => b ? 1 : 2)")]
    [InlineData($"Steps.Give(new Either(4)).Then(D => Steps.Give(D.N > 1 && D is {Pattern})).Map(b => b ? 1 : 2)")]
    [InlineData($"Steps.Give(new Named()).Map(D => {{ var found = D is {Pattern}; return found ? 1 : 2; }})")]
    [InlineData($"Steps.Give(new Named()).Then(D => D is {Pattern} and var z ? Steps.Take(z is null ? 1 : 2) : Steps.Take(2))")]
    [InlineData($"Steps.Give(new Named()).Then(D => D is {Pattern} and var z && z is not null ? Steps.Take(1) : Steps.Take(2))")]
    [InlineData($"Steps.Give(new Holder()).Then(D => Steps.Both(D.Total(), D.Value is {Pattern})).Map(b => 1)")]
    public void Generate_Should_GiveTheSameOutput_When_RoslynFailsOnAnEarlierComposition(string body)
        => AssertLeavesOtherCompositionsAlone(Compose(body));

    [Fact]
    public void Generate_Should_GiveTheSameOutput_When_RoslynFailsOnAnEarlierLeaf()
        => AssertLeavesOtherCompositionsAlone(
            $$"""
            {{Compose("Steps.Take(1)")}}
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
        var test = new CompilationTest(
            Compose($"Ok(new Either(4)).Then(D => D is {Pattern} ? Steps.Take(1) : Steps.Take(2))"));

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", diagnostic.Id);
        Assert.StartsWith(
            "'Composition' cannot compose 'Pair and object and (7, 1)'. "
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

    [Fact]
    public void Analyze_Should_OnlyNameThePattern_When_RoslynCannotAnalyzeAPrivateStep()
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            {{Compose("Steps.Take(1)")}}
            [Step] public sealed partial record Run(Either Value)
            {
                private IStep<int> Execute() => Read();
                private IStep<int> Read() => Step(() => Value is {{Pattern}} ? Ok(1) : Ok(0));
            }
            """);

        // act
        var run = test.Run();
        var token = TestContext.Current.CancellationToken;
        var tree = test.Compilation.SyntaxTrees.Single();
        var method = tree.GetRoot(token)
            .DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Single(m => m.Identifier.ValueText == "Read");
        var model = run.Output.GetSemanticModel(tree);
        var symbols = KnownTypeSymbols.GetOrCreate(run.Output);
        var analyzed = new List<Diagnostic>();
        // Roslyn's analyzer driver binds method bodies before dispatching this action.
#pragma warning disable CS0618
        LeafOutcomeAnalyzer.AnalyzeMethod(
            new SyntaxNodeAnalysisContext(
                method,
                model,
                new AnalyzerOptions([]),
                analyzed.Add,
                static _ => true,
                token),
            symbols,
            symbols.StepMarker!);
#pragma warning restore CS0618

        // assert
        Assert.Empty(analyzed);
        var factory = run.Output.GetTypeByMetadataName("Steps");
        Assert.NotNull(factory);
        Assert.Single(factory.GetMembers("Run"));
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", diagnostic.Id);
        Assert.Equal(
            Pattern,
            test.Compilation.SyntaxTrees.Single()
                .GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
    }

    [Fact]
    public void Generate_Should_NotWarnAboutRecovery_When_TheCalleeHasAFailingPattern()
    {
        // arrange
        var source = Compose($"Ok(new Either(4)).Then(d => d is {Pattern} ? Steps.Take(1) : Steps.Take(2))");
        var test = new CompilationTest(
            source
                + "\n"
                + """
                [Step] public sealed partial record Caller
                {
                    private IStep<int> Execute() => Steps.Composition(1).OrElse(_ => Ok(0));
                }
                """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM201", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Fact]
    public void Generate_Should_ReportTheExpression_When_OnlyThePlanKnowsTheTypeOfTheValue()
    {
        // arrange
        var test = new CompilationTest(
            Compose($"Steps.Give(new Named()).Map(D => D is {Pattern} ? D : D).Map(D => 1)"));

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
    [InlineData($"Ok((object)new Pair(7, 1)).Then(D => D is {Pattern} ? Steps.Take(1) : Steps.Take(2))")]
    [InlineData($"Steps.Give((object)new Pair(7, 1)).Map(D => D is {Pattern} ? 1 : 2)")]
    [InlineData("Ok(new Named()).Then(D => D is object and object and (7, 1) ? Steps.Take(1) : Steps.Take(2))")]
    public void Generate_Should_Compose_When_RoslynCanAnalyzeThePattern(string body)
        => new CompilationTest(Compose(body)).Run().AssertValid();

    private static void AssertLeavesOtherCompositionsAlone(string failing)
    {
        // arrange
        var other = Compose(
            "Steps.Give(new Pair(3, 1)).Then(D => D is { A: > 1 } x && x.A > Id ? Steps.Take(x.A) : Steps.Take(D.B)).Map(y => y + 3)");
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
            [Step] public partial record Give<T>(T Value) { private T Execute() => Value; }
            [Step] public partial record Both<TFirst, TSecond>(TFirst First, TSecond Second) { private TFirst Execute() => First; }
            [Step] public partial record Take(int Value) { private int Execute() => Value; }
            [Step] public partial record Composition(int Id) { private IStep<int> Execute() => {{body}}; }
            """;
}
