using Foam.Testing;
using static Foam.Flow;

namespace Foam.Tests;

public class CleanupCancellationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_PropagateTheReleaseException_When_TheBodySucceeds(bool generated)
    {
        // arrange
        var fault = new IOException();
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
                throw fault;
            }));
        IStep<int> step = generated ? plan : plan.BuildFluent();

        // act
        var error = await Assert.ThrowsAsync<IOException>(() => RunAsync(step, TestContext.Current.CancellationToken));

        // assert
        Assert.Same(fault, error);
        Assert.Equal(["body", "release"], calls);

        if (generated)
        {
            var report = await PlanParity.CompareAsync(CancellationCleanupPlan.Plan, () =>
            {
                var events = new List<string>();
                return new(new CancellationCleanupPlan(new(
                    _ =>
                    {
                        events.Add("body");
                        return 1;
                    },
                    _ =>
                    {
                        events.Add("release");
                        throw fault;
                    })), default)
                {
                    EventSnapshot = () => events
                };
            });
            Assert.True(report.HasCompiledRoot);
            report.EnsureEquivalent();
        }
    }

    [Fact]
    public async Task Using_Should_RefuseAcquisition_When_TheRequestIsAlreadyCancelled()
    {
        // arrange
        var calls = new List<string>();
        var acquire = new CancellationProbe<int>(_ =>
        {
            calls.Add("acquire");
            return Ok(11);
        });
        var release = new CancellationProbe<Unit>(_ =>
        {
            calls.Add("release");
            return Ok();
        });
        var plan = Using(acquire, value => Ok(value), _ => release);
        var context = StepRuntime.Default.CreateContext(cancellationToken: new CancellationToken(true));

        // act
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => plan.RunAsync(context).AsTask());

        // assert
        Assert.Equal(context.CancellationToken, error.CancellationToken);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task Using_Should_ReleaseInsideTheMaskedScope_When_CancellationArrivesDuringRelease()
    {
        // arrange
        using var outer = new CancellationTokenSource();
        using var body = new CancellationTokenSource();
        using var inner = new CancellationTokenSource();
        var releaseStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new List<(CancellationToken Execution, CancellationToken Required,
            CancellationToken? Optional, int Resource)>();
        var record = new CancellationProbe<Unit>(context =>
        {
            seen.Add((context.CancellationToken, context.GetScoped<CancellationToken>(),
                context.FindScoped<CancellationToken?>(), context.GetScoped<int>()));
            return Ok();
        });
        var depth = Provide(Provide(record, inner.Token), 7);
        var wrapped = Provide(depth, body.Token, () => throw new InvalidOperationException());
        var release = new AsyncCleanup(async context =>
        {
            releaseStarted.SetResult();
            await continueRelease.Task.ConfigureAwait(false);
            return await context.InvokeAsync(record.Then(wrapped)).ConfigureAwait(false);
        });
        var work = Using(Ok(11), id => Ok(id), _ => release);
        var plan = Provide(Provide(Provide(work, body.Token).Do(record), outer.Token), 3);

        // act
        var pending = RunAsync(plan, TestContext.Current.CancellationToken);
        await releaseStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
        body.Cancel();
        inner.Cancel();
        continueRelease.SetResult();
        var result = await pending;

        // assert
        Assert.Equal(11, result.Value);
        Assert.Equal([
            (CancellationToken.None, CancellationToken.None, (CancellationToken?)CancellationToken.None, 3),
            (CancellationToken.None, CancellationToken.None, (CancellationToken?)CancellationToken.None, 7),
            (outer.Token, outer.Token, (CancellationToken?)outer.Token, 3)
        ], seen);
    }

    [Fact]
    public async Task Provide_Should_PropagateInsteadOfTranslating_When_AReleaseCancelsItsOwnToken()
    {
        // arrange
        using var supplied = new CancellationTokenSource();
        var fault = new OperationCanceledException(supplied.Token);
        var translated = false;
        var release = Provide(
            new CancellationProbe<Unit>(_ =>
            {
                supplied.Cancel();
                throw fault;
            }),
            supplied.Token,
            () =>
            {
                translated = true;
                return Error("deadline");
            });
        var plan = Ok(17).Finally(release);

        // act
        var error = await Assert.ThrowsAsync<CleanupException>(() =>
            RunAsync(plan, TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Same(fault, error.InnerException);
        Assert.Null(error.BodyException);
        Assert.Null(error.BodyFailure);
        Assert.Equal("FOAM923", error.Data["foam.code"]);
        Assert.False(translated);
    }

    [Fact]
    public async Task Finally_Should_UnwindTheOuterRelease_When_AnInterruptedBodyHasAFaultyRelease()
    {
        // arrange
        using var request = new CancellationTokenSource();
        var calls = new List<string>();
        var releaseFault = new IOException();
        var interrupted = new OperationCanceledException(request.Token);
        var step = new CancellationProbe<int>(_ =>
        {
            calls.Add("body");
            request.Cancel();
            throw interrupted;
        });
        var inner = new CancellationProbe<Unit>(_ =>
        {
            calls.Add("inner release");
            throw releaseFault;
        });
        var outer = new CancellationProbe<Unit>(_ =>
        {
            calls.Add("outer release");
            return Ok();
        });
        var plan = step.Finally(inner).Finally(outer);

        // act
        var error = await Assert.ThrowsAsync<CleanupException>(() => RunAsync(plan, request.Token));

        // assert
        Assert.Same(interrupted, error.BodyException);
        Assert.Same(releaseFault, error.InnerException);
        Assert.Equal(["body", "inner release", "outer release"], calls);
    }

    [Fact]
    public async Task Provide_Should_PropagateTheReleaseFault_When_ItCarriesTheSuppliedToken()
    {
        // arrange
        using var supplied = new CancellationTokenSource();
        var fault = new OperationCanceledException(supplied.Token);
        var calls = new List<string>();
        var release = new CancellationProbe<Unit>(_ =>
        {
            calls.Add("release");
            supplied.Cancel();
            throw fault;
        });
        var child = Provide(Ok(17).Finally(release), supplied.Token);
        var plan = Provide(
                child,
                supplied.Token,
                () =>
                {
                    calls.Add("translate");
                    return Error("deadline");
                })
            .OrElse(
                new CancellationProbe<int>(_ =>
                {
                    calls.Add("recover");
                    return Ok(42);
                }));

        // act
        var error = await Assert.ThrowsAsync<CleanupException>(() =>
            RunAsync(plan, TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Same(fault, error.InnerException);
        Assert.Null(error.BodyException);
        Assert.Null(error.BodyFailure);
        Assert.Equal("FOAM923", error.Data["foam.code"]);
        Assert.Equal(["release"], calls);
    }

    [Fact]
    public async Task RunAsync_Should_ReportAReleaseFault_When_ItCarriesTheRequestToken()
    {
        // arrange
        using var request = new CancellationTokenSource();
        var fault = new OperationCanceledException(request.Token);
        var plan = new CancellationCleanupPlan(
            new(
                _ => 17,
                _ =>
                {
                    request.Cancel();
                    throw fault;
                }));

        // act
        var pending = TestExecutor.ExecuteAsync(plan, cancellationToken: request.Token).AsTask();
        var error = await Assert.ThrowsAsync<CleanupException>(() => pending);

        // assert
        Assert.Same(fault, error.InnerException);
        Assert.Null(error.BodyException);
        Assert.Null(error.BodyFailure);
        Assert.Equal("FOAM923", error.Data["foam.code"]);
        Assert.True(pending.IsFaulted);
    }

    private static Task<Result<T>> RunAsync<T>(IStep<T> step, CancellationToken cancellationToken)
        => TestExecutor.ExecuteAsync(step, cancellationToken: cancellationToken).AsTask();

    private sealed class AsyncCleanup(Func<StepContext, ValueTask<Result<Unit>>> run) : IStep<Unit>
    {
        private static readonly Plan<AsyncCleanup, Unit> s_plan = new(
            PlanNode.LeafAsync<AsyncCleanup, Unit>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<Unit> IStep<Unit>.Plan => s_plan;

        private ValueTask<Result<Unit>> Execute(StepContext context) => run(context);
    }
}
