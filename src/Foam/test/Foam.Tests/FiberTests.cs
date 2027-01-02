using Foam.Tests.Projects;
using Foam.Tests.Transactions;

namespace Foam.Tests;

public class FiberTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task RunAsync_Should_ReportSuccessOnlyIfCommitSucceeds_When_ExecutingATransaction(
        bool failWrite,
        bool failCommit)
    {
        // arrange
        var store = new Database { FailWrite = failWrite, FailCommit = failCommit };
        IStep<int> work = new AddItem();

        // act
        var result = await TestExecutor.ExecuteAsync(work, store, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(!failWrite && !failCommit, result.IsOk);
    }

    [Fact]
    public async Task RunAsync_Should_DistinguishTheOuterFailure_When_ThePlanTranslatesAnError()
    {
        // arrange
        IStep<int> work = new Outcomes.Translated(0);

        // act
        var result = await TestExecutor.ExecuteAsync(
            work,
            new Outcomes.Source(),
            TestContext.Current.CancellationToken);

        // assert
        Assert.IsType<Outcomes.Gone>(result.Error.Value);
    }

    [Fact]
    public async Task RunAsync_Should_KeepTheOriginalException_When_TheStepThrows()
    {
        // arrange
        var store = new Store { ThrowOnRename = true, Suspend = true };
        IStep<Project> work = new RenameWithLinq(1, "New");

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TestExecutor.ExecuteAsync(work, store, TestContext.Current.CancellationToken).AsTask()
        );

        // assert
        Assert.Equal(["lookup", "check", "rename"], store.Log);
    }

    [Fact]
    public async Task RunAsync_Should_SkipUnstartedSteps_When_TheRequestIsAlreadyCanceled()
    {
        // arrange
        var context = StepRuntime.Default.CreateContext(cancellationToken: new CancellationToken(true));

        // act
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new Direct(1).RunAsync(context).AsTask());

        // assert
        Assert.Equal(context.CancellationToken, exception.CancellationToken);
    }

    [Fact]
    public async Task RunAsync_Should_ReturnBothResults_When_ReusingThePlanAndContext()
    {
        // arrange
        IStep<int> plan = new Suspended();
        var context = new StepContext();

        // act
        var results = await Task.WhenAll(
            context.Runtime.ExecuteAsync(plan, context).AsTask(),
            context.Runtime.ExecuteAsync(plan, context).AsTask());

        // assert
        Assert.Equal(results[0].Value, results[1].Value);
    }

    [Fact]
    public async Task RunAsync_Should_PreserveTheFault_When_CleanupAlsoThrows()
    {
        // arrange
        var failure = new InvalidOperationException("Release failed");
        var plan = new AsyncMessage(0).Finally(new BrokenCleanup(failure));

        // act
        var error = await Assert.ThrowsAsync<CleanupException>(() =>
            TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask()
        );

        // assert
        Assert.Same(failure, error.InnerException);
        Assert.IsType<Missing>(error.BodyFailure!.Value.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task RunAsync_Should_EnterOnlyTheSelectedRecovery_When_TheStepFails(int id)
    {
        // arrange
        IStep<int> work = new Outcomes.Recovered(id);

        // act
        var result = await TestExecutor.ExecuteAsync(
            work,
            new Outcomes.Source(),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(id == 0, result.IsOk);
    }

    private sealed class BrokenCleanup(Exception error) : IStep<Unit>
    {
        private static readonly Plan<BrokenCleanup, Unit> s_plan = new(
            PlanNode.LeafAsync<BrokenCleanup, Unit>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<Unit> IStep<Unit>.Plan => s_plan;

        private ValueTask<Result<Unit>> Execute(StepContext context) => throw error;
    }

    private sealed class Suspended : IStep<int>
    {
        private static readonly Plan<Suspended, int> s_plan = new(
            PlanNode.LeafAsync<Suspended, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private async ValueTask<Result<int>> Execute(StepContext context)
        {
            await Task.Yield();
            return await context.InvokeAsync<int>(new Direct(7));
        }
    }
}
