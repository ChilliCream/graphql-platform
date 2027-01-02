using Foam.Tests.PlanBindingScenarios;

namespace Foam.Tests;

public class PlanRunTests
{
    [Fact]
    public void RunAsync_Should_RejectTheNode_When_Null()
    {
        // arrange
        PlanNode<Unit, int> node = null!;
        var root = default(Unit);

        // act
        var error = Record.Exception(() => { _ = PlanNode.RunAsync(node, root); });

        // assert
        Assert.Equal("node", Assert.IsType<ArgumentNullException>(error).ParamName);
    }

    [Fact]
    public async Task ExecuteAsync_Should_RunAPlanWithAnotherStep()
    {
        var replacement = new Plan<IncrementTwice, int>(
            PlanNode.CallAsync<IncrementTwice, BoundSteps.AddOffset, int>(
                static (ref IncrementTwice request, Scope _) => new(request.Value + 1, request.Offset)));
        var request = new IncrementTwice(1, Task.FromResult(40));
        var context = default(StepContext);

        Assert.Equal(42, (await StepRuntime.Default.ExecuteAsync(replacement, request, context)).Value);
        Assert.Equal(3, (await request.RunAsync(context)).Value);
    }

    [Fact]
    public async Task Run_Should_ApplyTheSelectedLeafVersionWithoutChangingTheDefault()
    {
        var request = new BoundSteps.Increment(21, null);
        var replacement = new Plan<BoundSteps.Increment, int>(
            PlanNode.CallAsync<BoundSteps.Increment, BoundSteps.DoubleNumber, int>(
                static (ref BoundSteps.Increment original, Scope _) => new(original.Value)));

        Assert.Equal(42, (await StepRuntime.Default.ExecuteAsync(replacement, request, default)).Value);
        Assert.Equal(22, (await request.RunAsync(default)).Value);
    }

    [Fact]
    public async Task Run_Should_RespectCancellationAndTypedFailures()
    {
        var request = new BoundSteps.RejectNegative(-1);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var context = StepRuntime.Default.CreateContext(null, cancellation.Token);

        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => request.RunAsync(context).AsTask());
        var result = await request.RunAsync(default);

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(new RejectedNumber(-1), result.Error.Value);
    }

    [Fact]
    public async Task Run_Should_ReturnTheResult_When_SynchronousCallsAreNested()
    {
        // arrange
        var request = new IncrementAfterNested(39);

        // act
        var result = await request.RunAsync(default);

        // assert
        Assert.Equal(42, result.Value);
    }
}
