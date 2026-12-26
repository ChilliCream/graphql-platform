namespace Foam.Tests;

/// <summary>
/// Tests error delivery by the asynchronous plan executor.
/// </summary>
public sealed class PlanAsyncErrorTests
{
    /// <summary>
    /// Verifies that an inline step exception is stored in the returned task.
    /// </summary>
    [Fact]
    public async Task RunAsync_Should_ReturnAFaultedTask_When_AStepThrowsBeforeTheFirstWait()
    {
        // arrange
        var failure = new InvalidOperationException("Step failed.");
        var step = new SyncStep(() => throw failure);
        var plan = new Plan<SyncStep, int>(
            PlanNode.CallAsync<SyncStep, SyncStep, int>(static (ref SyncStep root, Scope _) => root));

        // act
        var pending = StepRuntime.Default.ExecuteAsync(plan, step, default).AsTask();

        // assert
        Assert.True(pending.IsFaulted);
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => pending));
    }

    /// <summary>
    /// Verifies that a canceled token prevents the first step and cancels the returned task.
    /// </summary>
    [Fact]
    public async Task RunAsync_Should_ReturnACanceledTask_When_TheTokenIsAlreadyCanceled()
    {
        // arrange
        var token = new CancellationToken(true);
        var step = new SyncStep(() => throw new InvalidOperationException("Step must not run."));
        var plan = new Plan<SyncStep, int>(
            PlanNode.CallAsync<SyncStep, SyncStep, int>(static (ref SyncStep root, Scope _) => root));

        // act
        var pending = StepRuntime
            .Default.RunAsync(plan, step, StepRuntime.Default.CreateContext(cancellationToken: token))
            .AsTask();

        // assert
        Assert.True(pending.IsCanceled);
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(token, exception.CancellationToken);
    }

    /// <summary>
    /// Verifies that generated compositions report cancellation through the returned task.
    /// </summary>
    [Fact]
    public async Task RunAsync_Should_ReturnACanceledTask_When_ACompositionStartsWithACanceledToken()
    {
        // arrange
        var token = new CancellationToken(true);
        var composition = new CancellationCleanupPlan(new(
            _ => throw new InvalidOperationException("Body must not run."),
            _ => throw new InvalidOperationException("Release must not run.")));

        // act
        var pending = composition.RunAsync(StepRuntime.Default.CreateContext(cancellationToken: token)).AsTask();

        // assert
        Assert.True(pending.IsCanceled);
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(token, exception.CancellationToken);
    }

    private sealed class SyncStep(Func<Result<int>> run) : IStep<int>
    {
        private static readonly Plan<SyncStep, int> s_plan = new(
            PlanNode.LeafAsync<SyncStep, int>(
                static (ref step, _) => new(step.Execute()),
                CallContract.Empty,
                [],
                isSynchronous: true));

        IPlan<int> IStep<int>.Plan => s_plan;

        private Result<int> Execute() => run();
    }
}
