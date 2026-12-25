using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public class ImportedErrorNameTests
{
    [Theory]
    [InlineData("private", false, false)]
    [InlineData("protected", true, true)]
    [InlineData("protected", true, false)]
    [InlineData("private protected", true, true)]
    public void Generate_Should_NameTheErrorAtTheCall_When_AnImportedErrorIsInaccessible(
        string access, bool baseType, bool derivedCaller)
    {
        // arrange
        var error = $"{access} sealed record Oops(int Id);";
        // A legacy producer could expose errors that the current generator rejects.
        var producer = new CompilationTest(
            $$"""
            using Foam;
            namespace Library;
            {{(baseType ? $"public abstract record Base {{ {error} }}" : "")}}
            [StepContract(typeof(Oops))]
            public record Load(int X) : {{(baseType ? "Base, " : "")}}IStep<int>
            {
                {{(baseType ? "" : error)}}

                private static readonly Plan<Load, int> s_plan = new(
                    PlanNode.LeafAsync<Load, int>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;

                private System.Threading.Tasks.ValueTask<Result<int>> Execute(StepContext context)
                    => new(X > 5 ? Flow.Error(new Oops(X)) : Flow.Ok(X));
            }
            public static class Steps
            {
                [StepFactory] public static Load Load(int x) => new(x);
            }
            """,
            "Producer").Run();
        producer.AssertValid();
        var test = new CompilationTest($$"""
            using Foam;
            [Step] public partial record Read {{(derivedCaller ? ": Library.Base" : "")}}
            {
                private IStep<int> Execute() => Library.Steps.Load(7).Map(x => x + 1);
            }
            """, reference: producer.EmitReference());

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM222", issue.Id);
        var tree = Assert.Single(run.Input.SyntaxTrees, tree => tree.FilePath == issue.Location.GetLineSpan().Path);
        Assert.Equal("Library.Steps.Load(7)", tree.GetText(TestContext.Current.CancellationToken)
            .ToString(issue.Location.SourceSpan));
        Assert.Contains($"inaccessible type 'global::Library.{(baseType ? "Base" : "Load")}.Oops'", issue.GetMessage());
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
    }
}
