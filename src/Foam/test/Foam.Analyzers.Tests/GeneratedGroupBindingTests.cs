using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Tests;

public sealed class GeneratedGroupBindingTests
{
    [Theory]
    [InlineData("new Read(1).Then(Groups.Get)", "using A;", "CS0119")]
    [InlineData("Groups.Get(1)", "using A; using B;", "CS0104")]
    public async Task Generate_Should_ReportAnError_When_GeneratedCodeChangesTheGroupBinding(
        string plan,
        string imports,
        string compilerError)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            {{imports}}
            namespace A
            {
                public static partial class Groups
                {
                    [Step] public sealed partial record Get(int Number) { private int Execute() => Number; }
                }
            }
            namespace B { public static class Groups; }
            namespace Shop
            {
                [Step] public sealed partial record Read(int Number) { private int Execute() => Number; }
                [Step] public sealed partial record Run
                {
                    private IStep<int> Execute() => {{plan}};
                }
            }
            """);
        var token = TestContext.Current.CancellationToken;
        var driver = CSharpGeneratorDriver.Create(
            [new FoamGenerator().AsSourceGenerator()],
            parseOptions: (CSharpParseOptions)test.Compilation.SyntaxTrees[0].Options);
        _ = driver.RunGeneratorsAndUpdateCompilation(test.Compilation, out var foamOnly, out _, token);

        // act
        var withGenerator = driver.AddGenerators([new GroupGenerator(compilerError == "CS0119").AsSourceGenerator()]);
        var run = withGenerator.RunGeneratorsAndUpdateCompilation(
            test.Compilation,
            out var output,
            out var diagnostics,
            token);
        var analyzerDiagnostics = await output.WithAnalyzers(FoamAnalyzerSet.All).GetAnalyzerDiagnosticsAsync(token);

        // assert
        Assert.Equal([compilerError], ReadErrors(foamOnly));
        Assert.Empty(ReadErrors(output));
        Assert.DoesNotContain(analyzerDiagnostics, static issue => issue.Severity == DiagnosticSeverity.Error);
        Assert.Contains(
            run.GetRunResult().GeneratedTrees,
            static tree => tree.FilePath.EndsWith("Foam.RejectedPlan.Shop.Run.0.g.cs", StringComparison.Ordinal));
        Assert.Equal(
            "FOAM206",
            Assert.Single(diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error)).Id);

        IEnumerable<string> ReadErrors(Compilation compilation)
            => compilation
                .GetDiagnostics(token)
                .Where(static d => d.Severity == DiagnosticSeverity.Error)
                .Select(static d => d.Id);
    }

    private sealed class GroupGenerator(bool methodGroup) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
            => context.RegisterSourceOutput(
                context.CompilationProvider,
                (output, _) =>
                    output.AddSource(
                        "Groups.g.cs",
                        methodGroup
                            ? """
                            namespace Shop;
                            public sealed partial record Run
                            {
                                private static Helpers Groups { get; } = new();
                                private sealed class Helpers
                                {
                                    public System.Func<int, Foam.IStep<int>> Get => n => new Read(n);
                                }
                            }
                            """
                            : "global using Groups = A.Groups;"));
    }
}
