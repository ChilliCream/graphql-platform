using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class FactoryBindingDiagnosticTests
{
    [Fact]
    public async Task Analyze_Should_NameTheDifference_When_BothOperationsPrintTheSame()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using CanWrite = Projects.S.CanWrite;
            using static Projects.SExtensions;
            namespace Projects;

            public static partial class S
            {
                [Step] public readonly partial record struct CanWrite(int Id)
                {
                    private Result<Unit> Execute() => Flow.Ok();
                }
            }

            [Step] public sealed partial record Preview
            {
                private IStep<int> Execute() => Flow.Ok(1).Do(CanWrite);
            }
            """);

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        Assert.Equal("FOAM206", issue.Id);
        var token = TestContext.Current.CancellationToken;
        var tree = test.Compilation.SyntaxTrees.Single();
        var site =
            Assert.IsType<IdentifierNameSyntax>(
                tree.GetRoot(token).FindNode(issue.Location.SourceSpan, getInnermostNodeForTie: true));
        Assert.Equal("CanWrite", site.Identifier.ValueText);
        var actual =
            Assert.IsType<INamedTypeSymbol>(
                run.Output.GetSemanticModel(tree).GetSymbolInfo(site, token).Symbol,
                exactMatch: false);
        var preview = run.Output.GetTypeByMetadataName("Projects.Preview")!;
        var witness = Assert.Single(
            preview.GetMembers().OfType<IMethodSymbol>(),
            method => method.Name.StartsWith("Execute_Call_", StringComparison.Ordinal));
        var factories = run.Output.GetTypeByMetadataName("Projects.SExtensions")!;
        var expected = Assert.IsType<IMethodSymbol>(Assert.Single(factories.GetMembers("CanWrite")), exactMatch: false);
        Assert.Equal("Projects.S.CanWrite", actual.ToDisplayString());
        Assert.Equal(actual, witness.ReturnType, SymbolEqualityComparer.Default);
        Assert.Equal(expected.ReturnType, witness.ReturnType, SymbolEqualityComparer.Default);
        Assert.NotEqual<ISymbol>(actual, expected, SymbolEqualityComparer.Default);
        Assert.Contains(
            run.Output.GetDiagnostics(token),
            diagnostic =>
                diagnostic.Id == "CS0119"
                && diagnostic.Location.SourceSpan == site.Span
                && diagnostic.Location.SourceTree == tree);
        Assert.Equal(
            "'CanWrite' in 'global::Projects.Preview' binds to the wrong operation. "
                + "C# selects the type 'global::Projects.S.CanWrite', not the Foam factory "
                + "'global::Projects.SExtensions.extension(global::Projects.S).CanWrite(int)'. "
                + "Qualify the intended target. See https://chillicream.com/docs/foam/diagnostics/foam206 "
                + "or docs/diagnostics/foam206.md in the Foam package.",
            issue.GetMessage());
    }

    [Theory]
    [InlineData("MapError")] // Baseline guard.
    [InlineData("OrElse")]
    public async Task Analyze_Should_ReportUnexpectedOperation_When_AnExtensionFactoryUsesACombinatorName(string name)
    {
        // arrange
        var library = new CompilationTest(
            $$"""
            using Foam;
            using System.Threading.Tasks;
            namespace Library;

            [StepContract([])]
            public sealed record Wrapper(IStep<int> Body, int Tag) : IStep<int>
            {
                private static readonly Plan<Wrapper, int> s_plan = new(
                    PlanNode.LeafAsync<Wrapper, int>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;

                private ValueTask<Result<int>> Execute(StepContext context) => Body.RunAsync(context);
            }

            public static class UserExtensions
            {
                [StepFactory]
                public static Wrapper {{name}}(this IStep<int> body, int tag) => new(body, tag);
            }
            """,
            "Library").Run();
        library.AssertValid();
        var test = new CompilationTest(
            $$"""
            using Foam;
            using Library;

            [Step] public sealed partial record Read
            {
                private IStep<int> Execute() => Flow.Ok(1).{{name}}(2);
            }
            """,
            reference: library.EmitReference(metadataOnly: true));

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(diagnostics, issue => issue.Id == "FOAM206");
        Assert.Contains($"not 'Foam operation {name}'", issue.GetMessage(), StringComparison.Ordinal);
        Assert.Equal(
            $"Flow.Ok(1).{name}",
            issue
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(issue.Location.SourceSpan));
    }

    [Theory]
    [InlineData("internal static IStep<int> Load(int id) => Flow.Ok(id);", "Load(Id)", "Projects.S.Load")]
    [InlineData("internal static IStep<int> Load(int id) => Flow.Ok(id);", "Flow.Ok(Id).Then(Load)", "Projects.S.Load")]
    [InlineData("internal static IStep<int> Keep(int id) => Flow.Ok(id);", "Keep(Id)", "Projects.S.Keep<T>")]
    [InlineData("", "Make(Id).Then(Load => Load(Id))", "Projects.S.Load")]
    [InlineData("internal static IStep<int> Ok(int id) => Load(id);", "Ok(Id)", "Foam operation Ok")]
    public async Task Analyze_Should_NameTheIntendedTarget_When_TheCompositionHidesIt(
        string member,
        string body,
        string expected)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System;
            using Foam;
            using static Foam.Flow;
            using static Projects.SExtensions;
            namespace Projects;

            public static partial class S
            {
                [Step] public sealed partial record Load(int Id)
                {
                    private int Execute() => Id;
                }

                [Step] public sealed partial record Keep<T>(T Value)
                {
                    private T Execute() => Value;
                }

                [Step] public sealed partial record Make(int Id)
                {
                    private Func<int, IStep<int>> Execute() => id => Flow.Ok(id);
                }
            }

            [Step] public sealed partial record Preview(int Id)
            {
                {{member}}
                private IStep<int> Execute() => {{body}};
            }
            """);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        var issue = Assert.Single(diagnostics, static issue => issue.Id == "FOAM206");
        Assert.Contains($"', not '{expected}'. Qualify", issue.GetMessage(), StringComparison.Ordinal);
    }
}
