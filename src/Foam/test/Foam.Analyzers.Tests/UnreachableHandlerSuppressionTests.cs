using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class UnreachableHandlerSuppressionTests
{
    [Theory]
    [InlineData("pragma")]
    [InlineData("editorconfig")]
    [InlineData("attribute")]
    public void Generate_Should_SuppressFOAM309_When_TheAuthoredSiteIsSuppressed(string suppression)
    {
        // arrange
        const string call = "Ok(1).OrElse(_ => Ok(2))";
        const string imports = "using Foam;\nusing static Foam.Flow;\n";
        var test = new CompilationTest(
            imports
                + $$"""
                {{(suppression == "pragma" ? "#pragma warning disable FOAM309" : "")}}
                {{(
                    suppression == "attribute"
                        ? "[System.Diagnostics.CodeAnalysis.SuppressMessage(\"Foam\", \"FOAM309\")]"
                        : "")}}
                [Step] public partial record Read
                {
                    private IStep<int> Execute() => {{call}};
                }
                """);
        test.Add(
            imports
                + $$"""
                [Step] public partial record Other
                {
                    private IStep<int> Execute() => {{call}};
                }
                """,
            "Other.cs");
        if (suppression == "editorconfig")
        {
            // Roslyn uses this provider for per-file dotnet_diagnostic.FOAM309.severity = none.
            test.SetOptions(test.Compilation.Options.WithSyntaxTreeOptionsProvider(new FileWarningOptions()));
        }

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics, static diagnostic => !diagnostic.IsSuppressed);
        Assert.Equal("FOAM309", issue.Id);
        var tree = run.Input.SyntaxTrees.Single(static tree => tree.FilePath == "Other.cs");
        Assert.Same(tree, issue.Location.SourceTree);
        Assert.Equal(call, tree.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
    }

    private sealed class FileWarningOptions : SyntaxTreeOptionsProvider
    {
        public override GeneratedKind IsGenerated(SyntaxTree tree, CancellationToken cancellationToken)
            => GeneratedKind.Unknown;

        public override bool TryGetDiagnosticValue(
            SyntaxTree tree,
            string diagnosticId,
            CancellationToken cancellationToken,
            out ReportDiagnostic severity)
        {
            severity = ReportDiagnostic.Suppress;
            return tree.FilePath == "Steps.cs" && diagnosticId == "FOAM309";
        }

        public override bool TryGetGlobalDiagnosticValue(
            string diagnosticId,
            CancellationToken cancellationToken,
            out ReportDiagnostic severity)
        {
            severity = ReportDiagnostic.Default;
            return false;
        }
    }
}
