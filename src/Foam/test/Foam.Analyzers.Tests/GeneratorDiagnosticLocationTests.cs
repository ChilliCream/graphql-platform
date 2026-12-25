using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Tests;

public class GeneratorDiagnosticLocationTests
{
    [Fact]
    public void Generate_Should_ReportFOAM507InTheAuthoredTree_When_RecoveryHandlesAnOpenChild()
    {
        // arrange
        const string expression = "Child.MapError(e => e switch { string => e, _ => new object() })";
        var test = CreateTest($$"""
            [Step] public partial record Wrap(IStep<int> Child)
            {
                private IStep<int> Execute() => {{expression}};
            }
            """, "FOAM507");

        // act
        var run = test.Run();

        // assert
        AssertAuthoredWarning(run, "FOAM507", expression);
    }

    [Theory]
    [InlineData("string", "Result<int>", "Ok(1)", "Read")]
    [InlineData("int", "Result<int>", "Error(new Missing())", "Read")]
    [InlineData("int", "IStep<int>", "Steps.Load()", "Read")]
    [InlineData("Read.Result", "IStep<int>", "new Handwritten()", "Read")]
    public void Generate_Should_ReportFOAM601InTheAuthoredTree_When_AResponseIsIncompatible(
        string response, string result, string expression, string site)
    {
        // arrange
        var test = CreateTest($$"""
            public record Missing;
            public sealed record Handwritten : IStep<int>
            {
                private static readonly Plan<Handwritten, int> s_plan = new(
                    PlanNode.LeafAsync<Handwritten, int>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;

                private System.Threading.Tasks.ValueTask<Result<int>> Execute(StepContext context) => new(Ok(1));
            }
            [Step] public partial record Load
            {
                private Result<int> Execute() => Error(new Missing());
            }
            [Step] public partial record Read : IQuery<{{response}}>
            {
                private {{result}} Execute() => {{expression}};
            }
            """, "FOAM601");

        // act
        var run = test.Run();

        // assert
        AssertAuthoredWarning(run, "FOAM601", site);
    }

    private static void AssertAuthoredWarning(RunResult run, string id, string site)
    {
        var authored = run.Input.SyntaxTrees.Single(tree => tree.FilePath == "Authored.cs");
        var text = authored.GetText(TestContext.Current.CancellationToken);
        var source = text.ToString();
        var start = site == "Read" ? source.IndexOf("record Read", StringComparison.Ordinal) + "record ".Length
            : source.IndexOf(site, StringComparison.Ordinal);
        var span = new TextSpan(start, site.Length);
        var raw = Assert.Single(run.Result.Diagnostics, issue => issue.Id == id);
        Assert.Equal(span, raw.Location.SourceSpan);
        Assert.Equal(authored.GetLineSpan(span), raw.Location.GetLineSpan());
        var effective = Assert.Single(CompilationWithAnalyzers.GetEffectiveDiagnostics([raw], run.Output));
        Assert.Equal(DiagnosticSeverity.Warning, effective.Severity);
        Assert.Same(authored, effective.Location.SourceTree);
    }

    private sealed class FileSeverity(string id) : SyntaxTreeOptionsProvider
    {
        public override GeneratedKind IsGenerated(SyntaxTree tree, CancellationToken cancellationToken)
            => GeneratedKind.Unknown;

        public override bool TryGetDiagnosticValue(SyntaxTree tree, string diagnosticId, CancellationToken cancellationToken,
            out ReportDiagnostic severity)
        {
            severity = ReportDiagnostic.Warn;
            return tree.FilePath == "Authored.cs" && diagnosticId == id;
        }

        public override bool TryGetGlobalDiagnosticValue(string diagnosticId, CancellationToken cancellationToken,
            out ReportDiagnostic severity)
        {
            severity = ReportDiagnostic.Default;
            return false;
        }
    }

    private static CompilationTest CreateTest(string source, string id)
    {
        var test = new CompilationTest("internal class Unrelated;", withMocha: true);
        test.Add("""
            using Foam;
            using Mocha.Mediator;
            using static Foam.Flow;

            """ + source, "Authored.cs");
        test.SetOptions(test.Compilation.Options.WithSyntaxTreeOptionsProvider(new FileSeverity(id)));
        return test;
    }
}
