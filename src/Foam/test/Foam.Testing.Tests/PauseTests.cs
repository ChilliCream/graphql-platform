namespace Foam.Testing.Tests;

public sealed class PauseTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public void Reached_Should_Complete_When_TheFirstCallWaits()
    {
        // arrange
        var pause = new Pause();
        var reachedBeforeWait = pause.Reached.IsCompleted;

        // act
        var pending = pause.WaitAsync(TestContext.Current.CancellationToken);
        var reachedAfterWait = pause.Reached.IsCompletedSuccessfully;
        var waitingBeforeRelease = !pending.IsCompleted;
        pause.Release();

        // assert
        Assert.False(reachedBeforeWait);
        Assert.True(reachedAfterWait);
        Assert.True(waitingBeforeRelease);
    }

    [Fact]
    public async Task Release_Should_FreeAllWaitingAndLaterCalls_When_CalledMoreThanOnce()
    {
        // arrange
        var pause = new Pause();
        var token = TestContext.Current.CancellationToken;
        var first = pause.WaitAsync(token);
        var second = pause.WaitAsync(token);
        var waitingBeforeRelease = !first.IsCompleted && !second.IsCompleted;

        // act
        pause.Release();
        pause.Release();

        // assert
        Assert.True(waitingBeforeRelease);
        await Task.WhenAll(first, second).WaitAsync(s_timeout, token);
        Assert.True(pause.WaitAsync(token).IsCompletedSuccessfully);
        Assert.True(pause.WaitAsync(new CancellationToken(canceled: true)).IsCompletedSuccessfully);
    }

    [Fact]
    public void Release_Should_NotReachThePause_When_CalledBeforeAnyWait()
    {
        // arrange
        var pause = new Pause();

        // act
        pause.Release();
        var reachedBeforeWait = pause.Reached.IsCompleted;
        var wait = pause.WaitAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.False(reachedBeforeWait);
        Assert.True(wait.IsCompletedSuccessfully);
        Assert.True(pause.Reached.IsCompletedSuccessfully);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WaitAsync_Should_CancelOnlyItsOwnCall_When_ItsTokenIsCanceled(bool cancelBeforeWait)
    {
        // arrange
        var pause = new Pause();
        var token = TestContext.Current.CancellationToken;
        using var caller = new CancellationTokenSource();
        if (cancelBeforeWait)
        {
            caller.Cancel();
        }

        // act
        var canceled = pause.WaitAsync(caller.Token);
        var other = pause.WaitAsync(token);
        caller.Cancel();

        // assert
        try
        {
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                canceled.WaitAsync(s_timeout, token)
            );
            Assert.Equal(caller.Token, error.CancellationToken);
            Assert.False(other.IsCompleted);
        }
        finally
        {
            pause.Release();
        }

        await other.WaitAsync(s_timeout, token);
    }

    [Fact]
    public async Task Release_Should_ResumeAnOperation_When_ItsReplacementWaits()
    {
        // arrange
        var pause = new Pause();
        var log = new CallLog();
        var executor = CreateExecutor(pause, log);
        var token = TestContext.Current.CancellationToken;

        // act
        var run = executor.ExecuteAsync(new ReadTwice(7), token).AsTask();
        try
        {
            await pause.Reached.WaitAsync(s_timeout, token);

            // assert
            Assert.False(run.IsCompleted);
            Assert.Equal([new ReadTwice(7), Reads.ReadNumber(7)], log.Calls);
        }
        finally
        {
            pause.Release();
        }

        Assert.Equal(8, (await run.WaitAsync(s_timeout, token)).Value);
        Assert.Equal([new ReadTwice(7), Reads.ReadNumber(7), new Lookup(8), Reads.ReadNumber(8)], log.Calls);
    }

    [Fact]
    public async Task WaitAsync_Should_StopAnOperation_When_ItsCallerCancels()
    {
        // arrange
        var pause = new Pause();
        var log = new CallLog();
        var executor = CreateExecutor(pause, log);
        var token = TestContext.Current.CancellationToken;
        using var caller = new CancellationTokenSource();

        // act
        var run = executor.ExecuteAsync(new ReadTwice(7), caller.Token).AsTask();
        try
        {
            await pause.Reached.WaitAsync(s_timeout, token);
            caller.Cancel();

            // assert
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(s_timeout, token));
            Assert.Equal([new ReadTwice(7), Reads.ReadNumber(7)], log.Calls);
        }
        finally
        {
            pause.Release();
        }
    }

    private static StepExecutor CreateExecutor(Pause pause, CallLog log)
    {
        var held = Reads.ReadNumber.Replace(
            async (step, context) =>
            {
                await pause.WaitAsync(context.CancellationToken);
                return Reads.ReadNumber.Result.From(await step.RunAsync(context));
            });
        return new StepExecutor(new StepRuntime([log], [held]));
    }
}
