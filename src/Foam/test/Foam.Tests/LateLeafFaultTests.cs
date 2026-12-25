using System.Diagnostics.CodeAnalysis;
using static Foam.Tests.Steps;

namespace Foam.Tests;

public sealed class LateLeafFaultTests
{
    [Fact]
    public async Task RunAsync_Should_EndCanceledInBothForms_When_TheLeafFaultsInline()
    {
        // arrange
        var source = new TaskCompletionSource<Result<int>>();
        var error = new OperationCanceledException(new CancellationToken(canceled: true));
        source.SetException(error);

        // act
        var compiled = StepRuntime
            .Default.ExecuteAsync(LateFaultComposition.Plan, new LateFaultComposition(source), default)
            .AsTask();
        var walked = StepRuntime
            .Default.ExecuteAsync(
                LateFaultComposition.Plan.RewriteWithoutCompiledMethods(),
                new LateFaultComposition(source),
                default)
            .AsTask();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => compiled);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => walked);

        // assert
        Assert.True(compiled.IsCanceled);
        Assert.True(walked.IsCanceled);
    }

    [Fact]
    public async Task RunAsync_Should_EndCanceledInBothForms_When_TheLeafFaultsAfterItSuspended()
    {
        // arrange
        var error = new OperationCanceledException(new CancellationToken(canceled: true));
        var compiledSource = new TaskCompletionSource<Result<int>>();
        var walkedSource = new TaskCompletionSource<Result<int>>();

        // act
        var compiled = StepRuntime
            .Default.ExecuteAsync(LateFaultComposition.Plan, new LateFaultComposition(compiledSource), default)
            .AsTask();
        var walked = StepRuntime
            .Default.ExecuteAsync(
                LateFaultComposition.Plan.RewriteWithoutCompiledMethods(),
                new LateFaultComposition(walkedSource),
                default)
            .AsTask();
        compiledSource.SetException(error);
        walkedSource.SetException(error);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => compiled);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => walked);

        // assert
        Assert.True(compiled.IsCanceled);
        Assert.True(walked.IsCanceled);
    }

    [Fact]
    public async Task InvokeAsync_Should_EndCanceled_When_TheLeafFaultsAfterItSuspended()
    {
        // arrange
        var error = new OperationCanceledException(new CancellationToken(canceled: true));
        var source = new TaskCompletionSource<Result<int>>();

        // act
        var pending = new StepContext().InvokeAsync<int>(new LateFaultLeaf(source)).AsTask();
        source.SetException(error);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);

        // assert
        Assert.True(pending.IsCanceled);
    }

    [Fact]
    public async Task ExecuteAsync_Should_EndCanceled_When_TheStepRunsThroughItsOwnEntryAndTheLeafFaultsLate()
    {
        // arrange
        var error = new OperationCanceledException(new CancellationToken(canceled: true));
        var source = new TaskCompletionSource<Result<int>>();
        var leaf = new LateFaultLeaf(source);

        // act
        Task[] runs = [leaf.RunAsync(default).AsTask(), StepRuntime.Default.ExecuteAsync<int>(leaf, default).AsTask()];
        source.SetException(error);

        // assert
        foreach (var run in runs)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
            Assert.True(run.IsCanceled);
        }
    }

    // Accepted difference: a plan run directly returns the leaf's own task, which saves a second task.
    [Fact]
    public async Task ExecuteAsync_Should_EndFaulted_When_TheLeafPlanIsRunDirectlyAndTheLeafFaultsLate()
    {
        // arrange
        var error = new OperationCanceledException(new CancellationToken(canceled: true));
        var source = new TaskCompletionSource<Result<int>>();
        var leaf = new LateFaultLeaf(source);
        var runtime = StepRuntime.Default;

        // act
        Task[] runs =
        [
            runtime.ExecuteAsync(LateFaultLeaf.Plan, leaf, default).AsTask(),
            runtime.RunAsync(LateFaultLeaf.Plan, leaf, default).AsTask(),
            runtime.ExecuteAsync(LateFaultLeaf.Plan.RewriteWithoutCompiledMethods(), leaf, default).AsTask(),
            ((IStep<int>)leaf).Plan.ExecuteAsync(runtime, leaf, default).AsTask()
        ];
        source.SetException(error);

        // assert
        foreach (var run in runs)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
            Assert.True(run.IsFaulted);
        }
    }
}

[Step]
internal sealed partial record LateFaultLeaf(TaskCompletionSource<Result<int>> Source)
{
    [SuppressMessage(
        "Foam",
        "FOAM301",
        Justification = "A task completed by the test, not an authored Foam outcome, is the input.")]
    private ValueTask<Result<int>> Execute() => new(Source.Task);
}

[Step]
internal sealed partial record LateFaultComposition(TaskCompletionSource<Result<int>> Source)
{
    private IStep<int> Execute() => LateFaultLeaf(Source);
}
