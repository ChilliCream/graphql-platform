using static Foam.Flow;

namespace Foam.Testing.Tests;

public sealed class PlanParityRewriteTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task CompareAsync_Should_MatchAfterReplacement_When_EachLeafIsReplacedByAnEquivalentLeaf(int index)
    {
        // arrange
        var leaves = new[] { Leaf(2), Leaf(3) };
        var children = new[] { Compile(leaves[0], 2), Compile(leaves[1], 3) };
        var left = PlanNode.Call<Request, Request, int>(static (ref request, _) => request, children[0]);
        var right = PlanNode.Call<Request, Request, int>(static (ref request, _) => request, () => children[1]);
        var a = PlanNode.Parameter<int>("a");
        var b = PlanNode.Parameter<int>("b");
        var add = PlanNode.Ok<Request, int>((ref _, scope) => scope.Get(a) + scope.Get(b),
            parametersRead: [a, b]);
        var root = PlanNode.Then(left, PlanNode.Lambda(a, PlanNode.Then(right, PlanNode.Lambda(b, add))));
        var plan = new Plan<Request, int>(
            root.WithCompiledAsync(
                static (ref request, context) =>
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    request.Methods.Add(0);
                    return new(Ok(RunLeaf(request, context, 2).Value + RunLeaf(request, context, 3).Value));
                }));
        var value = index + 2;
        var runs = new List<Request>();

        // act
        var original = await StepRuntime.Default.ExecuteAsync(plan, new Request(), default);
        var rewritten = plan.Replace(leaves[index], Leaf(value));
        var actual = await StepRuntime.Default.ExecuteAsync(rewritten, new Request(), default);
        var report = await PlanParity.CompareAsync(
            rewritten,
            () =>
            {
                var request = new Request();
                runs.Add(request);
                return new(request, default) { EventSnapshot = () => request.Events };
            });

        // assert
        Assert.Equal(5, original.Value);
        Assert.Equal(original.Value, actual.Value);
        Assert.False(report.HasCompiledRoot);
        report.EnsureEquivalent();
        Assert.Equal([index == 0 ? 3 : 2], runs[0].Methods);
        Assert.Empty(runs[1].Methods);
        Assert.All(runs, run => Assert.Equal(["call 2", "call 3"], run.Events));

        static PlanNode<Request, int> Compile(PlanNode<Request, int> node, int value)
        {
            var result = PlanNode.Parameter<int>("child result");
            return PlanNode.Then(node, PlanNode.Lambda(result,
                PlanNode.Ok<Request, int>((ref _, scope) => scope.Get(result), parametersRead: [result])))
                .WithCompiledAsync((ref request, context) => new(RunLeaf(request, context, value)));
        }

        static PlanNode<Request, int> Leaf(int value)
            => PlanNode.CallAsync<Request, ConstantLeaf, int>((ref request, _) => new(request, value));
    }

    private static Result<int> RunLeaf(Request request, StepContext context, int value)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        request.Methods.Add(value);
        return new ConstantLeaf(request, value).Execute();
    }

    private sealed class Request : IStep<int>
    {
        private static readonly Plan<Request, int> s_plan = new(
            PlanNode.LeafAsync<Request, int>(static (ref _, context) => Execute(context), CallContract.Empty, []));

        IPlan<int> IStep<int>.Plan => s_plan;

        public List<int> Methods { get; } = [];

        public List<string> Events { get; } = [];

        private static ValueTask<Result<int>> Execute(StepContext context) => throw new NotSupportedException();
    }

    private sealed class ConstantLeaf(Request request, int value) : IStep<int>
    {
        private static readonly Plan<ConstantLeaf, int> s_plan = new(
            PlanNode.LeafAsync<ConstantLeaf, int>(
                static (ref step, _) => new(step.Execute()),
                CallContract.Empty,
                [],
                isSynchronous: true));

        IPlan<int> IStep<int>.Plan => s_plan;

        public Result<int> Execute()
        {
            request.Events.Add($"call {value}");
            return Ok(value);
        }
    }
}
