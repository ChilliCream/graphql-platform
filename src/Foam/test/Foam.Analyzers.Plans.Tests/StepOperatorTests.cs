using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class StepOperatorTests
{
    [Fact]
    public async Task Generate_Should_RejectOperators_When_StepsAreShifted()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using static Foam.Flow;
            using static Steps;

            [Step] public partial record First
            {
                private Result<int> Execute() => Ok(1);
            }

            [Step] public partial record Second
            {
                private Result<int> Execute() => Ok(2);
            }

            [Step] public partial record Both
            {
                private IStep<int> Execute() => First() >> Second();
            }
            """);

        // act
        var run = test.Run();
        var compilerDiagnostics = run.Output.GetDiagnostics(TestContext.Current.CancellationToken);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Contains(compilerDiagnostics, diagnostic => diagnostic.Id == "CS0019"
            && diagnostic.Location.SourceTree is { } tree && run.Input.SyntaxTrees.Contains(tree));
        Assert.DoesNotContain(compilerDiagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error
            && diagnostic.Location.SourceTree is { } tree && !run.Input.SyntaxTrees.Contains(tree));
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Id is "CS8785" or "AD0001");
    }
}
