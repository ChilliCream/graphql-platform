using static Foam.Flow;

namespace Foam.Tests;

public class CleanupFaultPropagationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Provide_Should_TranslateBodyCancellation_When_AWrapperCaughtTheSameReleaseException(
        bool providerAlreadyActive)
    {
        // arrange
        using var supplied = new CancellationTokenSource();
        var fault = new OperationCanceledException(supplied.Token);
        var cleanup = new CancellationCleanupPlan(new(_ => 17, _ => throw fault));
        var body = new InvocationProbe(async _ =>
        {
            await Task.Yield();
            supplied.Cancel();
            throw fault;
        });
        CleanupException? caught = null;
        var wrapper = new InvocationProbe(async context =>
        {
            try
            {
                await context.InvokeAsync(cleanup);
            }
            catch (CleanupException exception)
            {
                caught = exception;
            }

            return await context.InvokeAsync(providerAlreadyActive ? body : Provide(body, supplied.Token, Elapsed));
        });
        var plan = providerAlreadyActive ? Provide(wrapper, supplied.Token, Elapsed) : wrapper;

        // act
        var result = await RunAsync(plan, TestContext.Current.CancellationToken);

        // assert
        var error = Assert.IsType<CleanupException>(caught);
        Assert.Same(fault, error.InnerException);
        Assert.Null(error.BodyException);
        Assert.Null(error.BodyFailure);
        Assert.Equal("FOAM923", error.Data["foam.code"]);
        Assert.Equal("elapsed", result.Error.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Provide_Should_PropagateTheReleaseFault_When_ItEscapesTheChild(bool generated)
    {
        // arrange
        using var supplied = new CancellationTokenSource();
        var fault = new OperationCanceledException(supplied.Token);
        var cleanup = new CancellationCleanupPlan(
            new(
                _ => 17,
                _ =>
                {
                    supplied.Cancel();
                    throw fault;
                }));
        IStep<int> step = generated ? cleanup : cleanup.BuildFluent();
        var wrapper = new InvocationProbe(context => context.InvokeAsync(step));
        var plan = Provide(wrapper, supplied.Token, Elapsed);

        // act
        var error = await Assert.ThrowsAsync<CleanupException>(() =>
            RunAsync(plan, TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Same(fault, error.InnerException);
        Assert.Null(error.BodyException);
        Assert.Null(error.BodyFailure);
        Assert.Equal("FOAM923", error.Data["foam.code"]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Finally_Should_ReportADeclaredCleanupFailure_When_TheBodyCompletes(bool suspends, bool bodyFails)
    {
        // arrange
        var bodyFailure = Error("body failed");
        var cleanupFailure = Error(17);
        var body = bodyFails
            ? (PlanNode<Unit, int>)PlanNode.Fail<Unit, int>((ref _, _) => bodyFailure)
            : PlanNode.Ok<Unit, int>(static (ref _, _) => 42);
        var cleanup = suspends
            ? (PlanNode<Unit, Unit>)PlanNode.CallAsync<Unit, AsyncRelease, Unit>((ref _, _) => new(cleanupFailure))
            : PlanNode.Fail<Unit, Unit>((ref _, _) => cleanupFailure);
        var plan = PlanNode.Finally(body, cleanup);

        // act
        var error = await Record.ExceptionAsync(async () => { await PlanNode.RunAsync(plan, default(Unit)); });

        // assert
        if (bodyFails)
        {
            var combined = Assert.IsType<CleanupException>(error);
            Assert.Null(combined.BodyException);
            Assert.Equal(bodyFailure, combined.BodyFailure);
            error = combined.InnerException;
        }

        var invalidCleanup = Assert.IsType<InvalidOperationException>(error);
        Assert.Contains("type 'int'", invalidCleanup.Message);
    }

    private static Failure Elapsed() => Error("elapsed");

    private static Task<Result<T>> RunAsync<T>(IStep<T> step, CancellationToken cancellationToken)
        => TestExecutor.ExecuteAsync(step, cancellationToken: cancellationToken).AsTask();

    private sealed class AsyncRelease(Failure failure) : IStep<Unit>
    {
        private static readonly Plan<AsyncRelease, Unit> s_plan = new(
            PlanNode.LeafAsync<AsyncRelease, Unit>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<Unit> IStep<Unit>.Plan => s_plan;

        private async ValueTask<Result<Unit>> Execute(StepContext context)
        {
            await Task.Yield();
            return failure;
        }
    }

    private sealed class InvocationProbe(Func<StepContext, ValueTask<Result<int>>> run) : IStep<int>
    {
        private static readonly Plan<InvocationProbe, int> s_plan = new(
            PlanNode.LeafAsync<InvocationProbe, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private ValueTask<Result<int>> Execute(StepContext context) => run(context);
    }
}
