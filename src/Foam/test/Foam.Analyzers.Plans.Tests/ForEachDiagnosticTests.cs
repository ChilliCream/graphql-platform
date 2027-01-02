using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class ForEachDiagnosticTests
{
    [Theory]
    [InlineData("Load().Map(_ => Lines.Select(line => Reserve(line)))")]
    [InlineData("Ok(Lines.Select(line => Reserve(line)))")]
    [InlineData("Ok(Enumerable.Select(Lines, (line, index) => Reserve(line + index)))")]
    public async Task Analyze_Should_WarnOnce_When_SelectReturnsSteps(string expression)
    {
        // arrange
        var test = new CompilationTest(Source("IEnumerable<S.Reserve>", expression));

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM220", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains("'Select' returns the steps as data.", diagnostic.GetMessage());
        Assert.Contains("Use 'ForEach(Lines, ...)'", diagnostic.GetMessage());
        Assert.Same(run.Input.SyntaxTrees.Single(), diagnostic.Location.SourceTree);
    }

    [Theory]
    [InlineData("Lines.Select(line => Reserve(line))")]
    [InlineData("ImmutableArrayExtensions.Select(Lines, line => Reserve(line))")]
    public async Task Analyze_Should_Warn_When_ImmutableArraySelectReturnsSteps(string select)
    {
        var run = new CompilationTest(Source("IEnumerable<S.Reserve>", $"Ok({select})", "ImmutableArray<int>")).Run();

        run.AssertValid();
        var diagnostic = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal("FOAM220", diagnostic.Id);
        Assert.Contains("Use 'ForEach(Lines, ...)'", diagnostic.GetMessage());
    }

    [Fact]
    public async Task Analyze_Should_NameTheReceiver_When_SelectUsesConditionalAccess()
    {
        var run = new CompilationTest(
            Source("IEnumerable<S.Reserve>?", "Ok(Lines?.Select(line => Reserve(line)))", "List<int>?")).Run();

        run.AssertValid();
        var diagnostic = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal("FOAM220", diagnostic.Id);
        Assert.Contains("Use 'ForEach(Lines, ...)'", diagnostic.GetMessage());
        Assert.Equal("", diagnostic.Properties["foam.fix"]);
    }

    // Baseline guards: an ordinary projection and a non-LINQ Select are data.
    [Theory]
    [InlineData("IEnumerable<int>", "Load().Map(_ => Lines.Select(line => line + 1))")]
    [InlineData("IEnumerable<S.Reserve>", "Ok(Other.Select(Lines, line => Reserve(line)))")]
    public async Task Analyze_Should_IgnoreOtherProjections(string value, string expression)
    {
        var run = new CompilationTest(Source(value, expression)).Run();
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Theory]
    [InlineData("List<int>", "Lines.ForEach(line => Reserve(line))")]
    [InlineData("ImmutableList<int>", "Lines.ForEach(line => Reserve(line))")]
    [InlineData("List<int>", "Load().Then(_ => Lines.ForEach(line => Reserve(line)))")]
    [InlineData("ImmutableList<int>", "Load().Then(_ => Lines.ForEach(line => Reserve(line)))")]
    [InlineData("List<int>", "ReadLines(Lines).Then(lines => lines.ForEach(line => Reserve(line)))")]
    [InlineData("ImmutableList<int>", "ReadLines(Lines).Then(lines => lines.ForEach(line => Reserve(line)))")]
    public async Task Generate_Should_ReportOnlyTheCollectionError_When_ForEachDiscardsSteps(
        string collection,
        string expression)
    {
        // arrange
        var test = new CompilationTest(Source("ImmutableArray<int>", expression, collection));

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM221", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Same(run.Input.SyntaxTrees.Single(), diagnostic.Location.SourceTree);
        Assert.EndsWith(
            ".ForEach(line => Reserve(line))",
            diagnostic
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
        Assert.Contains($"{collection}.ForEach(System.Action<int>)", diagnostic.GetMessage());
        Assert.Single(await run.AnalyzeAsync());
    }

    // Baseline guard: the real Foam operation runs the steps in order.
    [Theory]
    [InlineData("List<int>", "ForEach(Lines, line => Reserve(line))")]
    [InlineData("ImmutableList<int>", "ReadLines(Lines).Then(lines => ForEach(lines, line => Reserve(line)))")]
    public async Task Execute_Should_RunEveryStep_When_ForEachBindsToFlow(string collection, string expression)
    {
        var run = new CompilationTest(Source("ImmutableArray<int>", expression, collection)).Run();
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        using var stream = new MemoryStream();
        Assert.True(run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken).Success);
        var assembly = System.Reflection.Assembly.Load(stream.ToArray());
        var lines = new[] { 2, 1 };
        object input =
            collection == "List<int>" ? lines.ToList() : System.Collections.Immutable.ImmutableList.CreateRange(lines);
        var step =
            Assert.IsType<IStep<System.Collections.Immutable.ImmutableArray<int>>>(
                Activator.CreateInstance(assembly.GetType("Stock.Change")!, input),
                exactMatch: false);
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal([20, 10], result.Value);
    }

    [Fact]
    public async Task Analyze_Should_IgnoreLeafAndOrdinaryCode_When_SelectReturnsSteps()
    {
        // Baseline guard: neither of these methods builds a Foam composition.
        var test = new CompilationTest(
            """
            using System.Collections.Generic;
            using System.Linq;
            using Foam;
            using static Foam.Flow;

            [Step] public sealed partial record Read(int[] Lines)
            {
                private IEnumerable<IStep<int>> Execute() => Lines.Select(line => (IStep<int>)Ok(line));
            }
            public static class Ordinary
            {
                public static IEnumerable<IStep<int>> Read(int[] lines) => lines.Select(line => (IStep<int>)Ok(line));
            }
            """);

        var run = test.Run();

        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    private static string Source(string value, string expression, string collection = "List<int>")
        => $$"""
            using System;
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using System.Linq;
            using Foam;
            using static Foam.Flow;
            using static Stock.SExtensions;
            namespace Stock;

            public static class Other
            {
                public static IEnumerable<T> Select<T>({{collection}} lines, Func<int, T> select) => [];
            }
            public static partial class S
            {
                [Step] public sealed partial record Load
                {
                    private int Execute() => 0;
                }
                [Step] public sealed partial record ReadLines({{collection}} Lines)
                {
                    private {{collection}} Execute() => Lines;
                }
                [Step] public readonly partial record struct Reserve(int Line)
                {
                    private int Execute() => Line * 10;
                }
            }
            [Step] public sealed partial record Change({{collection}} Lines)
            {
                private IStep<{{value}}> Execute() => {{expression}};
            }
            """;
}
