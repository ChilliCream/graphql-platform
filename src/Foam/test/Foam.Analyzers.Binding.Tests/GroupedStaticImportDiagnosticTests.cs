using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class GroupedStaticImportDiagnosticTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task Analyze_Should_ExplainOnlyHiddenFactories_When_StaticImportsCompete(
        bool referenced,
        bool generic,
        bool hidden)
    {
        // arrange
        var typeParameters = generic ? "<T>" : "";
        var inputType = generic ? "T" : "int";
        var helperInput = hidden ? "string" : inputType;
        var typeArguments = generic ? "<int>" : "";
        var library = $$"""
            using Foam;
            namespace Shop;
            public static partial class S
            {
                [Step] public sealed partial record Load{{typeParameters}}({{inputType}} Id)
                {
                    private int Execute() => 42;
                }
            }
            """;
        var source = $$"""
            global using static Shop.SExtensions;
            {{(hidden ? "" : "global using static Helpers;")}}
            using Foam;
            public static class Helpers
            {
                public static IStep<int> Load{{typeParameters}}({{helperInput}} id) => Flow.Ok(0);
            }
            namespace App
            {
                {{(hidden ? "using static Helpers;" : "")}}
                [Step] public sealed partial record Read(int Id)
                {
                    private IStep<int> Execute() => Load{{typeArguments}}(Id);
                }
            }
            """;
        var test = new CompilationTest(
            source,
            reference: referenced ? new CompilationTest(library, "Library").Run().EmitReference() : null);
        if (!referenced)
        {
            test.Add(library, "Library.cs");
        }

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var issues = await run.AnalyzeAsync();

        // assert
        var compilerErrors = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static issue => issue.Severity == DiagnosticSeverity.Error)
            .Select(static issue => issue.Id)
            .Distinct();
        Assert.Equal([hidden ? "CS1503" : "CS0121"], compilerErrors);
        if (hidden)
        {
            var issue = Assert.Single(issues);
            Assert.Equal("FOAM210", issue.Id);
            Assert.Equal(
                "'Load' is also declared in 'Shop', but a nearer 'using static' hides it. "
                    + $"Put both imports in the same place or write 'global::Shop.S.Load{typeArguments}(...)'. "
                    + "See https://chillicream.com/docs/foam/diagnostics/foam210 "
                    + "or docs/diagnostics/foam210.md in the Foam package.",
                issue.GetMessage());
        }
        else
        {
            Assert.Empty(issues);
        }
    }
}
