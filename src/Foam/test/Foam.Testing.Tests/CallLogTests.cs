namespace Foam.Testing.Tests;

public sealed class CallLogTests
{
    [Fact]
    public async Task Calls_Should_StartWithTheGivenStep_When_TheExecutorRunsAComposition()
    {
        // arrange
        var log = new CallLog();
        var before = log.Calls;

        // act
        var result = await new StepExecutor(new StepRuntime(log)).ExecuteAsync(
            new ReadTwice(7),
            TestContext.Current.CancellationToken);
        var calls = log.Calls;
        await new StepExecutor().ExecuteAsync(new ReadTwice(7), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(8, result.Value);
        Assert.Empty(before);
        Assert.Equal([new ReadTwice(7), Reads.ReadNumber(7), new Lookup(8), Reads.ReadNumber(8)], calls);
        Assert.Equal(calls, log.Calls);
    }

    [Fact]
    public async Task Calls_Should_HoldTheReplacedStep_When_AReplacementAnswers()
    {
        // arrange
        var log = new CallLog();
        var missing = Reads.ReadNumber.Replace(static (step, _) => new(new Missing(step.Id)));

        // act
        var result = await new StepExecutor(new StepRuntime([log], [missing])).ExecuteAsync(
            new ReadTwice(7),
            TestContext.Current.CancellationToken);

        // assert
        Assert.True(result is Missing { Id: 7 });
        Assert.Equal([new ReadTwice(7), Reads.ReadNumber(7)], log.Calls);
    }

    // The plan that a test runs itself is not a call, so its own step is not in the log.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Calls_Should_HoldTheCallsOfThePlan_When_ATestRunsThePlan(bool walked)
    {
        // arrange
        var log = new CallLog();
        var replaced = Reads.ReadNumber.Replace(static async (step, _) => step.Id + 100).In<Lookup>();
        var plan = walked ? ReadTwice.Plan.WithoutCompiledMethods() : ReadTwice.Plan;

        // act
        var result = await new StepRuntime([log], [replaced]).RunAsync(plan, new ReadTwice(7), default);

        // assert
        Assert.Equal(108, result.Value);
        Assert.Equal([Reads.ReadNumber(7), new Lookup(8), Reads.ReadNumber(8)], log.Calls);
    }

    [Fact]
    public async Task Calls_Should_HoldAStepBeforeItEnds_When_TheStepWaits()
    {
        // arrange
        var log = new CallLog();
        var input = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pair = new ReadAsyncPair(new TaskCompletionSource(), new TaskCompletionSource(), input.Task);

        // act
        var pending = new StepExecutor(new StepRuntime(log))
            .ExecuteAsync(pair, TestContext.Current.CancellationToken)
            .AsTask();
        var beforeRelease = log.Calls;
        input.SetResult(7);
        var result = await pending;

        // assert
        Assert.Equal(8, result.Value);
        Assert.Equal([pair, new ReadLater(pair.FirstStarted, input.Task)], beforeRelease);
        Assert.Equal([.. beforeRelease, new ReadOrFailLater(pair.SecondStarted, 8)], log.Calls);
    }
}
