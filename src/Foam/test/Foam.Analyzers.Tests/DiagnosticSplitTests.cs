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
                internal static IStep<int> Helper() => Flow.Ok(1);
                internal static IStep<int> Work(int value) => Flow.Ok(value);
                internal static IStep<Unit> Release(int value) => Flow.Ok();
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

    [Theory]
    [InlineData("Steps")]
    [InlineData("StepExtensions")]
    public void Generate_Should_AcceptTheName_When_ATopLevelStepUsesIt(string name)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            namespace App;

            [Step] public sealed partial record {{name}}(IStep<int> Child)
            {
                private IStep<int> Execute() => Child;
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal([name], run.Output.Assembly.GlobalNamespace.GetNamespaceMembers().Single(ns => ns.Name == "App")
            .GetTypeMembers().Select(static type => type.Name));
    }
}
