namespace Foam.Analyzers.Tests;

public sealed class RecursiveResourceTests
{
    private const string ResourceSteps = """
        using Foam;
        using static Foam.Flow;
        namespace Recursion;

        public record E1;
        public static partial class S
        {
            [Step] public partial record End(int V) { private Result<int> Execute() => Ok(V); }
            [Step] public partial record Clean(int V) { private Unit Execute() => default; }
        }

        """;

    [Fact]
    public void Link_Should_ReportOnlySpin_When_AWrapperAcquiresItsRecursiveChild()
    {
        // arrange: Y10U. TU has a reachable release and body, including its error.
        var test = new CompilationTest(
            ResourceSteps
                + """
                [Step] public partial record LWU(IStep<int> Child)
                {
                    private IStep<int> Execute() => Using(Child, v => v >= 0 ? Ok(v) : Error(new E1()), v => S.Clean(v));
                }
                [Step] public partial record SpinU(int D) { private IStep<int> Execute() => new LWU(new SpinU(D + 1)); }
                [Step] public partial record TU(int N)
                {
                    private IStep<int> Execute() => N == 0 ? S.End(-1) : new LWU(new TU(N - 1));
                }
                """);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM203", issue.Id);
        Assert.Equal("Recursion.SpinU", issue.Properties["foam.step"]);
        var step = run.Output.GetTypeByMetadataName("Recursion.TU")!;
        var error = Assert.Single(step.GetTypeMembers("Error"));
        Assert.Contains(error.GetUnionCaseFactories().SelectMany(c => c.Parameters), p => p.Type.Name == "E1");
        Assert.Contains(run.Result.GeneratedSources, source => source.HintName == "Foam.PlanNodes.Recursion.TU.0.g.cs");
    }

    [Fact]
    public void Link_Should_ReportEndlessMembers_When_AUsingCannotAcquireItsResource()
    {
        // arrange: Y18. Neither an Ok nor a Fail body can manufacture an exit.
        var test = new CompilationTest(
            ResourceSteps
                + """
                [Step] public partial record SpinA(int D)
                {
                    private IStep<int> Execute() => Using(new SpinA(D + 1), v => Ok(v), v => S.Clean(v));
                }
                [Step] public partial record SpinB(int D)
                {
                    private IStep<int> Execute() => Using(new SpinB(D + 1), v => v >= 0 ? Ok(v) : Error(new E1()), v => S.Clean(v));
                }
                [Step] public partial record TA(int N)
                {
                    private IStep<int> Execute() => N == 0 ? S.End(3) : Using(new TA(N - 1), v => Ok(v), v => S.Clean(v));
                }
                """);

        // act
        var run = test.Run();

        // assert
        Assert.All(run.GeneratorDiagnostics, issue => Assert.Equal("FOAM203", issue.Id));
        Assert.Equal(
            ["Recursion.SpinA", "Recursion.SpinB"],
            run.GeneratorDiagnostics.Select(issue => issue.Properties["foam.step"]).Order(StringComparer.Ordinal));
        Assert.Contains(run.Result.GeneratedSources, source => source.HintName == "Foam.PlanNodes.Recursion.TA.0.g.cs");
    }

    [Fact]
    public void Link_Should_RejectRecursion_When_ReleaseNeverReturns()
    {
        // arrange: Z01
        var test = new CompilationTest(
            ResourceSteps
                + """
                public static partial class S
                {
                    [Step] public partial record Spin(int D)
                    {
                        private IStep<Unit> Execute() => Using(S.End(D), v => Ok(), v => S.Spin(v + 1));
                    }
                }
                """);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal(("FOAM203", "Recursion.S.Spin"), (issue.Id, issue.Properties["foam.step"]));
    }

    [Theory]
    [InlineData("new Work(D).Finally(new Peer(D + 1))")]
    [InlineData("Using(S.End(D), v => new Work(v), v => new Peer(v + 1))")]
    public void Link_Should_NotExposeAProtectedFailure_When_TheFinalizerNeverReturns(string expression)
    {
        // arrange: Z02 / Z04. The recovery cannot let the finalizer return: it depends on the finalizer returning first.
        var test = new CompilationTest(
            ResourceSteps
                + $$"""
                [Step] public partial record Work(int V)
                {
                    private Result<Unit> Execute() => V > 0 ? Ok() : Error(new E1());
                }
                [Step] public partial record Spin(int D)
                {
                    private IStep<Unit> Execute() => {{expression}};
                }
                [Step] public partial record Peer(int D)
                {
                    private IStep<Unit> Execute() => new Spin(D).OrElse(error => error switch { E1 => Ok(), _ => error });
                }
                """);

        // act
        var run = test.Run();

        // assert
        Assert.All(run.GeneratorDiagnostics, issue => Assert.Equal("FOAM203", issue.Id));
        Assert.Equal(
            ["Recursion.Peer", "Recursion.Spin"],
            run.GeneratorDiagnostics.Select(issue => issue.Properties["foam.step"]).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Link_Should_RejectOnlyTheRelease_When_AcquireCanFail()
    {
        // arrange: acquire can fail without entering the release. If it succeeds, the body still runs.
        var test = new CompilationTest(
            ResourceSteps
                + """
                public record AcquireError;
                [Step] public partial record Acquire(int V)
                {
                    private Result<int> Execute() => V > 0 ? Ok(V) : Error(new AcquireError());
                }
                [Step] public partial record Spin(int D)
                {
                    private IStep<Unit> Execute() => Using(new Acquire(D), v => Ok(), v => new Peer(v + 1));
                }
                [Step] public partial record Peer(int D)
                {
                    private IStep<Unit> Execute() => new Spin(D).Then(_ => new Peer(D + 1))
                        .OrElse(error => new Peer(D + 1));
                }
                """);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM203", issue.Id);
        Assert.Equal("Recursion.Peer", issue.Properties["foam.step"]);
        var step = run.Output.GetTypeByMetadataName("Recursion.Spin")!;
        var error = Assert.Single(step.GetTypeMembers("Error"));
        Assert.Equal(
            ["AcquireError"],
            error.GetUnionCaseFactories().SelectMany(c => c.Parameters).Select(p => p.Type.Name));
    }

    [Fact]
    public void Link_Should_ReportEndlessCleanup_When_TheCleanupCannotReturnItsOwnProtectedFailure()
    {
        // arrange: Z03. The candidate reported FOAM503 for a failure that cannot escape the recursive call.
        var test = new CompilationTest(
            ResourceSteps
                + """
                [Step] public partial record Work(int V)
                {
                    private Result<Unit> Execute() => V > 0 ? Ok() : Error(new E1());
                }
                [Step] public partial record Spin(int V)
                {
                    private IStep<Unit> Execute() => new Work(V).Finally(new Spin(V + 1));
                }
                """);

        // act
        var issue = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM203", issue.Id);
        Assert.Equal("Recursion.Spin", issue.Properties["foam.step"]);
    }

    [Fact]
    public void Link_Should_ReportFallibleCleanup_When_ARecursiveFinalizerCanActuallyFail()
    {
        // Baseline guard: a failure independently reachable in the cleanup still gives FOAM503.
        var test = new CompilationTest(
            ResourceSteps
                + """
                [Step] public partial record Spin(int D)
                {
                    private IStep<Unit> Execute() => D <= 0 ? Error(new E1()) : Ok().Finally(new Spin(D - 1));
                }
                """);

        // act
        var issue = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM503", issue.Id);
        Assert.Equal("Recursion.Spin", issue.Properties["foam.step"]);
    }

    [Fact]
    public void Link_Should_ReportEndlessCleanup_When_AFinallyCannotFinish()
    {
        // arrange
        var test = new CompilationTest(
            ResourceSteps
                + """
                [Step] public partial record Spin { private IStep<Unit> Execute() => Ok().Finally(new Spin()); }
                """);

        // act
        var issue = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM203", issue.Id);
        Assert.Equal("Recursion.Spin", issue.Properties["foam.step"]);
    }
}
