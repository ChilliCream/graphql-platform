using System.Threading.Tasks.Sources;
using Foam.Resilience.Tests.PlanRewriting;
using static Foam.Flow;
using static Foam.Resilience.Schedule;

namespace Foam.Resilience.Tests;

public class TimeoutTests
{
    private static readonly TimeSpan s_duration = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan s_testLimit = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task RunAsync_Should_CancelTheSuspendedChild_When_TimeoutExpires()
    {
        // arrange
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new ManualTimeProvider();
        var suspended = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var child = new AsyncProbe<int>(async context =>
        {
            var wait = Task.Delay(Timeout.InfiniteTimeSpan, context.CancellationToken);
            suspended.SetResult(context.CancellationToken);
            await wait;
            return Ok(42);
        });
        var step = new TimeoutPlanWithSuspendedChild(child, s_duration, clock);

        // act
        var run = TestExecutor.ExecuteAsync(step, cancellationToken: cancellationToken).AsTask();
        var childToken = await suspended.Task.WaitAsync(s_testLimit, cancellationToken);
        var wasPending = !run.IsCompleted;
        clock.Advance(s_duration);
        var result = await run.WaitAsync(s_testLimit, cancellationToken);

        // assert
        Assert.True(wasPending);
        Assert.True(childToken.IsCancellationRequested);
        Assert.Equal(new TimedOut(s_duration), result.Error.Value);
    }

    [Theory]
    [InlineData(5, false)]
    [InlineData(6, true)]
    [InlineData(8, true)]
    public async Task Timeout_Should_ReportTheEarliestOwner_When_AcknowledgementFollowsBothDeadlines(int innerSeconds, bool inheritsOuter)
    {
        // arrange
        var clock = new ManualTimeProvider();
        var innerClock = new ManualTimeProvider();
        var outerDuration = TimeSpan.FromSeconds(10);
        var innerDuration = TimeSpan.FromSeconds(innerSeconds);
        var innerStart = TimeSpan.FromSeconds(4);
        var firstDeadline = TimeSpan.FromSeconds(inheritsOuter ? 10 : 4 + innerSeconds);
        CancellationToken outerToken = default;
        var entered = new TaskCompletionSource<(CancellationToken Current, CancellationToken Scoped)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var acknowledge = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var enterInner = new Probe<Unit>(context =>
        {
            outerToken = context.CancellationToken;
            clock.Advance(innerStart);
            return Ok();
        });
        var child = new AsyncProbe<int>(async context =>
        {
            entered.SetResult((context.CancellationToken, context.GetScoped<CancellationToken>()));
            await acknowledge.Task;
            context.CancellationToken.ThrowIfCancellationRequested();
            return Ok(7);
        });
        var plan = Provide(
            enterInner
                .Then(_ => Provide(child.Timeout(innerDuration), (TimeProvider)innerClock))
                .Timeout(outerDuration),
            (TimeProvider)clock);

        // act
        var run = TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask();
        var (childToken, scopedToken) = await entered.Task
            .WaitAsync(s_testLimit, TestContext.Current.CancellationToken);
        clock.Advance(firstDeadline - innerStart - TimeSpan.FromSeconds(1));
        var beforeFirst = childToken.IsCancellationRequested;
        clock.Advance(TimeSpan.FromSeconds(1));
        var atFirst = childToken.IsCancellationRequested;
        clock.Advance(outerDuration);
        var outerAtAcknowledgement = outerToken.IsCancellationRequested;
        acknowledge.SetResult();
        var result = await run.WaitAsync(s_testLimit, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal((false, true, true), (beforeFirst, atFirst, outerAtAcknowledgement));
        Assert.Equal(new TimedOut(inheritsOuter ? outerDuration : innerDuration), result.Error.Value);
        Assert.Equal((inheritsOuter, childToken), (outerToken == childToken, scopedToken));
        Assert.Equal((inheritsOuter ? 1 : 2, 0), (clock.TimerCount, innerClock.TimerCount));
    }

    [Fact]
    public async Task Timeout_Should_PreserveAnIndependentValue_When_OperationFinishesLate()
    {
        // arrange
        var clock = new ManualTimeProvider();
        using var caller = new CancellationTokenSource();
        var child = new Probe<int>(context =>
        {
            clock.Advance(s_duration * 2);
            caller.Cancel();
            return Ok(context.CancellationToken.IsCancellationRequested ? 7 : 0);
        });
        var plan = Provide(child.Timeout(s_duration).Timeout(s_duration * 2), (TimeProvider)clock);

        // act
        var result = await TestExecutor
            .ExecuteAsync(plan, cancellationToken: caller.Token)
            .AsTask()
            .WaitAsync(s_testLimit, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(7, result.Value);
    }

    [Fact]
    public async Task Timeout_Should_PropagateTheProvidedCaller_When_AChildScopeReplacesCancellation()
    {
        // arrange
        var clock = new ManualTimeProvider();
        using var caller = new CancellationTokenSource();
        using var replacement = new CancellationTokenSource();
        var child = new Probe<int>(context =>
        {
            caller.Cancel();
            if (context.CancellationToken.IsCancellationRequested)
            {
                return Ok(0);
            }

            replacement.Cancel();
            context.CancellationToken.ThrowIfCancellationRequested();
            return Ok(7);
        });
        var plan = Provide(
            Provide(child.Timeout(s_duration * 2), replacement.Token).Timeout(s_duration),
            (TimeProvider)clock);

        // act
        var actual = await Record.ExceptionAsync(() =>
            TestExecutor
                .ExecuteAsync(plan, cancellationToken: caller.Token)
                .AsTask()
                .WaitAsync(s_testLimit, TestContext.Current.CancellationToken)
        );

        // assert
        var cancellation = Assert.IsType<OperationCanceledException>(actual, exactMatch: false);
        Assert.Equal(replacement.Token, cancellation.CancellationToken);
        Assert.Equal(2, clock.TimerCount);
    }

    [Fact]
    public async Task Timeout_Should_PreserveAnIndependentFailure_When_OperationFinishesLate()
    {
        // arrange
        var clock = new ManualTimeProvider();
        var failure = new Busy();
        var child = new Probe<int>(context =>
        {
            clock.Advance(s_duration * 2);
            return context.CancellationToken.IsCancellationRequested ? Error(failure) : Ok(0);
        });
        var plan = Provide(child.Timeout(s_duration).Timeout(s_duration * 2), (TimeProvider)clock);

        // act
        var result = await TestExecutor
            .ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken)
            .AsTask()
            .WaitAsync(s_testLimit, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(typeof(Busy), result.Error.Type);
        Assert.Same(failure, result.Error.Value);
    }

    [Fact]
    public async Task Timeout_Should_PreserveAnIndependentFault_When_OperationFinishesLate()
    {
        // arrange
        var clock = new ManualTimeProvider();
        var fault = new InvalidOperationException("The operation failed independently.");
        var child = new Probe<int>(context =>
        {
            clock.Advance(s_duration * 2);
            return context.CancellationToken.IsCancellationRequested ? throw fault : Ok(0);
        });
        var plan = Provide(child.Timeout(s_duration).Timeout(s_duration * 2), (TimeProvider)clock);

        // act
        var actual = await Record.ExceptionAsync(() =>
            TestExecutor
                .ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
                .WaitAsync(s_testLimit, TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Same(fault, actual);
    }

    [Fact]
    public async Task Timeout_Should_PreserveUnrelatedCancellation_When_BothDeadlinesHaveElapsed()
    {
        // arrange
        var clock = new ManualTimeProvider();
        using var unrelated = new CancellationTokenSource();
        unrelated.Cancel();
        var fault = new OperationCanceledException("A separate operation was cancelled.", unrelated.Token);
        var child = new Probe<int>(context =>
        {
            clock.Advance(s_duration * 2);
            return context.CancellationToken.IsCancellationRequested ? throw fault : Ok(0);
        });
        var plan = Provide(child.Timeout(s_duration).Timeout(s_duration * 2), (TimeProvider)clock);

        // act
        var actual = await Record.ExceptionAsync(() =>
            TestExecutor
                .ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
                .WaitAsync(s_testLimit, TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Same(fault, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Timeout_Should_PropagateCallerCancellation_When_TheChildAcknowledges(bool deadlinesElapsed)
    {
        // arrange
        var clock = new ManualTimeProvider();
        using var caller = new CancellationTokenSource();
        var child = new Probe<int>(context =>
        {
            if (deadlinesElapsed)
            {
                clock.Advance(s_duration * 3);
            }

            caller.Cancel();
            context.CancellationToken.ThrowIfCancellationRequested();
            return Ok(1);
        });
        var plan = Provide(child.Timeout(s_duration).Timeout(s_duration * 2), (TimeProvider)clock);

        // act
        var actual = await Record.ExceptionAsync(() =>
            TestExecutor
                .ExecuteAsync(plan, cancellationToken: caller.Token)
                .AsTask()
                .WaitAsync(s_testLimit, TestContext.Current.CancellationToken)
        );

        // assert
        var cancellation = Assert.IsType<OperationCanceledException>(actual, exactMatch: false);
        Assert.Equal(caller.Token, cancellation.CancellationToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Timeout_Should_RelayCallerCancellation_When_TheCallerHasNotRunItsLinks(bool callbackThrows)
    {
        // arrange
        var clock = new ManualTimeProvider();
        var testCancellation = TestContext.Current.CancellationToken;
        using var caller = new CancellationTokenSource();
        using var releaseCaller = new ManualResetEventSlim();
        using var releaseCallback = new ManualResetEventSlim();
        var callbackFault = new InvalidOperationException("The deadline callback failed.");
        var callerEntered = new TaskCompletionSource<(bool Caller, bool Outer, bool Inner)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var callbackEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var childEntered = new TaskCompletionSource<CancellationToken>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var acknowledge = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken outerToken = default;
        var enterInner = new Probe<Unit>(context =>
        {
            outerToken = context.CancellationToken;
            return Ok();
        });
        var child = new AsyncProbe<int>(async context =>
        {
            childEntered.SetResult(context.CancellationToken);
            await acknowledge.Task;
            context.CancellationToken.ThrowIfCancellationRequested();
            return Ok(7);
        });
        var plan = Provide(
            enterInner.Then(_ => child.Timeout(s_duration)).Timeout(s_duration * 2), (TimeProvider)clock);

        // act
        var run = TestExecutor.ExecuteAsync(plan, cancellationToken: caller.Token).AsTask();
        var innerToken = await childEntered.Task.WaitAsync(s_testLimit, testCancellation);
        using var outerRegistration = outerToken.UnsafeRegister(_ =>
        {
            callbackEntered.SetResult();
            if (!releaseCallback.Wait(s_testLimit, testCancellation))
            {
                throw new TimeoutException("The test did not release the deadline callback.");
            }

            if (callbackThrows)
            {
                throw callbackFault;
            }
        }, null);
        using var callerRegistration = caller.Token.UnsafeRegister(_ =>
        {
            clock.Advance(s_duration);
            callerEntered.SetResult((caller.IsCancellationRequested, outerToken.IsCancellationRequested,
                innerToken.IsCancellationRequested));
            if (!releaseCaller.Wait(s_testLimit, testCancellation))
            {
                throw new TimeoutException("The test did not release the caller callback.");
            }
        }, null);
        var cancel = Task.Run(caller.Cancel, testCancellation);
        Exception? actual;
        (bool Caller, bool Outer, bool Inner) beforeRelay;
        (bool Outer, bool RunCompleted, int PendingTimers) duringRelay;
        try
        {
            beforeRelay = await callerEntered.Task.WaitAsync(s_testLimit, testCancellation);
            acknowledge.SetResult();
            await callbackEntered.Task.WaitAsync(s_testLimit, testCancellation);
            duringRelay = (outerToken.IsCancellationRequested, run.IsCompleted, clock.PendingTimerCount);
            releaseCallback.Set();
            actual = await Record.ExceptionAsync(() => run.WaitAsync(s_testLimit, testCancellation));
        }
        finally
        {
            releaseCaller.Set();
            releaseCallback.Set();
            acknowledge.TrySetResult();
            await cancel.WaitAsync(s_testLimit, testCancellation);
        }

        // assert
        Assert.Equal((true, false, true), beforeRelay);
        Assert.Equal((true, false, 1, 0), (duringRelay.Outer, duringRelay.RunCompleted,
            duringRelay.PendingTimers, clock.PendingTimerCount));
        var interrupted = callbackThrows ? (actual as CleanupException)?.BodyException : actual;
        Assert.Equal(caller.Token, (interrupted as OperationCanceledException)?.CancellationToken);
        var callbackError = ((actual as CleanupException)?.InnerException as AggregateException)
            ?.InnerExceptions.AsEnumerable();
        Assert.Equal(callbackThrows ? [callbackFault] : [], callbackError ?? []);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(15)]
    public async Task Timeout_Should_RefuseNestedWork_When_CallerCancellationHasNotReachedTheParent(int innerSeconds)
    {
        // arrange
        var clock = new ManualTimeProvider();
        var testCancellation = TestContext.Current.CancellationToken;
        await using var caller = new BlockedCallerCancellation();
        var starts = 0;
        var beforeAdmission = (Caller: false, Parent: false);
        var inner = new Probe<int>(_ =>
        {
            starts++;
            return Ok(7);
        }).Timeout(TimeSpan.FromSeconds(innerSeconds));
        var outerBody = new AsyncProbe<int>(async context =>
        {
            await caller.RequestAsync(testCancellation);
            beforeAdmission = (caller.Token.IsCancellationRequested, context.CancellationToken.IsCancellationRequested);
            return await context.InvokeAsync(inner);
        });
        var plan = Provide(outerBody.Timeout(s_duration * 2), (TimeProvider)clock);

        // act
        var actual = await Record.ExceptionAsync(() =>
            TestExecutor
                .ExecuteAsync(plan, cancellationToken: caller.Token)
                .AsTask()
                .WaitAsync(s_testLimit, testCancellation)
        );

        // assert
        Assert.Equal((true, false), beforeAdmission);
        Assert.Equal(0, starts);
        Assert.Equal(caller.Token, (actual as OperationCanceledException)?.CancellationToken);
        Assert.Equal(innerSeconds == 5 ? 2 : 1, clock.TimerCount);
    }

    [Fact]
    public async Task Timeout_Should_ReportTheOuterOwner_When_ItsTimerFiresBeforeInnerActivation()
    {
        // arrange
        var outerDuration = s_duration * 2;
        var clock = new ManualTimeProvider();
        var childStarted = false;
        var child = new Probe<int>(_ =>
        {
            childStarted = true;
            return Ok(7);
        }).Timeout(s_duration);
        var body = new AsyncProbe<int>(context =>
        {
            clock.Advance(outerDuration);
            return context.InvokeAsync(child);
        });
        var plan = Provide(body.Timeout(outerDuration), (TimeProvider)clock);

        // act
        var result = await TestExecutor
            .ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken)
            .AsTask()
            .WaitAsync(s_testLimit, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(new TimedOut(outerDuration), result.Error.Value);
        Assert.Equal(1, clock.TimerCount);
        Assert.False(childStarted);
    }

    [Fact]
    public async Task Timeout_Should_ReportTheInnerOwner_When_BothTimersFireDuringActivation()
    {
        // arrange
        var outerDuration = s_duration * 2;
        var clock = new ManualTimeProvider(clock =>
        {
            if (clock.TimerCount == 2)
            {
                clock.Advance(s_duration);
                clock.Advance(s_duration);
            }
        });
        var childStarted = false;
        var child = new Probe<int>(_ =>
        {
            childStarted = true;
            return Ok(7);
        });
        var plan = Provide(child.Timeout(s_duration).Timeout(outerDuration), (TimeProvider)clock);

        // act
        var result = await TestExecutor
            .ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken)
            .AsTask()
            .WaitAsync(s_testLimit, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(new TimedOut(s_duration), result.Error.Value);
        Assert.Equal(2, clock.TimerCount);
        Assert.False(childStarted);
    }

    [Fact]
    public async Task Timeout_Should_RefuseTheChild_When_ItsTokenIsAlreadyCanceled()
    {
        // arrange
        var clock = new ExpiredTimeProvider();
        var childStarted = false;
        var child = new Probe<int>(_ =>
        {
            childStarted = true;
            return Ok(7);
        });
        var plan = Provide(child.Timeout(s_duration), (TimeProvider)clock);

        // act
        var result = await TestExecutor
            .ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken)
            .AsTask()
            .WaitAsync(s_testLimit, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(new TimedOut(s_duration), result.Error.Value);
        Assert.False(childStarted);
    }

    [Fact]
    public async Task Timeout_Should_WaitForMaskedCleanup_When_TheOperationAcknowledgesDeadline()
    {
        // arrange
        var clock = new ManualTimeProvider();
        var resumeBody = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanupEntered = new TaskCompletionSource<(CancellationToken Current, CancellationToken Scoped)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var child = new AsyncProbe<int>(async context =>
        {
            await resumeBody.Task;
            context.CancellationToken.ThrowIfCancellationRequested();
            return Ok(7);
        });
        var cleanup = new AsyncProbe<Unit>(async context =>
        {
            cleanupEntered.SetResult((context.CancellationToken, context.GetScoped<CancellationToken>()));
            await release.Task;
            return Ok();
        });
        var plan = Provide(child.Finally(cleanup.Timeout(s_duration)).Timeout(s_duration), (TimeProvider)clock);

        // act
        var run = TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask();
        clock.Advance(s_duration);
        resumeBody.SetResult();
        var tokens = await cleanupEntered.Task.WaitAsync(s_testLimit, TestContext.Current.CancellationToken);
        clock.Advance(s_duration);
        var completedDuringCleanup = run.IsCompleted;
        release.SetResult();
        var result = await run.WaitAsync(s_testLimit, TestContext.Current.CancellationToken);

        // assert
        Assert.False(completedDuringCleanup);
        Assert.Equal((CancellationToken.None, CancellationToken.None), tokens);
        Assert.Equal(new TimedOut(s_duration), result.Error.Value);
    }

    [Fact]
    public async Task Timeout_Should_PreserveACleanupFault_When_ItCarriesTheExpiredDeadlineToken()
    {
        // arrange
        var clock = new ManualTimeProvider();
        using var caller = new CancellationTokenSource();
        CancellationToken token = default;
        OperationCanceledException? fault = null;
        var child = new Probe<int>(context =>
        {
            token = context.CancellationToken;
            clock.Advance(s_duration * 2);
            return Ok(7);
        });
        var cleanup = new Probe<Unit>(_ =>
        {
            fault = new OperationCanceledException("Cleanup failed.", token);
            throw fault;
        });
        var plan = Provide(child.Finally(cleanup).Timeout(s_duration).Timeout(s_duration * 2), (TimeProvider)clock);

        // act
        var actual = await Record.ExceptionAsync(() =>
            TestExecutor
                .ExecuteAsync(plan, cancellationToken: caller.Token)
                .AsTask()
                .WaitAsync(s_testLimit, TestContext.Current.CancellationToken)
        );

        // assert
        var error = Assert.IsType<CleanupException>(actual);
        Assert.Same(fault, error.InnerException);
        Assert.Null(error.BodyException);
        Assert.Null(error.BodyFailure);
        Assert.Equal("FOAM923", error.Data["foam.code"]);
    }

    [Fact]
    public async Task Timeout_Should_ConsumeTheChildOnce_When_ItAcknowledgesAfterSuspending()
    {
        // arrange
        var clock = new ManualTimeProvider();
        var source = new SingleUseResult();
        CancellationToken childToken = default;
        var child = new AsyncProbe<int>(context =>
        {
            childToken = context.CancellationToken;
            return source.WaitAsync();
        });
        var plan = Provide(child.Timeout(s_duration).Timeout(s_duration * 2), (TimeProvider)clock);

        // act
        var run = TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask();
        clock.Advance(s_duration * 2);
        source.Acknowledge(childToken);
        var result = await run.WaitAsync(s_testLimit, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(new TimedOut(s_duration), result.Error.Value);
        Assert.Equal(1, source.ConsumptionCount);
    }

    [Fact]
    public async Task Timeout_Should_UseAFreshToken_When_Retried()
    {
        // arrange
        var clock = new ManualTimeProvider();
        var tokens = new List<CancellationToken>();
        var child = new Probe<int>(context =>
        {
            tokens.Add(context.CancellationToken);
            if (tokens.Count == 1)
            {
                clock.Advance(s_duration);
                context.CancellationToken.ThrowIfCancellationRequested();
            }

            return Ok(7);
        });
        var plan = Provide(child.Timeout(s_duration).Retry(On<TimedOut>(Recurs(1))), (TimeProvider)clock);

        // act
        var result = await TestExecutor
            .ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken)
            .AsTask()
            .WaitAsync(s_testLimit, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(7, result.Value);
        Assert.Equal([true, false], tokens.Select(token => token.IsCancellationRequested));
        Assert.NotEqual(tokens[0], tokens[1]);
        Assert.Equal(2, clock.TimerCount);
    }

    [Fact]
    public async Task Timeout_Should_StopAnEnclosedRetry_When_DeadlineInterruptsTheWait()
    {
        // arrange
        var clock = new ManualTimeProvider();
        var calls = 0;
        var child = new Probe<int>(_ =>
        {
            calls++;
            return Error(new Busy());
        });
        var plan = Provide(
            child.Retry(On<Busy>(Recurs(1) & Spaced(TimeSpan.FromMinutes(1)))).Timeout(s_duration),
            (TimeProvider)clock);

        // act
        var run = TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask();
        clock.Advance(s_duration);
        var result = await run.WaitAsync(s_testLimit, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(new TimedOut(s_duration), result.Error.Value);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Timeout_Should_RejectZero_When_CreatingTheStep()
    {
        // arrange
        IStep<int> child = Ok(1);

        // act
        var error = Record.Exception(() => child.Timeout(TimeSpan.Zero));

        // assert
        var outOfRange = Assert.IsType<ArgumentOutOfRangeException>(error);
        Assert.Equal("duration", outOfRange.ParamName);
    }

    [Fact]
    public async Task Timeout_Should_RejectUnsupportedDuration_When_TheEnclosingDeadlineWouldWin()
    {
        // arrange
        var clock = new ManualTimeProvider();
        var tooLong = TimeSpan.FromMilliseconds(uint.MaxValue);
        var plan = Provide(Ok(7).Timeout(tooLong).Timeout(s_duration), (TimeProvider)clock);

        // act
        var actual = await Record.ExceptionAsync(() =>
            TestExecutor
                .ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
                .WaitAsync(s_testLimit, TestContext.Current.CancellationToken)
        );

        // assert
        var outOfRange = Assert.IsType<ArgumentOutOfRangeException>(actual);
        Assert.Equal("duration", outOfRange.ParamName);
        Assert.Equal(1, clock.TimerCount);
    }

    private sealed class Probe<T>(Func<StepContext, Result<T>> run) : IStep<T>
    {
        private static readonly Plan<Probe<T>, T> s_plan = new(
            PlanNode.LeafAsync<Probe<T>, T>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<T> IStep<T>.Plan => s_plan;

        private ValueTask<Result<T>> Execute(StepContext context) => new(run(context));
    }

    private sealed class AsyncProbe<T>(Func<StepContext, ValueTask<Result<T>>> run) : IStep<T>
    {
        private static readonly Plan<AsyncProbe<T>, T> s_plan = new(
            PlanNode.LeafAsync<AsyncProbe<T>, T>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<T> IStep<T>.Plan => s_plan;

        private ValueTask<Result<T>> Execute(StepContext context) => run(context);
    }

    private sealed class BlockedCallerCancellation : IAsyncDisposable
    {
        private readonly CancellationTokenSource _caller = new();
        private readonly ManualResetEventSlim _release = new();
        private readonly TaskCompletionSource _callbackEntered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private CancellationTokenRegistration _registration;
        private Task? _cancel;

        public CancellationToken Token => _caller.Token;

        public Task RequestAsync(CancellationToken cancellationToken)
        {
            // The caller runs its most recent registration before its deadline link.
            _registration = Token.UnsafeRegister(_ =>
            {
                _callbackEntered.SetResult();
                if (!_release.Wait(s_testLimit))
                {
                    throw new TimeoutException("The test did not release the caller callback.");
                }
            }, null);
            _cancel = Task.Run(_caller.Cancel);
            return _callbackEntered.Task.WaitAsync(s_testLimit, cancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            _release.Set();
            try
            {
                if (_cancel is not null)
                {
                    await _cancel.WaitAsync(s_testLimit);
                }
            }
            finally
            {
                _registration.Dispose();
                _release.Dispose();
                _caller.Dispose();
            }
        }
    }

    private sealed class SingleUseResult : IValueTaskSource<Result<int>>
    {
        private ManualResetValueTaskSourceCore<Result<int>> _source = new() { RunContinuationsAsynchronously = true };

        public int ConsumptionCount { get; private set; }

        public ValueTask<Result<int>> WaitAsync() => new(this, _source.Version);

        public void Acknowledge(CancellationToken cancellationToken)
            => _source.SetException(new OperationCanceledException(cancellationToken));

        public Result<int> GetResult(short token)
        {
            if (++ConsumptionCount != 1)
            {
                throw new InvalidOperationException("The child result was consumed twice.");
            }

            return _source.GetResult(token);
        }

        public ValueTaskSourceStatus GetStatus(short token) => _source.GetStatus(token);

        public void OnCompleted(
            Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
            => _source.OnCompleted(continuation, state, token, flags);
    }

    private sealed class ExpiredTimeProvider : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Add(ref _timestamp, s_duration.Ticks);
    }

    private sealed record Busy;
}
