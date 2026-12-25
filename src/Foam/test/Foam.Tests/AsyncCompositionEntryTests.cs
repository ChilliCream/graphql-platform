using Foam.Tests.FixedExecution;
using static Foam.Flow;
using static Foam.Tests.Steps;

namespace Foam.Tests;

public sealed class AsyncCompositionEntryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_PreserveCallerAmbient_When_TheCompiledCompositionWritesIt(bool suspend)
    {
        // arrange
        var probe = new ExecutionProbe(suspend) { Ambient = { Value = 3 } };
        var step = new FixedFluent(probe);

        // act
        var pending = step.RunAsync(default);
        var completedAtReturn = pending.IsCompleted;
        var ambientAtReturn = probe.Ambient.Value;
        probe.Resume();
        var result = await pending;

        // assert
        Assert.Equal(!suspend, completedAtReturn);
        Assert.Equal(3, ambientAtReturn);
        Assert.Equal(3, probe.Ambient.Value);
        Assert.Equal(42, result.Value);
        Assert.Equal(["build seed:3", "seed:3", "build check:7", "check:7", "build finish:7", "finish:7"], probe.Events);
    }

    [Fact]
    public async Task RunAsync_Should_ReturnACanceledTask_When_CanceledBeforeTheFirstFactory()
    {
        // arrange
        var calls = new List<string>();
        var token = new CancellationToken(canceled: true);
        var context = StepRuntime.Default.CreateContext(cancellationToken: token);
        var step = new EntryComposition(() => { calls.Add("factory"); return 41; }, null);

        // act
        var direct = step.RunAsync(context).AsTask();
        var walked = context
            .Runtime.RunAsync(EntryComposition.Plan.RewriteWithoutCompiledMethods(), step, context)
            .AsTask();

        // assert
        Assert.True(direct.IsCanceled);
        Assert.True(walked.IsCanceled);
        Assert.Equal(token, (await Assert.ThrowsAnyAsync<OperationCanceledException>(() => direct)).CancellationToken);
        Assert.Equal(token, (await Assert.ThrowsAnyAsync<OperationCanceledException>(() => walked)).CancellationToken);
        Assert.Empty(calls);
    }

    [Theory]
    [InlineData("success")]
    [InlineData("factory-fault")]
    [InlineData("factory-cancellation")]
    [InlineData("leaf-cancellation")]
    public async Task RunAsync_Should_MatchTheNodeWalk_When_RunningInsideAndOutsideTranslatingProvide(string outcome)
    {
        // arrange
        using var supplied = new CancellationTokenSource();
        Exception? failure = outcome switch
        {
            "factory-fault" => new InvalidOperationException("factory"),
            "factory-cancellation" or "leaf-cancellation" => new OperationCanceledException(supplied.Token),
            _ => null
        };
        var ambient = new AsyncLocal<int> { Value = 3 };
        var walkedPlan = EntryComposition.Plan.RewriteWithoutCompiledMethods();
        Assert.True(EntryComposition.Plan.Root.HasCompiledMethod);

        foreach (var scoped in new[] { false, true })
        {
            var directCalls = new List<string>();
            var walkedCalls = new List<string>();

            // act
            var direct = Start(false, scoped, directCalls);
            var walked = Start(true, scoped, walkedCalls);

            // assert
            Assert.Equal(3, ambient.Value);
            Assert.Equal(walked.Status, direct.Status);
            if (failure is null)
            {
                Assert.Equal(42, (await direct).Value);
                Assert.Equal(42, (await walked).Value);
            }
            else
            {
                Assert.Equal(failure is OperationCanceledException ? TaskStatus.Canceled : TaskStatus.Faulted, direct.Status);
                Assert.Same(failure, await Record.ExceptionAsync(() => direct));
                Assert.Same(failure, await Record.ExceptionAsync(() => walked));
            }
            Assert.Equal(scoped ? ["factory", "release"] : ["factory"], directCalls);
            Assert.Equal(walkedCalls, directCalls);
        }

        Task<Result<int>> Start(bool walk, bool scoped, List<string> calls)
        {
            var step = new EntryComposition(() =>
            {
                calls.Add("factory");
                ambient.Value = 7;
                return outcome.StartsWith("factory", StringComparison.Ordinal) ? throw failure! : 41;
            }, failure);
            var entry = new CallbackStep<int>(context =>
            {
                var before = ambient.Value;
                // Check at the child boundary, before Provide restores its own caller's context.
                var pending = walk ? context.Runtime.RunAsync(walkedPlan, step, context) : step.RunAsync(context);
                Assert.Equal(before, ambient.Value);
                return pending;
            });
            if (!scoped)
            {
                return StepRuntime.Default.ExecuteAsync(entry, default).AsTask();
            }

            var release = new CallbackStep<Unit>(_ =>
            {
                calls.Add("release");
                return new(Ok());
            });
            return Provide(entry.Finally(release), supplied.Token, () => Error("translated"))
                .RunAsync(default)
                .AsTask();
        }
    }

    [Fact]
    public async Task RunAsync_Should_PreserveBothExceptions_When_TheScopedBodyAndReleaseThrow()
    {
        // arrange
        using var supplied = new CancellationTokenSource();
        var bodyError = new InvalidOperationException("body");
        var releaseError = new InvalidOperationException("release");
        var step = new EntryComposition(() => 41, bodyError);
        var walkedPlan = EntryComposition.Plan.RewriteWithoutCompiledMethods();
        var release = new CallbackStep<Unit>(_ => throw releaseError);

        // act
        var generated = await Run(new CallbackStep<int>(step.RunAsync));
        var walked = await Run(new CallbackStep<int>(context => context.Runtime.RunAsync(walkedPlan, step, context)));

        // assert
        Assert.Equal(walked.Message, generated.Message);
        Assert.Same(bodyError, walked.BodyException);
        Assert.Same(walked.BodyException, generated.BodyException);
        Assert.Same(releaseError, walked.InnerException);
        Assert.Same(walked.InnerException, generated.InnerException);
        Assert.Null(walked.BodyFailure);
        Assert.Null(generated.BodyFailure);

        Task<CleanupException> Run(IStep<int> body)
            => Assert.ThrowsAsync<CleanupException>(() =>
                TestExecutor
                    .ExecuteAsync(
                        Provide(body.Finally(release), supplied.Token, () => Error("translated")),
                        cancellationToken: TestContext.Current.CancellationToken)
                    .AsTask()
            );
    }

    private sealed record CallbackStep<T>(Func<StepContext, ValueTask<Result<T>>> Run) : IStep<T>
    {
        private static readonly Plan<CallbackStep<T>, T> s_plan = new(
            PlanNode.LeafAsync<CallbackStep<T>, T>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<T> IStep<T>.Plan => s_plan;

        private ValueTask<Result<T>> Execute(StepContext context) => Run(context);
    }
}

[Step]
internal sealed partial record EntryComposition(Func<int> Create, Exception? Error)
{
    private IStep<int> Execute() => EntryValue(Create(), Error).Map(value => value + 1);
}

[Step]
internal sealed partial record EntryValue(int Value, Exception? Error)
{
    private ValueTask<int> Execute() => Error is null ? new(Value) : ValueTask.FromException<int>(Error);
}
