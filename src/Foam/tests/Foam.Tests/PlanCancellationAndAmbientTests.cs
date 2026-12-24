using Foam.Tests.FixedExecution;
using Foam.Tests.PlanBindingScenarios;
using static Foam.Flow;

namespace Foam.Tests;

public class PlanCancellationAndAmbientTests
{
    [Fact]
    public async Task RunAsync_Should_RestoreCallerAmbientValues_When_APlanCompletesSynchronously()
    {
        // arrange
        var probe = new ExecutionProbe();
        probe.Ambient.Value = 5;
        var executable = BoundAmbientPlan.Plan;

        // act
        var pending = StepRuntime.Default.ExecuteAsync(executable, new BoundAmbientPlan(probe), default);
        var completedInline = pending.IsCompletedSuccessfully;
        var callerAmbient = probe.Ambient.Value;
        var result = await pending;

        // assert
        Assert.True(completedInline);
        Assert.Equal((42, 5, 5), (result.Value, callerAmbient, probe.Ambient.Value));
        Assert.Equal(
            ["build seed:5", "seed:5", "build check:7", "check:7", "build finish:999", "finish:999"], probe.Events);
    }

    [Fact]
    public async Task RunAsync_Should_StopWithTheOriginalFailure_When_ACheckRejects()
    {
        // arrange
        var probe = new ExecutionProbe(reject: true);
        var executable = BoundAmbientPlan.Plan;
        var context = default(StepContext);

        // act
        var result = await StepRuntime.Default.ExecuteAsync(executable, new BoundAmbientPlan(probe), context);

        // assert
        Assert.False(result.IsOk);
        Assert.Equal(typeof(FixedRejection), result.Error.Type);
        Assert.Same(probe.Error, result.Error.Value);
        Assert.Equal(["build seed:0", "seed:0", "build check:7", "check:7"], probe.Events);
    }

    [Fact]
    public async Task RunAsync_Should_StopBeforeTheNextCall_When_CancellationOccursBetweenSteps()
    {
        // arrange
        using var cancellation = new CancellationTokenSource();
        var executable = BoundTransforms.Plan;
        var context = StepRuntime.Default.CreateContext(cancellationToken: cancellation.Token);
        var request = new BoundTransforms(4, value =>
        {
            cancellation.Cancel();
            return value;
        }, static value => value + 1);

        // act
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            StepRuntime.Default.ExecuteAsync(executable, request, context).AsTask()
        );

        // assert
        Assert.Equal(cancellation.Token, error.CancellationToken);
    }

    [Fact]
    public async Task RunAsync_Should_SkipOperandConstruction_When_TheRequestIsAlreadyCanceled()
    {
        // arrange
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var probe = new ExecutionProbe();
        var executable = BoundAmbientPlan.Plan;
        var request = new BoundAmbientPlan(probe);
        var context = StepRuntime.Default.CreateContext(cancellationToken: cancellation.Token);

        // act
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            StepRuntime.Default.RunAsync(executable, request, context).AsTask()
        );

        // assert
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Empty(probe.Events);
    }

    [Fact]
    public async Task RunAsync_Should_PropagateTheOriginalException_When_AnInputTransformThrows()
    {
        // arrange
        var fault = new InvalidOperationException("The input transform failed.");
        var request = new BoundTransforms(4, _ => throw fault, static value => value + 1);
        var executable = BoundTransforms.Plan;

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            StepRuntime.Default.ExecuteAsync(executable, request, default(StepContext)).AsTask()
        );

        // assert
        Assert.Same(fault, error);
    }

}
