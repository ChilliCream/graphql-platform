using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.Testing.Tests;

public sealed class ForEachPlanTests
{
    [Fact]
    public async Task Replace_Should_ReachTheBodyCall_When_ThePlanContainsForEach()
    {
        // arrange
        var plan = CreatePlan();
        var request = new Request();

        // act
        var rewritten = plan.ReplaceAsync<ReadItem, ReadItem, int>(static step => new(step.Value + 10));
        var result = await StepRuntime.Default.ExecuteAsync(rewritten, request, default);

        // assert
        Assert.Equal([13, 11, 12], result.Value);
        Assert.Equal([3, 1, 2], (await StepRuntime.Default.ExecuteAsync(plan, request, default)).Value);
        Assert.Same(
            ((ForEachNode<Request, int, int>)plan.Root).Source,
            ((ForEachNode<Request, int, int>)rewritten.Root).Source);
    }

    [Fact]
    public async Task ReplaceAsync_Should_ReachTheBodyCall_When_ThePlanContainsForEach()
    {
        // arrange
        var plan = CreatePlan();
        var request = new Request();

        // act
        var rewritten = plan.ReplaceAsync<ReadItem, ReadLater, int>(static step => new(step.Value * 2));
        var result = await StepRuntime.Default.ExecuteAsync(rewritten, request, default);

        // assert
        Assert.False(rewritten.Root.IsSynchronous);
        Assert.Equal([6, 2, 4], result.Value);
    }

    [Fact]
    public void ToText_Should_PrintTheNodeAndItemRead_When_ThePlanContainsForEach()
    {
        // arrange
        var plan = CreatePlan();

        // act
        var text = plan.ToText();

        // assert
        Assert.Equal(
            $"ForEach\n  Ok\n  Lambda\n    Parameter item: System.Int32\n    Call {typeof(ReadItem)} (reads: item)\n",
            text);
    }

    [Fact]
    public void Validate_Should_ReportServicesOfTheBody_When_ThePlanContainsForEach()
    {
        // arrange
        var plan = CreatePlan(new CallContract { Services = [typeof(NeededService)] });
        var probe = new MissingServices();

        // act
        var validation = plan.Validate(probe);
        var error = Assert.Throws<InvalidOperationException>(validation.ThrowIfInvalid);

        // assert
        var missing = Assert.Single(validation.MissingServices);
        Assert.Equal(typeof(NeededService), missing.ServiceType);
        Assert.Equal(typeof(ReadItem), Assert.Single(missing.Steps).StepType);
        Assert.Empty(validation.UncheckedSteps);
        Assert.Equal("FOAM922", error.Data["foam.code"]);
    }

    [Fact]
    public void Plan_Should_RejectAnUnboundRead_When_TheForEachBodyReadsIt()
    {
        // arrange
        var outer = PlanNode.Parameter<int>("outer");
        var item = PlanNode.Parameter<int>("item");
        var read =
            PlanNode.Ok<Request, int>(
                (ref _, scope) => scope.Get(outer) + scope.Get(item),
                parametersRead: [outer, item]);
        var source = PlanNode.Ok<Request, IEnumerable<int>>(new[] { 1 });
        var root = PlanNode.ForEach(source, PlanNode.Lambda(item, read));

        // act
        var error = Assert.Throws<InvalidOperationException>(() => new Plan<Request, ImmutableArray<int>>(root));

        // assert
        Assert.Equal("FOAM920", error.Data["foam.code"]);
        Assert.Contains("'outer'", error.Message);
    }

    [Fact]
    public void Update_Should_KeepTheLocation_When_TheSourceChanges()
    {
        // arrange
        var location = new SourceLocation("Loop.cs", 3, 5);
        var source = PlanNode.Ok<Request, IEnumerable<int>>(new[] { 1 });
        var replacement = PlanNode.Ok<Request, IEnumerable<int>>(new[] { 2 });
        var body = PlanNode.Lambda(PlanNode.Parameter<int>("item"), PlanNode.Ok<Request, int>(3));
        var node = PlanNode.ForEach(source, body, location);

        // act
        var updated = node.Update(replacement, body);

        // assert
        Assert.NotSame(node, updated);
        Assert.Same(replacement, updated.Source);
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

    private sealed class NeededService;

    private sealed class MissingServices : IServiceProvider, IServiceProviderIsService
    {
        public object? GetService(Type serviceType) => throw new NotSupportedException();

        public bool IsService(Type serviceType) => false;
    }

    private static Plan<Request, ImmutableArray<int>> CreatePlan(CallContract? contract = null)
    {
        var item = PlanNode.Parameter<int>("item");
        var read = PlanNode.CallAsync<Request, ReadItem, int>((ref _, scope) => new(scope.Get(item)), [item], contract);
        return new(
            PlanNode.ForEach(PlanNode.Ok<Request, IEnumerable<int>>(new[] { 3, 1, 2 }), PlanNode.Lambda(item, read)));
    }
}
