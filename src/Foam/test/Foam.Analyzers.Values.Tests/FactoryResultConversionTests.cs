using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class FactoryResultConversionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_ReportOnlyTheArgument_When_AFactoryOverloadAcceptsAResult(bool referenced)
    {
        // arrange
        const string factories = """
            using Foam;
            using static Foam.Flow;

            namespace ObjectInputs
            {
                public static partial class S
                {
                    [Step] public sealed partial record Measure(object Input)
                    {
                        private int Execute() => 1;
                    }
                }
            }

            namespace ResultInputs
            {
                public static partial class S
                {
                    [Step] public sealed partial record Measure(Result<int> Input)
                    {
                        private int Execute() => 2;
                    }
                }
            }

            namespace Reads
            {
                public static partial class S
                {
                    [Step] public sealed partial record Load(int Id)
                    {
                        private int Execute() => Id;
                        CONVERSION
                    }
                }
            }
            """;
        const string source = """
            using Foam;
            using static ObjectInputs.SExtensions;
            using static Reads.SExtensions;
            using static ResultInputs.SExtensions;

            namespace App;

            [Step] public sealed partial record Run(int Id)
            {
                private IStep<int> Execute() => Measure(Load(Id));
            }
            """;

        // act
        var baseline = Compile("public static explicit operator Result<int>(Load input) => Ok(input.Id);");
        var after = Compile("");
        var beforeIssues = await baseline.AnalyzeAsync();
        var afterIssues = await after.AnalyzeAsync();

        // assert
        baseline.AssertValid();
        Assert.DoesNotContain(
            after.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static issue =>
                issue.Severity == DiagnosticSeverity.Error && issue.Location.SourceTree?.FilePath == "Steps.cs");
        Assert.Empty(beforeIssues);
        Assert.Equal(("ObjectInputs", "ResultInputs"), (BoundNamespace(baseline), BoundNamespace(after)));
        var issue = Assert.Single(afterIssues);
        var tree = issue.Location.SourceTree!;
        var argument = tree.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan);
        Assert.Equal(("FOAM205", "Steps.cs", "Load(Id)"), (issue.Id, tree.FilePath, argument));

        RunResult Compile(string conversion)
        {
            var declarations = factories.Replace("CONVERSION", conversion, StringComparison.Ordinal);
            var reference = referenced
                ? new CompilationTest(declarations, "FactoryLibrary", withImplementationOutput: true)
                    .Run()
                    .EmitReference()
                : null;
            var test = new CompilationTest(source, reference: reference, withImplementationOutput: true);
            if (!referenced)
            {
                test.Add(declarations, "Factories.cs");
            }
            return test.Run(allowAuthoredErrors: true);
        }

        static string? BoundNamespace(RunResult run)
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var tree = run.Output.SyntaxTrees.Single(static tree => tree.FilePath == "Steps.cs");
            var model = run.Output.GetSemanticModel(tree);
            var call = tree.GetRoot(cancellationToken)
                .DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .Single(static call => call.Expression.ToString() == "Measure");
            return model.GetSymbolInfo(call, cancellationToken).Symbol?.ContainingNamespace.ToDisplayString();
        }
    }
}
