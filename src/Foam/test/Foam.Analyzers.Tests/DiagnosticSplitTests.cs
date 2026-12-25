namespace Foam.Analyzers.Tests;

public sealed class DiagnosticSplitTests
{
    [Theory]
    [InlineData("Helper()", "FOAM212")]
    [InlineData("Dynamic", "FOAM213")]
    [InlineData("Flow.Using(Flow.Ok(1), Work)", "FOAM510")]
    [InlineData("Flow.Using(Flow.Ok(1), value => Work(value), Release)", "FOAM510")]
    [InlineData("Flow.Provide(Flow.Ok(1), default, Cancel)", "FOAM511")]
    [InlineData("from value in Flow.Ok(1) orderby value select value", "FOAM219")]
    public void Generate_Should_IdentifyTheCause_When_APlanExpressionCannotBeLifted(string expression, string id)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using System.Threading;

            [Step]
            public partial record Bad(dynamic Dynamic)
            {
                private static IStep<int> Helper() => Flow.Ok(1);
                private static IStep<int> Work(int value) => Flow.Ok(value);
                private static IStep<Unit> Release(int value) => Flow.Ok();
                private static Failure Cancel() => Flow.Error("cancelled");
                private IStep<int> Execute() => {{expression}};
            }
            """);

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics, issue => issue.Id == id);
        Assert.Equal("docs/diagnostics/" + id.ToLowerInvariant() + ".md", diagnostic.Properties["foam.docs"]);
    }

    [Fact]
    public void Generate_Should_ReportTheNestingLimit_When_APlanExceedsTheAnalysisDepth()
    {
        // arrange
        var expression = string.Concat(Enumerable.Repeat("true ? ", 130)) + "Flow.Ok(0)"
            + string.Concat(Enumerable.Repeat(" : Flow.Ok(1)", 130));
        var test = new CompilationTest($$"""
            using Foam;
            [Step] public partial record Bad { private IStep<int> Execute() => {{expression}}; }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Contains(run.GeneratorDiagnostics, issue => issue.Id == "FOAM218");
    }

    [Fact]
    public void Generate_Should_ReportTheReservedTypeName_When_ARecordIsNamedSteps()
    {
        // arrange
        var test = new CompilationTest("using Foam; [Step] public partial record Steps { private Result<int> Execute() => Flow.Ok(1); }");

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM108", Assert.Single(run.GeneratorDiagnostics).Id);
    }
}
