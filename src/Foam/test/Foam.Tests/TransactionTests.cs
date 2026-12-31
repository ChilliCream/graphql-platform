using Foam.Tests.Transactions;

namespace Foam.Tests;

public sealed class TransactionTests
{
    [Theory]
    [InlineData(false, false, "begin:3,insert:1,commit:1,release:1")]
    [InlineData(false, true, "begin:3,insert:1,commit:1,release:1")]
    [InlineData(true, false, "begin:3,insert:1,release:1")]
    public async Task ExecuteAsync_Should_ReleaseEveryLease_When_CommitOrWorkFails(
        bool failWrite, bool failCommit, string expected)
    {
        // arrange
        var db = new Database { FailWrite = failWrite, FailCommit = failCommit };

        // act
        var result = await new StepExecutor(db).ExecuteAsync(new AddItem(), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expected.Split(','), db.Calls);
        if (failWrite || failCommit)
        {
            Assert.True(failWrite ? result is WriteFailed : result is CommitFailed);
        }
        else
        {
            Assert.Equal(1, result.Value);
        }
    }

    [Fact]
    public async Task RunAsync_Should_ReleaseTheLease_When_CancellationInterruptsAPausedCommit()
    {
        // arrange
        using var requestCancellation = new CancellationTokenSource();
        var callerToken = requestCancellation.Token;
        var testToken = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(5);
        var db = new Database();
        var entered = new TaskCompletionSource();
        var held = Writes.Commit.Replace(
            async (step, context) =>
            {
                entered.SetResult();
                await Task.Delay(Timeout.Infinite, context.CancellationToken);
                return Writes.Commit.Result.From(await step.RunAsync(context));
            });
        var executor = new StepExecutor(new StepRuntime(held), db);

        // act
        var pending = executor.ExecuteAsync(new Writes.Transaction<int>(new Writes.Insert()), callerToken).AsTask();
        await entered.Task.WaitAsync(timeout, testToken);
        requestCancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => pending.WaitAsync(timeout, testToken));

        // assert
        Assert.Equal(callerToken, error.CancellationToken);
        Assert.Equal(["begin:3", "insert:1", "release:1"], db.Calls);
        var begin = db.Operations[0];
        var insert = db.Operations[1];
        var release = db.Operations[2];
        Assert.Same(begin.Lease, release.Lease);
        Assert.Equal(callerToken, begin.Token);
        Assert.Equal(callerToken, insert.Token);
        Assert.False(release.Token.IsCancellationRequested);
    }
}
