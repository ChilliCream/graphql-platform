using Foam.Tests.LeafPlanScenarios;
using Foam.Tests.PlanBindingScenarios;

namespace Foam.Tests;

public class LeafPlanExecutionTests
{
    [Fact]
    public async Task Root_Should_InitializeTheAuthoredTypeOnce_When_ReadingLeafMetadata()
    {
        // arrange

        // act
        var info = ReadInspectedLeaf.Plan.Root;
        var initializationsBeforeExecution = LeafInitialization.InspectedCount;
        var result = await default(ReadInspectedLeaf).RunAsync(default);

        // assert
        Assert.IsType<CallNode<ReadInspectedLeaf, ReadInspectedLeaf, int>>(info, exactMatch: false);
        Assert.Equal(1, initializationsBeforeExecution);
        Assert.Equal(1, result.Value);
    }

    [Fact]
    public void Definition_Should_DescribeTheAuthoredLeaf_When_InspectedThroughPlan()
    {
        // arrange
        var definition = BoundSteps.RejectNegative.Plan;

        // act
        var root =
            Assert.IsType<CallNode<BoundSteps.RejectNegative, BoundSteps.RejectNegative, int>>(
                definition.Root,
                exactMatch: false);

        // assert
        Assert.Same(root, BoundSteps.RejectNegative.Plan.Root);
        Assert.Equal(typeof(int), root.Type);
        Assert.Equal([typeof(RejectedNumber)], root.DeclaredErrors);
        Assert.True(root.IsSynchronous);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_InvokeTheServiceOnce_When_AStandaloneLeafSuspends(bool bind)
    {
        // arrange
        var service = new LeafReadService();
        var cancellationToken = TestContext.Current.CancellationToken;
        var context = StepRuntime.Default.CreateContext(service, cancellationToken);
        var request = new ReadLeafValue(4);

        // act
        var pending = bind
            ? StepRuntime.Default.ExecuteAsync(ReadLeafValue.Plan, request, context).AsTask()
            : request.RunAsync(context).AsTask();
        var wasPending = !pending.IsCompleted;
        service.Complete(7);
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        // assert
        Assert.True(wasPending);
        Assert.Equal(11, result.Value);
        Assert.Equal(1, service.ResolutionCount);
        Assert.Equal([(4, cancellationToken)], service.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_PropagateTheCallerToken_When_AStandaloneLeafIsCanceled(bool bind)
    {
        // arrange
        using var cancellation = new CancellationTokenSource();
        var service = new LeafReadService();
        var context = StepRuntime.Default.CreateContext(service, cancellation.Token);
        var request = new ReadLeafValue(4);

        // act
        var pending = bind
            ? StepRuntime.Default.ExecuteAsync(ReadLeafValue.Plan, request, context).AsTask()
            : request.RunAsync(context).AsTask();
        cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => pending.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

        // assert
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(1, service.ResolutionCount);
        Assert.Equal([(4, cancellation.Token)], service.Calls);
    }

    [Fact]
    public async Task RunAsync_Should_ApplyTheReplacement_When_AStandaloneLeafDefinitionIsRewritten()
    {
        // arrange
        var conversions = new List<BoundSteps.RejectNegative>();
        var rewritten =
            PlanNode.CallAsync<BoundSteps.RejectNegative, BoundSteps.RejectBelowTen, int>(
                (ref BoundSteps.RejectNegative request, Scope _) =>
                {
                    conversions.Add(request);
                    return new(request.Value);
                });
        var request = new BoundSteps.RejectNegative(5);

        // act
        var replacement = await PlanNode.RunAsync(rewritten, request);
        var original = await request.RunAsync(default);

        // assert
        Assert.Equal(5, original.Value);
        Assert.Equal(new RejectedNumber(5), Assert.IsType<RejectedNumber>(replacement.Error.Value));
        Assert.Equal([request], conversions);
    }
}
