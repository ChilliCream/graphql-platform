using static Foam.Flow;

namespace Foam.Tests;

public class CancellationAdmissionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_RefuseTheRegion_When_CancelledBeforeFinally(bool generated)
    {
        // arrange
        var calls = new List<string>();
        var plan = new CancellationCleanupPlan(new(
            _ =>
            {
                calls.Add("body");
                return 1;
            },
            _ =>
            {
                calls.Add("release");
            }));
        var context = StepRuntime.Default.CreateContext(cancellationToken: new CancellationToken(true));
        IStep<int> step = generated ? plan : plan.BuildFluent();

        // act
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => step.RunAsync(context).AsTask());

        // assert
        Assert.Equal(context.CancellationToken, error.CancellationToken);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task Provide_Should_RefuseTheChild_When_TheSuppliedTokenIsAlreadyCancelled()
    {
        // arrange
        var calls = 0;
        var supplied = new CancellationToken(true);
        var plan = Provide(new CancellationProbe<int>(_ => Ok(++calls)), supplied);

        // act
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            RunAsync(plan, TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Equal(supplied, error.CancellationToken);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Provide_Should_TranslateTheRefusal_When_ItOwnsTheSuppliedToken()
    {
        // arrange
        var calls = 0;
        var failure = new object();
        var plan = Provide(
            new CancellationProbe<int>(_ => Ok(++calls)),
            new CancellationToken(true),
            () => Error(failure));

        // act
        var result = await RunAsync(plan, TestContext.Current.CancellationToken);

        // assert
        Assert.Same(failure, result.Error.Value);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Provide_Should_KeepCallerCancellation_When_AReplacementTokenIsAvailable()
    {
        // arrange
        var calls = 0;
        var token = new CancellationToken(true);
        var context = StepRuntime.Default.CreateContext(cancellationToken: token);
        var plan = Provide(new CancellationProbe<int>(_ => Ok(++calls)), CancellationToken.None);

        // act
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => plan.RunAsync(context).AsTask());

        // assert
        Assert.Equal(token, error.CancellationToken);
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvokeAsync_Should_ReturnTheValue_When_InvokingACompletedStructuralStep(bool typed)
    {
        // arrange
        var plan = new StepInvocation(typed);

        // act
        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(17, result.Value);
    }

    [Fact]
    public async Task RunAsync_Should_FinishTheMapping_When_TheSourceReturnsAfterCancellation()
    {
        // arrange
        using var caller = new CancellationTokenSource();
        var source = new CancellationProbe<int>(_ =>
        {
            caller.Cancel();
            return Ok(17);
        });
        var plan = source.Map(value => value + 1);

        // act
        var result = await RunAsync(plan, caller.Token);

        // assert
        Assert.Equal(18, result.Value);
    }

    [Fact]
    public async Task RunAsync_Should_TranslateACompletedFailure_When_TheSourceReturnsAfterCancellation()
    {
        // arrange
        using var caller = new CancellationTokenSource();
        var source = new CancellationProbe<int>(_ =>
        {
            caller.Cancel();
            return Error("missing");
        });
        var plan = source.MapError(failure => failure switch { string error => error.Length, _ => failure });

        // act
        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: caller.Token);

        // assert
        Assert.Equal(7, result.Error.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_RejectACompletedValue_When_TheSourceReturnsAfterCancellation(bool generated)
    {
        // arrange
        using var caller = new CancellationTokenSource();
        var source = new CancellationProbe<int>(_ =>
        {
            caller.Cancel();
            return Ok(17);
        });
        var context = StepRuntime.Default.CreateContext(cancellationToken: caller.Token);

        // act
        var result = generated
            ? await new RejectCompletedValue(source).RunAsync(context)
            : await RunRejectingPlanAsync(source, context);

        // assert
        Assert.Equal(typeof(int), result.Error.Type);
        Assert.Equal(17, result.Error.Value);
    }

    [Fact]
    public async Task RunAsync_Should_RefuseTheContinuationFactory_When_TheSourceReturnsAfterCancellation()
    {
        // arrange
        using var caller = new CancellationTokenSource();
        var calls = 0;
        var source = new CancellationProbe<int>(_ =>
        {
            caller.Cancel();
            return Ok(17);
        });
        var plan = source.Map(value => value + 1).Then(value =>
        {
            calls++;
            return Ok(value + 1);
        });

        // act
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => RunAsync(plan, caller.Token));

        // assert
        Assert.Equal(caller.Token, error.CancellationToken);
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InvokeAsync_Should_RefuseAnOpaqueChild_When_TheContextIsAlreadyCanceled(bool typed)
    {
        // arrange
        var calls = 0;
        var step = new CancellationProbe<int>(_ => Ok(++calls));
        var token = new CancellationToken(true);
        var context = StepRuntime.Default.CreateContext(cancellationToken: token);

        // act
        var error = Record.Exception(() =>
        {
            _ = typed
                ? context.CallAsync<int, CancellationProbe<int>>(step, typeof(CancellationAdmissionTests), 1)
                : context.InvokeAsync(step);
        });

        // assert
        Assert.Equal(token, Assert.IsType<OperationCanceledException>(error).CancellationToken);
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_RunTheAdmittedChild_When_ItsFactoryCancelsTheToken(bool completed)
    {
        // arrange
        using var caller = new CancellationTokenSource();
        var plan = Ok().Then<Unit, int>(CreateChild);

        IStep<int> CreateChild(Unit _)
        {
            caller.Cancel();
            return completed ? Ok(17) : new CancellationProbe<int>(_ => Ok(17));
        }

        // act
        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: caller.Token);

        // assert
        Assert.Equal(17, result.Value);
    }

    private static ValueTask<Result<Unit>> RunRejectingPlanAsync(CancellationProbe<int> source, StepContext context)
    {
        // A new step would need cancellation admission. Use a terminal outcome instead.
        var first = PlanNode.CallAsync<CancellationProbe<int>, CancellationProbe<int>, int>(
            static (ref root, _) => root);
        var value = PlanNode.Parameter<int>("value");
        var reject = PlanNode.Fail<CancellationProbe<int>, Unit>((ref _, scope) => Error(scope.Get(value)));
        return PlanNode.RunAsync(PlanNode.Then(first, PlanNode.Lambda(value, reject)), source, context);
    }

    [Fact]
    public async Task RunAsync_Should_RunTheAdmittedStructCheck_When_ItsFactoryCancelsTheToken()
    {
        // arrange
        using var caller = new CancellationTokenSource();
        var plan = ((IStep<int>)new CancellationProbe<int>(_ => Ok(17))).Then(_ =>
        {
            caller.Cancel();
            return new AdmittedCheck(FaultsAsCanceled: false);
        });
        var context = StepRuntime.Default.CreateContext(cancellationToken: caller.Token);

        // act
        var result = await plan.RunAsync(context);

        // assert
        Assert.True(result.IsOk);
    }

    [Fact]
    public async Task RunAsync_Should_EndCanceled_When_AnAdmittedLeafReturnsAFaultedCancellation()
    {
        // arrange
        var plan = new Plan<AdmittedCheck, Unit>(
            PlanNode.CallAsync<AdmittedCheck, AdmittedCheck, Unit>(static (ref _, _) => new(FaultsAsCanceled: true)));

        // act
        var pending = StepRuntime.Default.RunAsync(plan, new AdmittedCheck(FaultsAsCanceled: false), default).AsTask();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);

        // assert
        Assert.True(pending.IsCanceled);
    }

    private static Task<Result<T>> RunAsync<T>(IStep<T> step, CancellationToken cancellationToken)
        => TestExecutor.ExecuteAsync(step, cancellationToken: cancellationToken).AsTask();

    private sealed class StepInvocation(bool typed) : IStep<int>
    {
        private static readonly Plan<StepInvocation, int> s_plan = new(
            PlanNode.LeafAsync<StepInvocation, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private ValueTask<Result<int>> Execute(StepContext context)
            => typed
                ? context.CallAsync<int, Result<int>>(Ok(17), typeof(StepInvocation), 1)
                : context.InvokeAsync(Ok(17));
    }
}

internal sealed class CancellationProbe<T>(Func<StepContext, Result<T>> run) : IStep<T>
{
    private static readonly Plan<CancellationProbe<T>, T> s_plan = new(
        PlanNode.LeafAsync<CancellationProbe<T>, T>(
            static (ref step, context) => step.Execute(context),
            CallContract.Empty,
            []));

    IPlan<T> IStep<T>.Plan => s_plan;

    private ValueTask<Result<T>> Execute(StepContext context) => new(run(context));
}

internal sealed record CleanupProbe(Func<StepContext, int> Body, Action<StepContext> Release);

[Step]
internal sealed partial record CancellationCleanupPlan(CleanupProbe Probe)
{
    internal IStep<int> BuildFluent() => Execute();

    private IStep<int> Execute() => new CleanupBody(Probe).Finally(new CleanupRelease(Probe));
}

internal readonly record struct AdmittedCheck(bool FaultsAsCanceled) : IStep<Unit>
{
    private static readonly Plan<AdmittedCheck, Unit> s_plan = new(
        PlanNode.LeafAsync<AdmittedCheck, Unit>(static (ref step, _) => step.Execute(), CallContract.Empty, []));

    IPlan<Unit> IStep<Unit>.Plan => s_plan;

    private ValueTask<Result<Unit>> Execute()
        => FaultsAsCanceled ? ValueTask.FromException<Result<Unit>>(new OperationCanceledException()) : new(Ok());
}

[Step]
internal readonly partial record struct CleanupBody(CleanupProbe Probe)
{
    private Result<int> Execute(StepContext context) => Ok(Probe.Body(context));
}

[Step]
internal readonly partial record struct CleanupRelease(CleanupProbe Probe)
{
    private Result<Unit> Execute(StepContext context)
    {
        Probe.Release(context);
        return Ok();
    }
}

[Step]
internal sealed partial record RejectCompletedValue(CancellationProbe<int> Source)
{
    private IStep<Unit> Execute() => Source.Then<int, Result<Unit>>(value => Error(value));
}
