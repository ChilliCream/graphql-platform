using System.Diagnostics;

namespace Foam.Tests;

public sealed class PlainLeafExecutionTests
{
    [Fact]
    public async Task RunAsync_Should_AwaitTheAction_When_TheLeafHasNoValue()
    {
        // arrange
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var step = new FinishAfter(gate.Task);

        // act
        var pending = step.RunAsync(default);
        var suspended = !pending.IsCompleted;
        gate.SetResult();
        var result = await pending;

        // assert
        Assert.True(suspended);
        Assert.True(result.IsOk);
        Assert.Equal(default(Unit), result.Value);
    }

    [Fact]
    public async Task RunAsync_Should_ReturnTheValue_When_TheLeafCompletesAfterSuspension()
    {
        // arrange
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var step = new RunPlainAsyncLeaf(() => new(gate.Task));

        // act
        var pending = step.RunAsync(default);
        var suspended = !pending.IsCompleted;
        gate.SetResult(42);
        var result = await pending;

        // assert
        Assert.True(suspended);
        Assert.True(result.IsOk);
        Assert.Equal(42, result.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_Should_FaultWithTheOriginalException_When_ExecuteThrowsOrReturnsAFaultedTask(bool throws)
    {
        // arrange
        var error = new InvalidOperationException("leaf fault");
        var step = new RunPlainAsyncLeaf(() => throws ? throw error : ValueTask.FromException<int>(error));

        // act
        var pending = step.RunAsync(default).AsTask();
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => pending);

        // assert
        Assert.True(pending.IsFaulted);
        Assert.Same(error, thrown);
    }

    [Fact]
    public async Task RunAsync_Should_HideTheEntryFrame_When_ExecuteCapturesTheStackTrace()
    {
        // arrange
        string? trace = null;
        var step = new RunPlainAsyncLeaf(() =>
        {
            trace = new StackTrace().ToString();
            return new(42);
        });

        // act
        await step.RunAsync(default);

        // assert
        Assert.NotNull(trace);
        Assert.DoesNotContain("RunPlainAsyncLeaf.RunAsync", trace);
    }

    [Fact]
    public async Task RunAsync_Should_PreserveCancellation_When_ExecuteReturnsACanceledTask()
    {
        // arrange
        var token = new CancellationToken(canceled: true);
        var step = new RunPlainAsyncLeaf(() => ValueTask.FromCanceled<int>(token));

        // act
        var pending = step.RunAsync(default).AsTask();
        var thrown = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);

        // assert
        Assert.True(pending.IsCanceled);
        Assert.Equal(token, thrown.CancellationToken);
    }

    [Fact]
    public async Task RunAsync_Should_NotCallExecute_When_TheContextIsAlreadyCanceled()
    {
        // arrange
        var token = new CancellationToken(canceled: true);
        var context = StepRuntime.Default.CreateContext(cancellationToken: token);
        var step = new RunPlainAsyncLeaf(() => throw new InvalidOperationException("Execute was called."));

        // act
        var pending = step.RunAsync(context).AsTask();
        var thrown = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);

        // assert
        Assert.True(pending.IsCanceled);
        Assert.Equal(token, thrown.CancellationToken);
    }

    [Fact]
    public async Task RunAsync_Should_RestoreAmbientState_When_APlainAsyncLeafWritesIt()
    {
        // arrange
        var ambient = new AsyncLocal<int> { Value = 10 };
        var plan = new RunPlainAsyncLeaves(WriteAmbient, () => new(ambient.Value));

        // act
        var result = await plan.RunAsync(default);

        // assert
        Assert.True(RunPlainAsyncLeaves.Plan.Root.HasCompiledMethod);
        Assert.Equal(10, result.Value);
        Assert.Equal(10, ambient.Value);

        ValueTask<int> WriteAmbient()
        {
            ambient.Value = 22;
            return new(0);
        }
    }
}

[Step]
internal sealed partial record RunPlainAsyncLeaf(Func<ValueTask<int>> Call)
{
    private ValueTask<int> Execute() => Call();
}

[Step]
internal sealed partial record RunPlainAsyncLeaves(Func<ValueTask<int>> First, Func<ValueTask<int>> Second)
{
    private IStep<int> Execute() => Steps.RunPlainAsyncLeaf(First).Then(_ => Steps.RunPlainAsyncLeaf(Second));
}
