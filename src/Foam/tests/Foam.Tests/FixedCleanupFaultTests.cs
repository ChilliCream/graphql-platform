using static Foam.Flow;

namespace Foam.Tests;

public class FixedCleanupFaultTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Provide_Should_PropagateFixedReleaseFault_When_ASiblingAcknowledgesCancellation(
        bool suspendRelease, bool invokeNamed)
    {
        // arrange
        using var supplied = new CancellationTokenSource();
        var fault = new OperationCanceledException(supplied.Token);
        var calls = new List<string>();
        var releaseStarted = new TaskCompletionSource();
        var releaseGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var siblingGate = new TaskCompletionSource();
        Task<Result<int>>? sibling = null;
        var cleanup = new DelegateStep<int>(_ =>
        {
            calls.Add("body");
            return new(Ok(17));
        }).Finally(new DelegateStep<Unit>(async _ =>
        {
            calls.Add("release");
            releaseStarted.SetResult();
            if (suspendRelease)
            {
                await releaseGate.Task.ConfigureAwait(false);
            }

            supplied.Cancel();
            throw fault;
        }));
        IStep<int> sequence = new FixedCleanupSequence(new(
            ExecuteBody,
            value =>
            {
                calls.Add("construct tail");
                return value;
            },
            _ => calls.Add("run tail")));
        var wrapper = new DelegateStep<int>(context =>
        {
            sibling = context.InvokeAsync(new DelegateStep<int>(async _ =>
            {
                calls.Add("start sibling");
                await siblingGate.Task.ConfigureAwait(false);
                calls.Add("acknowledge cancellation");
                throw fault;
            })).AsTask();
            return invokeNamed ? context.InvokeAsync(sequence) : sequence.RunAsync(context);
        });
        async ValueTask<Result<int>> ExecuteBody(StepContext context)
        {
            try
            {
                return await context.InvokeAsync(cleanup);
            }
            catch (CleanupException exception) when (ReferenceEquals(fault, exception.InnerException))
            {
                siblingGate.SetResult();
                try
                {
                    await sibling!;
                }
                catch (OperationCanceledException siblingFault) when (ReferenceEquals(fault, siblingFault))
                {
                    calls.Add("finish sibling");
                }
                throw;
            }
        }

        var plan = Provide(
            wrapper,
            supplied.Token,
            () =>
            {
                calls.Add("translate cancellation");
                return Error("elapsed");
            });
        var cancellationToken = TestContext.Current.CancellationToken;

        // act
        var pending = await Task.Factory.StartNew(
            () => TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask(),
            cancellationToken,
            TaskCreationOptions.None,
            TaskScheduler.Default);
        var dispatchState = (
            HasReleaseStarted: releaseStarted.Task.IsCompletedSuccessfully,
            IsPending: !pending.IsCompleted);
        if (suspendRelease)
        {
            releaseGate.SetResult();
        }

        var error = await Assert.ThrowsAsync<CleanupException>(() => pending.WaitAsync(cancellationToken));

        // assert
        Assert.Equal((true, suspendRelease), dispatchState);
        Assert.Same(fault, error.InnerException);
        Assert.Null(error.BodyException);
        Assert.Null(error.BodyFailure);
        Assert.Equal("FOAM923", error.Data["foam.code"]);
        Assert.Equal(["start sibling", "body", "release", "acknowledge cancellation", "finish sibling"], calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Provide_Should_TranslateDeferredConstructionCancellation_When_TheSameReleaseFaultWasHandled(
        bool invokeNamed)
    {
        // arrange
        using var supplied = new CancellationTokenSource();
        var fault = new OperationCanceledException(supplied.Token);
        var calls = new List<string>();
        var cleanup = new DelegateStep<int>(_ => new(Ok(17))).Finally(new DelegateStep<Unit>(_ =>
        {
            calls.Add("release");
            throw fault;
        }));
        IStep<int> sequence = new FixedCleanupSequence(new(
            _ =>
            {
                calls.Add("body");
                return new(Ok(17));
            },
            _ =>
            {
                calls.Add("construct tail");
                supplied.Cancel();
                throw fault;
            },
            _ => calls.Add("run tail")));
        var wrapper = new DelegateStep<int>(async context =>
        {
            try
            {
                await context.InvokeAsync(cleanup).ConfigureAwait(false);
            }
            catch (CleanupException exception) when (ReferenceEquals(fault, exception.InnerException))
            {
                calls.Add("handle release");
            }

            return await (invokeNamed ? context.InvokeAsync(sequence) : sequence.RunAsync(context))
                .ConfigureAwait(false);
        });
        var plan = Provide(
            wrapper,
            supplied.Token,
            () =>
            {
                calls.Add("translate cancellation");
                return Error("elapsed");
            });

        // act
        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("elapsed", result.Error.Value);
        Assert.Equal(["release", "handle release", "body", "construct tail", "translate cancellation"], calls);
    }

    private sealed class DelegateStep<T>(Func<StepContext, ValueTask<Result<T>>> run) : IStep<T>
    {
        private static readonly Plan<DelegateStep<T>, T> s_plan = new(
            PlanNode.LeafAsync<DelegateStep<T>, T>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<T> IStep<T>.Plan => s_plan;

        private ValueTask<Result<T>> Execute(StepContext context) => run(context);
    }
}
