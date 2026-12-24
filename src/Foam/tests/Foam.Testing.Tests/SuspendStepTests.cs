namespace Foam.Testing.Tests;

public sealed class SuspendStepTests
{
    [Fact]
    public async Task SuspendStep_Should_ResumeTheOriginalCall_When_TheGateOpens()
    {
        // arrange
        var plan = ReadTwice.Plan.SuspendStep(StepSelector.OfType<Lookup>(), out var gate);
        var cancellationToken = TestContext.Current.CancellationToken;
        var request = new ReadTwice(7);
        var context = StepRuntime.Default.CreateContext(cancellationToken: cancellationToken);

        // act
        var pending = StepRuntime.Default.ExecuteAsync(plan, request, context).AsTask();
        await gate.Entered.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        var wasPending = !pending.IsCompleted;
        var original = await StepRuntime.Default.ExecuteAsync(ReadTwice.Plan, request, context);
        gate.Release();
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        // assert
        Assert.True(wasPending);
        Assert.False(plan.Root.IsSynchronous);
        Assert.Equal(original.Value, result.Value);
        Assert.Equal(8, result.Value);
    }

    [Fact]
    public async Task SuspendStep_Should_NotStartAnAsyncLeaf_When_TheGateIsClosed()
    {
        // arrange
        var plan = ReadLater.Plan.SuspendStep(StepSelector.OfType<ReadLater>(), out var gate);
        var cancellationToken = TestContext.Current.CancellationToken;
        var started = new TaskCompletionSource();
        var request = new ReadLater(started, Task.FromResult(7));

        // act
        var pending = StepRuntime.Default.ExecuteAsync(plan, request, default).AsTask();
        await gate.Entered.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        var hadStarted = started.Task.IsCompleted;
        gate.Release();
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        // assert
        Assert.False(hadStarted);
        Assert.True(started.Task.IsCompletedSuccessfully);
        Assert.Equal(7, result.Value);
    }

    [Fact]
    public async Task SuspendStep_Should_CancelOnlyTheWaitingRun_When_ItsTokenIsCanceled()
    {
        // arrange
        using var requestCancellation = new CancellationTokenSource();
        var plan = ReadTwice.Plan.SuspendStep(StepSelector.OfType<ReadNumber>(), out var gate);
        var cancellationToken = TestContext.Current.CancellationToken;
        var context = StepRuntime.Default.CreateContext(cancellationToken: requestCancellation.Token);

        // act
        var canceled = StepRuntime.Default.ExecuteAsync(plan, new ReadTwice(7), context).AsTask();
        var other = StepRuntime.Default.ExecuteAsync(plan, new ReadTwice(4), default).AsTask();
        await gate.Entered.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        requestCancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => canceled.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken));
        var wasPending = !other.IsCompleted;
        gate.Release();
        gate.Release();
        var result = await other.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        // assert
        Assert.Equal(requestCancellation.Token, error.CancellationToken);
        Assert.True(wasPending);
        Assert.Equal(5, result.Value);
    }
}
