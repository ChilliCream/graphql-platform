using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.Testing.Tests;

public sealed class ParallelForEachPlanTests
{
    [Fact]
    public async Task Replace_Should_ReachTheBodyCall_When_ThePlanContainsParallelForEach()
    {
        // arrange
        var plan = CreatePlan();

        // act
        var rewritten = plan.ReplaceAsync<ReadItem, ReadItem, int>(static step => new(step.Value + 10));

        // assert
        Assert.Equal([13, 11, 12], (await RunAsync(rewritten)).Value);
        Assert.Equal([3, 1, 2], (await RunAsync(plan)).Value);
        var before = (ParallelForEachNode<Request, int, int>)plan.Root;
        var after = (ParallelForEachNode<Request, int, int>)rewritten.Root;
        Assert.Same(before.Source, after.Source);
        Assert.Same(before.MaxDegreeOfParallelism, after.MaxDegreeOfParallelism);
    }

    [Fact]
    public async Task ReplaceAsync_Should_ReachTheBodyCall_When_ThePlanContainsParallelForEach()
    {
        // arrange
        var plan = CreatePlan();

        // act
        var rewritten = plan.ReplaceAsync<ReadItem, ReadLater, int>(static step => new(step.Value * 2));
        var result = await RunAsync(rewritten);

        // assert
        Assert.Equal([6, 2, 4], result.Value);
    }

    [Fact]
    public void ToText_Should_PrintTheNodeAndItemRead_When_ThePlanContainsParallelForEach()
    {
        // arrange
        var plan = CreatePlan();

        // act
        var text = plan.ToText();

        // assert
        Assert.Equal(
            $"ParallelForEach\n  Ok\n  Ok\n  Lambda\n    Parameter item: System.Int32\n    Call {typeof(ReadItem)} (reads: item)\n",
            text);
    }

    [Fact]
    public async Task Rewrite_Should_ReturnTheSameResult_When_AVisitorTurnsAForEachIntoThisNode()
    {
        // arrange
        var item = PlanNode.Parameter<int>("item");
        var read = PlanNode.CallAsync<Request, ReadItem, int>((ref _, scope) => new(scope.Get(item)), [item]);
        var plan = new Plan<Request, ImmutableArray<int>>(
            PlanNode.ForEach(PlanNode.Ok<Request, IEnumerable<int>>(new[] { 3, 1, 2 }), PlanNode.Lambda(item, read)));

        // act
        var rewritten = plan.Rewrite(new Overlap());

        // assert
        Assert.IsType<ParallelForEachNode<Request, int, int>>(rewritten.Root);
        var original = await StepRuntime.Default.RunAsync(plan, new Request(), default);
        Assert.Equal(original.Value, (await RunAsync(rewritten)).Value);
    }

    [Fact]
    public void Validate_Should_ReportServicesOfTheBody_When_ThePlanContainsParallelForEach()
    {
        // arrange
        var plan = CreatePlan(new CallContract { Services = [typeof(NeededService)] });

        // act
        var validation = plan.Validate(new MissingServices());

        // assert
        var missing = Assert.Single(validation.MissingServices);
        Assert.Equal(typeof(NeededService), missing.ServiceType);
        Assert.Equal(typeof(ReadItem), Assert.Single(missing.Steps).StepType);
        Assert.Empty(validation.UncheckedSteps);
    }

    [Fact]
    public void Update_Should_KeepTheLocationAndCollectResults_When_TheLimitChanges()
    {
        // arrange
        var location = new SourceLocation("Loop.cs", 3, 5);
        var source = PlanNode.Ok<Request, IEnumerable<int>>(new[] { 1 });
        var body = PlanNode.Lambda(PlanNode.Parameter<int>("item"), PlanNode.Ok<Request, int>(3));
        var limit = PlanNode.Ok<Request, int>(4);
        var node = PlanNode.ParallelForEach(source, body, collectResults: false, location: location);

        // act
        var unchanged = node.Update(node.Source, node.Body, node.MaxDegreeOfParallelism);
        var updated = node.Update(source, body, limit);

        // assert
        Assert.Same(node, unchanged);
        Assert.Same(limit, updated.MaxDegreeOfParallelism);
        Assert.False(updated.CollectResults);
        Assert.Equal(location, updated.Location);
    }

    private sealed record Request : IStep<ImmutableArray<int>>
    {
        private static readonly Plan<Request, ImmutableArray<int>> s_plan = new(
            PlanNode.LeafAsync<Request, ImmutableArray<int>>(
                static (ref _, context) => Execute(context),
                CallContract.Empty,
                []));

        IPlan<ImmutableArray<int>> IStep<ImmutableArray<int>>.Plan => s_plan;

        private static ValueTask<Result<ImmutableArray<int>>> Execute(StepContext context)
            => throw new NotSupportedException();
    }

    private sealed record ReadItem(int Value) : IStep<int>
    {
        private static readonly Plan<ReadItem, int> s_plan = new(
            PlanNode.LeafAsync<ReadItem, int>(
                static (ref step, context) => new(step.Execute(context)),
                CallContract.Empty,
                [],
                isSynchronous: true));

        IPlan<int> IStep<int>.Plan => s_plan;

        public Result<int> Execute(StepContext context) => Flow.Ok(Value);
    }

    private sealed record ReadLater(int Value) : IStep<int>
    {
        private static readonly Plan<ReadLater, int> s_plan = new(
            PlanNode.LeafAsync<ReadLater, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private async ValueTask<Result<int>> Execute(StepContext context)
        {
            await Task.Yield();
            return Flow.Ok(Value);
        }
    }

    private sealed class Overlap : PlanVisitor
    {
        protected override PlanNode VisitForEach<TRoot, TItem, TResult>(ForEachNode<TRoot, TItem, TResult> node)
            => PlanNode.ParallelForEach(VisitAndConvert(node.Source), VisitAndConvert(node.Body));
    }

    private sealed class NeededService;

    private sealed class MissingServices : IServiceProvider, IServiceProviderIsService
    {
        public object? GetService(Type serviceType) => throw new NotSupportedException();

        public bool IsService(Type serviceType) => false;
    }

    private static ValueTask<Result<ImmutableArray<int>>> RunAsync(Plan<Request, ImmutableArray<int>> plan)
        => StepRuntime.Default.RunAsync(
            plan,
            new Request(),
            StepRuntime.Default.CreateContext(cancellationToken: TestContext.Current.CancellationToken));

    private static Plan<Request, ImmutableArray<int>> CreatePlan(CallContract? contract = null)
    {
        var item = PlanNode.Parameter<int>("item");
        var read = PlanNode.CallAsync<Request, ReadItem, int>((ref _, scope) => new(scope.Get(item)), [item], contract);
        return new(
            PlanNode.ParallelForEach(
                PlanNode.Ok<Request, IEnumerable<int>>(new[] { 3, 1, 2 }),
                PlanNode.Lambda(item, read)));
    }
}
