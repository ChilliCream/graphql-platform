namespace Foam.Analyzers.Tests;

public sealed class RecursiveMessageTests
{
    [Fact]
    public async Task Generate_Should_ReportFOAM601_When_ARecursiveMessagePeerRunsAHandwrittenStep()
    {
        // arrange: the message sees the open error source only through the group's preceding round.
        var test = new CompilationTest(
            """
            using System.Threading.Tasks;
            using Foam;
            using Mocha.Mediator;
            using static Foam.Flow;
            namespace Recursion;

            public record Missing;
            public sealed record Handwritten : IStep<int>
            {
                private static readonly Plan<Handwritten, int> s_plan = new(
                    PlanNode.LeafAsync<Handwritten, int>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;

                private ValueTask<Result<int>> Execute(StepContext context) => new(Error(new Missing()));
            }
            [Step] public partial record Read(int Depth) : IQuery<Read.Result>
            {
                private IStep<int> Execute() => Steps.Peer(Depth);
            }
            [Step] public partial record Peer(int Depth)
            {
                private IStep<int> Execute() => Depth == 0 ? new Handwritten() : Steps.Read(Depth - 1);
            }
            """,
            withMocha: true);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal("FOAM601", issue.Id);
        Assert.Contains("Handle every error of 'Steps.Peer(Depth)'", issue.GetMessage());
        Assert.Null(run.Output.GetTypeByMetadataName("Recursion.Read+Handler"));
    }
}
