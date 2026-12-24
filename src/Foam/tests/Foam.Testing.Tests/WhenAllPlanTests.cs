namespace Foam.Testing.Tests;

public sealed class WhenAllPlanTests
{
    [Fact]
    public async Task VisitorCanMoveSequentialCallsIntoWhenAllWithoutChangingTheirOuterReads()
    {
        var outer = PlanNode.Parameter<int>("outer");
        var unused = PlanNode.Parameter<int>("unused");
        var first = PlanNode.CallAsync<Unit, Read, int>((ref _, scope) => new(scope.Get(outer)), [outer]);
        var second = PlanNode.CallAsync<Unit, Read, int>((ref _, scope) => new(scope.Get(outer) * 2), [outer]);
        var sequential = PlanNode.Then(first, PlanNode.Lambda(unused, second));
        var plan = PlanNode.Then(PlanNode.Ok<Unit, int>(7), PlanNode.Lambda(outer, sequential));

        var visitor = new Parallelize(sequential);
        var rewritten = Assert.IsType<ThenNode<Unit, int, int>>(visitor.Visit(plan));
        var parallel = Assert.IsType<MapNode<Unit, (int, int), int>>(rewritten.Continuation.Body);
        var group = Assert.IsType<WhenAllNode<Unit, int, int>>(parallel.Source);

        Assert.Same(first, group.First);
        Assert.Same(second, group.Second);
        var root = default(Unit);
        Assert.Equal(14, (await PlanNode.RunAsync(plan, root)).Value);
        Assert.Equal(14, (await PlanNode.RunAsync(rewritten, default)).Value);
        Assert.Same(rewritten, new IdentityVisitor().Visit(rewritten));
    }

    [Fact]
    public async Task DefaultVisitorReachesAllBranchesAndPreservesGroupLocation()
    {
        var location = new SourceLocation("Parallel.cs", 3, 5);
        var leaf = PlanNode.Ok<Unit, int>(1);
        var group = PlanNode.WhenAll(leaf, leaf, leaf, leaf, location);

        var visitor = new ReplaceOne();
        var rewritten = Assert.IsType<WhenAllNode<Unit, int, int, int, int>>(visitor.Visit(group));

        Assert.Equal(location, rewritten.Location);
        Assert.Equal((2, 2, 2, 2), (await PlanNode.RunAsync(rewritten, default)).Value);
        Assert.Equal((1, 1, 1, 1), (await PlanNode.RunAsync(group, default)).Value);
    }

    [Fact]
    public void ValidationFindsAnUnboundReadInTheLastBranch()
    {
        var unbound = PlanNode.Parameter<int>("unbound");
        var leaf = PlanNode.Ok<Request, int>(1);
        var reader = PlanNode.Ok<Request, int>((ref _, scope) => scope.Get(unbound), parametersRead: [unbound]);
        var group = PlanNode.WhenAll(leaf, leaf, leaf, reader);

        var error = Assert.Throws<InvalidOperationException>(() => new Plan<Request, (int, int, int, int)>(group));
        Assert.Equal("FOAM920", error.Data["foam.code"]);
        Assert.Contains("'unbound'", error.Message);
    }

    private sealed class IdentityVisitor : PlanVisitor;

    private sealed record Request : IStep<(int, int, int, int)>
    {
        private static readonly Plan<Request, (int, int, int, int)> s_plan = new(
            PlanNode.LeafAsync<Request, (int, int, int, int)>(
                static (ref _, context) => Execute(context),
                CallContract.Empty,
                []));

        IPlan<(int, int, int, int)> IStep<(int, int, int, int)>.Plan => s_plan;

        private static ValueTask<Result<(int, int, int, int)>> Execute(StepContext context)
            => throw new NotSupportedException();
    }

    private sealed class ReplaceOne : PlanVisitor
    {
        protected override PlanNode VisitOk<TRoot, TResult>(OkNode<TRoot, TResult> node)
            => node is OkNode<Unit, int> ? PlanNode.Ok<Unit, int>(2) : base.VisitOk(node);
    }

    private sealed class Parallelize(ThenNode<Unit, int, int> sequential) : PlanVisitor
    {
        protected override PlanNode VisitThen<TRoot, TSource, TResult>(ThenNode<TRoot, TSource, TResult> node)
        {
            if (!ReferenceEquals(node, sequential))
            {
                return base.VisitThen(node);
            }

            var group = PlanNode.WhenAll(sequential.Source, sequential.Continuation.Body);
            var tuple = PlanNode.Parameter<(int, int)>("pair");
            return PlanNode.Map(
                group,
                PlanNode.Lambda(
                    tuple,
                    PlanNode.Ok<Unit, int>((ref _, scope) => scope.Get(tuple).Item2, parametersRead: [tuple])));
        }
    }

    private sealed record Read(int Value) : IStep<int>
    {
        private static readonly Plan<Read, int> s_plan = new(
            PlanNode.LeafAsync<Read, int>(
                static (ref step, context) => new(step.Execute(context)),
                CallContract.Empty,
                [],
                isSynchronous: true));

        IPlan<int> IStep<int>.Plan => s_plan;

        public Result<int> Execute(StepContext context) => Flow.Ok(Value);
    }
}
