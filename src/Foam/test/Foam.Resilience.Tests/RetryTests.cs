using Foam.Resilience.Tests.PlanRewriting;
using static Foam.Flow;
using static Foam.Resilience.Schedule;
using RetryWithSuppliedChild = Foam.Resilience.Tests.PlanRewriting.RewriteRetryOuter<int>;

namespace Foam.Resilience.Tests;

public class RetryTests
{
    private sealed record Busy;
    private sealed record Broken;

    private interface IRejection;

    private class Rejected : IRejection;

    private sealed class Refused : Rejected;

    private sealed record Declined(bool IsTransient, TimeSpan? RetryAfter = null);

    private readonly record struct Throttled(int Code);

    [Fact]
    public async Task RunAsync_Should_RerunChildThroughInvokeNode_When_Retrying()
    {
        // arrange
        var originalCalls = 0;
        var root = new RetryWithSuppliedChild(new Probe<int>(_ => Ok(++originalCalls)));
        var replacementCalls = 0;
        var visitor = new RetryChildRewriter(
            new Probe<int>(_ =>
            {
                replacementCalls++;
                return Error(new RewriteRetryBusy());
            }));
        var rewritten = visitor.VisitAndConvert(RetryWithSuppliedChild.__FoamSharedPlan);

        // act
        var result = await PlanNode.RunAsync(rewritten, root);

        // assert
        Assert.Equal(0, originalCalls);
        Assert.Equal(2, replacementCalls);
        Assert.IsType<RewriteRetryBusy>(result.Error.Value);
    }

    [Fact]
    public void Visit_Should_ReachChildCall_When_WalkingThroughRetryInvokeNode()
    {
        // arrange
        var root = RetryPlanWithVisibleChild.__FoamSharedPlan;
        var visitor = new RetryChildVisitor();

        // act
        var visited = visitor.Visit(root);

        // assert
        Assert.Same(root, visited);
        Assert.Equal([typeof(RewriteRetryRead)], visitor.ChildSteps);
    }

    [Fact]
    public async Task Retry_Should_ResetTheSchedule_When_ReusingAPipeline()
    {
        // arrange
        var calls = 0;
        var source = new Probe<int>(_ => ++calls % 3 == 0 ? Ok(calls) : Error(new Busy()));
        IStep<int> plan = source.Retry(On<Busy>(Recurs(2)));

        // act
        var first = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);
        var second = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(3, first.Value);
        Assert.Equal(6, second.Value);
    }

    [Fact]
    public async Task Retry_Should_SkipOtherErrors_When_FailureDoesNotMatch()
    {
        // arrange
        var calls = 0;
        IStep<int> step = new Probe<int>(_ =>
        {
            calls++;
            return Error(new Broken());
        });

        // act
        IStep<int> plan = step.Retry(On<Busy>(Recurs(3)));
        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, calls);
        Assert.IsType<Broken>(result.Error.Value);
    }

    [Fact]
    public async Task Retry_Should_SkipTheFailure_When_OnNamesABaseOfItsType()
    {
        // arrange
        var calls = 0;
        IStep<int> step = new Probe<int>(_ =>
        {
            calls++;
            return Error(new Refused());
        });
        var plan = step.Retry(On<object>(Recurs(3))).Retry(On<IRejection>(Recurs(3))).Retry(On<Rejected>(Recurs(3)));

        // act
        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, calls);
        Assert.IsType<Refused>(result.Error.Value);
    }

    [Fact]
    public async Task Retry_Should_MatchTheRuntimeType_When_MapErrorReturnsABareValue()
    {
        // arrange
        var baseCalls = 0;
        var exactCalls = 0;
        var baseSource = new Probe<int>(_ =>
        {
            baseCalls++;
            return Error(new Busy());
        });
        var exactSource = new Probe<int>(_ =>
        {
            exactCalls++;
            return Error(new Busy());
        });
        var declared = baseSource.MapError(static _ => (Rejected)new Refused()).Retry(On<Rejected>(Recurs(1)));
        var runtime = exactSource.MapError(static _ => (Rejected)new Refused()).Retry(On<Refused>(Recurs(1)));

        // act
        await TestExecutor.ExecuteAsync(declared, cancellationToken: TestContext.Current.CancellationToken);
        await TestExecutor.ExecuteAsync(runtime, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, baseCalls);
        Assert.Equal(2, exactCalls);
    }

    [Fact]
    public async Task Retry_Should_WaitForTheScopedClock_When_TheScheduleHasADelay()
    {
        // arrange
        var clock = new ManualTimeProvider();
        var delay = TimeSpan.FromMinutes(1);
        var calls = 0;
        var child = new Probe<int>(_ => ++calls == 1 ? Error(new Busy()) : Ok(calls));
        var plan = Provide(child.Retry(On<Busy>(Recurs(1) & Spaced(delay))), (TimeProvider)clock);

        // act
        var run = TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask();
        var timersBeforeAdvance = clock.PendingTimerCount;
        clock.Advance(delay - TimeSpan.FromTicks(1));
        var completedBeforeDue = run.IsCompleted;
        clock.Advance(TimeSpan.FromTicks(1));
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, timersBeforeAdvance);
        Assert.False(completedBeforeDue);
        Assert.Equal(2, result.Value);
    }

    [Fact]
    public void Retry_Should_RejectANullChild_When_Constructed()
    {
        // arrange
        var policy = On<Busy>(Recurs(1));

        // act
        var error = Record.Exception(() => new Retry<int, Busy>(null!, policy));

        // assert
        Assert.Equal("Next", Assert.IsType<ArgumentNullException>(error).ParamName);
    }

    [Fact]
    public void Retry_Should_RejectAnUninitializedPolicy_When_Constructed()
    {
        // arrange
        IStep<int> child = Ok(1);
        RetryOn<Busy> policy = default;

        // act
        var error = Record.Exception(() => child.Retry(policy));

        // assert
        Assert.Equal("When", Assert.IsType<ArgumentNullException>(error).ParamName);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Retry_Should_StopDuringDelay_When_RequestIsCanceled(bool longerThanTimerRange, bool fromError)
    {
        // arrange
        using var cancellation = new CancellationTokenSource();
        IStep<int> step = new Probe<int>(_ => Error(new Busy()));

        // act
        var pause = longerThanTimerRange ? TimeSpan.MaxValue : TimeSpan.FromSeconds(60);
        var policy = fromError
            ? On<Busy>(Spaced(TimeSpan.FromSeconds(60)), delay: _ => pause)
            : On<Busy>(Spaced(pause));
        IStep<int> plan = step.Retry(policy);
        var task = TestExecutor.ExecuteAsync(plan, cancellationToken: cancellation.Token);
        cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.AsTask());

        // assert
        Assert.Equal(cancellation.Token, error.CancellationToken);
    }

    [Fact]
    public void Delay_Should_CombineLimitsAndBackoff_When_ComposingSchedules()
    {
        // arrange
        var initial = TimeSpan.FromMilliseconds(10);
        var limit = TimeSpan.FromMilliseconds(25);
        var interval = TimeSpan.FromMilliseconds(15);
        var schedule = (Exponential(initial) & Recurs(4)).MaxDelay(limit);
        var alternate = schedule | (Spaced(interval) & Recurs(5));

        // act
        var delays = Enumerable.Range(0, 5).Select(index => schedule.Delay(index));
        var merged = Enumerable.Range(0, 6).Select(index => alternate.Delay(index));

        // assert
        Assert.Equal([initial, initial * 2, limit, limit, null], delays);
        Assert.Equal([initial, interval, interval, interval, interval, null], merged);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task Retry_Should_ForwardTheLastFailure_When_TheScheduleRunsOut(int retries)
    {
        // arrange
        var failures = new List<Busy>();
        var step = new Probe<int>(_ =>
        {
            failures.Add(new Busy());
            return Error(failures[^1]);
        });
        IStep<int> plan = step.Retry(On<Busy>(Recurs(retries)));

        // act
        var outcome = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(retries + 1, failures.Count);
        Assert.Same(failures[^1], outcome.Error.Value);
    }

    [Fact]
    public async Task Retry_Should_MatchTheDeclaredError_When_TheRuntimeValueIsMoreSpecific()
    {
        // arrange
        var calls = 0;
        var step = new Probe<int>(_ =>
        {
            calls++;
            return Error<Exception>(new TimeoutException());
        });
        IStep<int> plan = step.Retry(On<TimeoutException>(Recurs(2)));

        // act
        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, calls);
        Assert.Equal(typeof(Exception), result.Error.Type);
        Assert.IsType<TimeoutException>(result.Error.Value);
    }

    [Fact]
    public async Task Retry_Should_PropagateExceptions_When_AnAttemptThrows()
    {
        // arrange
        var error = new TimeoutException();
        var calls = 0;
        var step = new Probe<int>(_ =>
        {
            calls++;
            throw error;
        });
        IStep<int> plan = step.Retry(On<TimeoutException>(Recurs(2)));

        // act
        var actual = await Assert.ThrowsAsync<TimeoutException>(() =>
            TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask()
        );

        // assert
        Assert.Same(error, actual);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(62, 1L << 62)]
    [InlineData(63, long.MaxValue)]
    [InlineData(int.MaxValue, long.MaxValue)]
    public void Delay_Should_GrowUntilTheMaximum_When_TheExponentialDelayIncreases(int index, long expectedTicks)
    {
        // arrange
        var schedule = Exponential(TimeSpan.FromTicks(1));

        // act
        var delay = schedule.Delay(index);

        // assert
        Assert.Equal(TimeSpan.FromTicks(expectedTicks), delay);
    }

    [Theory]
    [InlineData("retries")]
    [InlineData("interval")]
    [InlineData("initial")]
    [InlineData("maximum")]
    [InlineData("index")]
    [InlineData("elapsed")]
    [InlineData("budget")]
    [InlineData("budget", -1)]
    public void Schedule_Should_RejectOutOfRangeArguments_When_ConfiguredOrEvaluated(
        string parameter,
        long budgetTicks = 0)
    {
        // arrange
        Func<object?> configureOrEvaluate = parameter switch
        {
            "retries" => () => Recurs(-1),
            "interval" => () => Spaced(TimeSpan.FromTicks(-1)),
            "initial" => () => Exponential(TimeSpan.Zero),
            "maximum" => () => Recurs(2).MaxDelay(TimeSpan.FromTicks(-1)),
            "index" => () => Recurs(2).Delay(-1),
            "elapsed" => () => Recurs(2).Delay(0, TimeSpan.FromTicks(-1)),
            "budget" => () => Recurs(2).UpTo(TimeSpan.FromTicks(budgetTicks)),
            _ => throw new ArgumentOutOfRangeException(nameof(parameter))
        };

        // act
        var error = Record.Exception(configureOrEvaluate);

        // assert
        var outOfRange = Assert.IsType<ArgumentOutOfRangeException>(error);
        Assert.Equal(parameter, outOfRange.ParamName);
    }

    [Theory]
    [InlineData(0.0, 10_000_000)]
    [InlineData(0.5, 7_500_000)]
    [InlineData(0.9999999999999999, 5_000_001)]
    public void Delay_Should_ShortenTheDelayByUpToHalf_When_Jittered(double sample, long expectedTicks)
    {
        // arrange
        var schedule = Spaced(TimeSpan.FromSeconds(1)).Jittered();

        // act
        var delay = schedule.Delay(0, random: new FixedRandom(sample));

        // assert
        Assert.Equal(TimeSpan.FromTicks(expectedTicks), delay);
    }

    [Fact]
    public void Delay_Should_StayZero_When_JitteringImmediateRetries()
    {
        // arrange
        var schedule = Recurs(1).Jittered();

        // act
        var delay = schedule.Delay(0, random: new FixedRandom(0.5));

        // assert
        Assert.Equal(TimeSpan.Zero, delay);
    }

    [Theory]
    [InlineData(0.0, 5)]
    [InlineData(0.4, 4)]
    public void Delay_Should_KeepTheCap_When_JitteringACappedSchedule(double sample, int expectedSeconds)
    {
        // arrange
        var schedule = Exponential(TimeSpan.FromSeconds(1)).MaxDelay(TimeSpan.FromSeconds(5)).Jittered();

        // act
        var delay = schedule.Delay(20, random: new FixedRandom(sample));

        // assert
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), delay);
    }

    [Fact]
    public void Delay_Should_EndTheSchedule_When_TheDelayWouldPassTheBudget()
    {
        // arrange
        var interval = TimeSpan.FromSeconds(2);
        var schedule = Spaced(interval).UpTo(TimeSpan.FromSeconds(10));
        var last = TimeSpan.FromSeconds(8);

        // act
        var onTheBudget = schedule.Delay(0, last);
        var afterTheBudget = schedule.Delay(0, last + TimeSpan.FromTicks(1));

        // assert
        Assert.Equal(interval, onTheBudget);
        Assert.Null(afterTheBudget);
    }

    [Fact]
    public void Delay_Should_EndTheSchedule_When_TheDelayIsTheLargestTimeSpan()
    {
        // arrange
        var schedule = Spaced(TimeSpan.MaxValue).UpTo(TimeSpan.FromSeconds(10));

        // act
        var delay = schedule.Delay(0, TimeSpan.FromSeconds(1));

        // assert
        Assert.Null(delay);
    }

    [Fact]
    public void Delay_Should_CheckTheBudgetAgainstTheLongerDelay_When_BothSchedulesMustAllow()
    {
        // arrange
        var longer = TimeSpan.FromSeconds(5);
        var schedule = Spaced(TimeSpan.FromSeconds(1)).UpTo(TimeSpan.FromSeconds(10)) & Spaced(longer);

        // act
        var onTheBudget = schedule.Delay(0, TimeSpan.FromSeconds(5));
        var afterTheBudget = schedule.Delay(0, TimeSpan.FromSeconds(6));

        // assert
        Assert.Equal(longer, onTheBudget);
        Assert.Null(afterTheBudget);
    }

    [Fact]
    public void Delay_Should_ContinueWithTheOtherSchedule_When_OneBudgetIsOver()
    {
        // arrange
        var shorter = TimeSpan.FromSeconds(1);
        var longer = TimeSpan.FromSeconds(5);
        var schedule = Spaced(shorter).UpTo(TimeSpan.FromSeconds(10)) | (Spaced(longer) & Recurs(9));
        var elapsed = TimeSpan.FromSeconds(9.5);

        // act
        var withinTheBudget = schedule.Delay(0, TimeSpan.FromSeconds(9));
        var overTheBudget = schedule.Delay(0, elapsed);
        var afterBoth = schedule.Delay(9, elapsed);

        // assert
        Assert.Equal(shorter, withinTheBudget);
        Assert.Equal(longer, overTheBudget);
        Assert.Null(afterBoth);
    }

    [Fact]
    public void Delay_Should_UseTheOtherDelay_When_AnEnclosingScheduleRaisesTheDelayPastTheBudget()
    {
        // arrange
        var longer = TimeSpan.FromSeconds(5);
        var either = Spaced(TimeSpan.FromSeconds(1)).UpTo(TimeSpan.FromSeconds(3)) | Spaced(longer);
        var schedule = either & Spaced(TimeSpan.FromSeconds(2.5));

        // act
        var delay = schedule.Delay(0, TimeSpan.FromSeconds(1));

        // assert
        Assert.Equal(longer, delay);
    }

    [Theory]
    [InlineData("maximum")]
    [InlineData("jitter")]
    public void Delay_Should_UseTheOtherDelay_When_AWrappedScheduleIsOverItsBudget(string wrapper)
    {
        // arrange
        var longer = TimeSpan.FromSeconds(5);
        var either = Spaced(TimeSpan.FromSeconds(1)).UpTo(TimeSpan.FromSeconds(3)) | Spaced(longer);
        var schedule = wrapper == "maximum" ? either.MaxDelay(TimeSpan.FromSeconds(10)) : either.Jittered();

        // act
        var delay = schedule.Delay(0, TimeSpan.FromSeconds(2.5), new FixedRandom(0));

        // assert
        Assert.Equal(longer, delay);
    }

    [Fact]
    public void Delay_Should_CheckTheBudgetAgainstTheJitteredDelay_When_EitherScheduleIsJittered()
    {
        // arrange
        var either = Spaced(TimeSpan.FromSeconds(2)).UpTo(TimeSpan.FromSeconds(3)) | Spaced(TimeSpan.FromSeconds(10));
        var schedule = either.Jittered();

        // act
        var delay = schedule.Delay(0, TimeSpan.FromSeconds(1.5), new FixedRandom(0.5));

        // assert
        Assert.Equal(TimeSpan.FromSeconds(1.5), delay);
    }

    [Theory]
    [InlineData(10, 5)]
    [InlineData(5, 10)]
    public void Delay_Should_UseTheSmallerBudget_When_BudgetsAreNested(int innerSeconds, int outerSeconds)
    {
        // arrange
        var interval = TimeSpan.FromSeconds(1);
        var schedule = Spaced(interval)
            .UpTo(TimeSpan.FromSeconds(innerSeconds))
            .UpTo(TimeSpan.FromSeconds(outerSeconds));
        var last = TimeSpan.FromSeconds(4);

        // act
        var onTheBudget = schedule.Delay(0, last);
        var afterTheBudget = schedule.Delay(0, last + TimeSpan.FromTicks(1));

        // assert
        Assert.Equal(interval, onTheBudget);
        Assert.Null(afterTheBudget);
    }

    [Fact]
    public async Task Retry_Should_ReturnTheLastFailureWithoutWaiting_When_TheNextDelayWouldPassTheBudget()
    {
        // arrange
        var clock = new ManualTimeProvider();
        var starts = new List<TimeSpan>();
        var failures = new List<Busy>();
        var child = new Probe<int>(_ =>
        {
            starts.Add(clock.GetElapsedTime(0));
            failures.Add(new Busy());
            return Error(failures[^1]);
        });
        var interval = TimeSpan.FromSeconds(2);
        var plan = Provide(child.Retry(On<Busy>(Spaced(interval).UpTo(TimeSpan.FromSeconds(3)))), (TimeProvider)clock);

        // act
        var run = TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask();
        clock.Advance(interval);
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal([TimeSpan.Zero, interval], starts);
        Assert.Equal(1, clock.TimerCount);
        Assert.Same(failures[^1], result.Error.Value);
    }

    [Fact]
    public async Task Retry_Should_NotRepeatTheAttempt_When_TheFirstAttemptOutlastsTheBudget()
    {
        // arrange
        var clock = new ManualTimeProvider();
        var calls = 0;
        var child = new Probe<int>(_ =>
        {
            calls++;
            clock.Advance(TimeSpan.FromSeconds(5));
            return Error(new Busy());
        });
        var plan = Provide(child.Retry(On<Busy>(Recurs(3).UpTo(TimeSpan.FromSeconds(3)))), (TimeProvider)clock);

        // act
        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, calls);
        Assert.IsType<Busy>(result.Error.Value);
    }

    [Fact]
    public async Task Retry_Should_StartNoAttempt_When_TheTimerFiresAfterTheBudget()
    {
        // arrange
        var clock = new ManualTimeProvider();
        var calls = 0;
        var child = new Probe<int>(_ =>
        {
            calls++;
            return Error(new Busy());
        });
        var schedule = Spaced(TimeSpan.FromSeconds(1)).UpTo(TimeSpan.FromSeconds(3));
        var plan = Provide(child.Retry(On<Busy>(schedule)), (TimeProvider)clock);

        // act
        var run = TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask();
        clock.Advance(TimeSpan.FromSeconds(10));
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, calls);
        Assert.Equal(1, clock.TimerCount);
        Assert.IsType<Busy>(result.Error.Value);
    }

    [Fact]
    public async Task Retry_Should_WaitForTheOtherDelay_When_TheTimerFiresAfterTheShorterBudget()
    {
        // arrange
        using var timers = new SemaphoreSlim(0);
        var clock = new ManualTimeProvider(_ => timers.Release());
        var decidedAt = TimeSpan.FromSeconds(1.9);
        var longer = TimeSpan.FromSeconds(5);
        var starts = new List<TimeSpan>();
        var child = new Probe<int>(_ =>
        {
            starts.Add(clock.GetElapsedTime(0));
            if (starts.Count > 1)
            {
                return Ok(starts.Count);
            }

            clock.Advance(decidedAt);
            return Error(new Busy());
        });
        var schedule = Spaced(TimeSpan.FromSeconds(1)).UpTo(TimeSpan.FromSeconds(3)) | Spaced(longer);
        var plan = Provide(child.Retry(On<Busy>(schedule)), (TimeProvider)clock);
        var late = TimeSpan.FromSeconds(1.6);

        // act
        var run = TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask();
        foreach (var part in new[] { late, longer - late })
        {
            Assert.True(await timers.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            clock.Advance(part);
        }
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal([TimeSpan.Zero, decidedAt + longer], starts);
        Assert.Equal(2, clock.TimerCount);
        Assert.Equal(2, result.Value);
    }

    [Fact]
    public async Task Retry_Should_ReturnTheSuccess_When_AnAttemptOutlastsTheBudget()
    {
        // arrange
        var clock = new ManualTimeProvider();
        var calls = 0;
        var child = new Probe<int>(_ =>
        {
            if (++calls == 1)
            {
                return Error(new Busy());
            }

            clock.Advance(TimeSpan.FromSeconds(10));
            return Ok(calls);
        });
        var plan = Provide(child.Retry(On<Busy>(Recurs(1).UpTo(TimeSpan.FromSeconds(3)))), (TimeProvider)clock);

        // act
        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(2, result.Value);
    }

    [Fact]
    public async Task Retry_Should_StartWithAFullBudget_When_TheStepRunsAgain()
    {
        // arrange
        var clock = new ManualTimeProvider();
        var calls = 0;
        var child = new Probe<int>(_ =>
        {
            calls++;
            return Error(new Busy());
        });
        var interval = TimeSpan.FromSeconds(2);
        var plan = Provide(child.Retry(On<Busy>(Spaced(interval).UpTo(TimeSpan.FromSeconds(3)))), (TimeProvider)clock);

        // act
        for (var i = 0; i < 2; i++)
        {
            var run = TestExecutor
                .ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken)
                .AsTask();
            clock.Advance(interval);
            await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }

        // assert
        Assert.Equal(4, calls);
        Assert.Equal(2, clock.TimerCount);
    }

    [Fact]
    public async Task Retry_Should_UseTheScopedRandom_When_TheScheduleIsJittered()
    {
        // arrange
        var clock = new ManualTimeProvider();
        var delay = TimeSpan.FromMilliseconds(750);
        var calls = 0;
        var child = new Probe<int>(_ => ++calls == 1 ? Error(new Busy()) : Ok(calls));
        var schedule = (Spaced(TimeSpan.FromSeconds(1)) & Recurs(1)).Jittered();
        var plan = Provide(Provide(child.Retry(On<Busy>(schedule)), (TimeProvider)clock), (Random)new FixedRandom(0.5));

        // act
        var run = TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask();
        clock.Advance(delay - TimeSpan.FromTicks(1));
        var completedBeforeDue = run.IsCompleted;
        clock.Advance(TimeSpan.FromTicks(1));
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // assert
        Assert.False(completedBeforeDue);
        Assert.Equal(2, result.Value);
    }

    [Fact]
    public async Task Retry_Should_SplitTheDelay_When_ItIsLongerThanTheTimerRange()
    {
        // arrange
        using var timers = new SemaphoreSlim(0);
        var clock = new ManualTimeProvider(_ => timers.Release());
        var starts = new List<TimeSpan>();
        var child = new Probe<int>(_ =>
        {
            starts.Add(clock.GetElapsedTime(0));
            return starts.Count == 1 ? Error(new Busy()) : Ok(starts.Count);
        });
        var interval = TimeSpan.FromDays(100);
        var schedule = Spaced(interval).UpTo(TimeSpan.FromDays(150));
        var plan = Provide(child.Retry(On<Busy>(schedule)), (TimeProvider)clock);
        var maximum = TimeSpan.FromMilliseconds(uint.MaxValue - 1L);

        // act
        var run = TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask();
        foreach (var part in new[] { maximum, maximum, interval - maximum - maximum })
        {
            Assert.True(await timers.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            clock.Advance(part);
        }
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal([TimeSpan.Zero, interval], starts);
        Assert.Equal(3, clock.TimerCount);
        Assert.Equal(2, result.Value);
    }

    [Fact]
    public async Task Retry_Should_NotWaitAgain_When_TheTimerFiresEarly()
    {
        // arrange
        var clock = new ManualTimeProvider();
        var starts = new List<TimeSpan>();
        var child = new Probe<int>(_ =>
        {
            starts.Add(clock.GetElapsedTime(0));
            return starts.Count == 1 ? Error(new Busy()) : Ok(starts.Count);
        });
        // A timer counts whole milliseconds, so this one is due after two.
        var interval = TimeSpan.FromMilliseconds(2.5);
        var plan = Provide(child.Retry(On<Busy>(Spaced(interval))), (TimeProvider)clock);
        var due = TimeSpan.FromMilliseconds(2);

        // act
        var run = TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask();
        // A loop that waits again for half a millisecond spins without a timer, so it must not run on
        // the test's own thread.
        var advance = Task.Run(() => clock.Advance(due), TestContext.Current.CancellationToken);
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await advance;

        // assert
        Assert.Equal([TimeSpan.Zero, due], starts);
        Assert.Equal(1, clock.TimerCount);
        Assert.Equal(2, result.Value);
    }

    [Fact]
    public async Task Retry_Should_ReturnTheFailure_When_TheConditionRejectsIt()
    {
        // arrange
        var clock = new ManualTimeProvider();
        var failure = new Declined(false);
        var calls = 0;
        var delayCalls = 0;
        var child = new Probe<int>(_ =>
        {
            calls++;
            return Error(failure);
        });
        var policy =
            On<Declined>(
                Spaced(TimeSpan.FromMinutes(1)) & Recurs(1),
                when: error => error.IsTransient,
                delay: _ =>
                {
                    delayCalls++;
                    return TimeSpan.Zero;
                });
        var plan = Provide(child.Retry(policy), (TimeProvider)clock);

        // act
        var result = await TestExecutor
            .ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken)
            .AsTask()
            .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, calls);
        Assert.Equal(0, delayCalls);
        Assert.Equal(0, clock.TimerCount);
        Assert.Same(failure, result.Error.Value);
    }

    [Fact]
    public async Task Retry_Should_StopAtTheFirstRejectedFailure_When_TheConditionChanges()
    {
        // arrange
        var failures = new List<Declined>();
        var child = new Probe<int>(_ =>
        {
            failures.Add(new Declined(failures.Count == 0));
            return Error(failures[^1]);
        });
        IStep<int> plan = child.Retry(On<Declined>(Recurs(5), when: error => error.IsTransient));

        // act
        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(2, failures.Count);
        Assert.Same(failures[^1], result.Error.Value);
    }

    [Theory]
    [InlineData("longer")]
    [InlineData("capped")]
    public async Task Retry_Should_WaitForTheErrorsDelay_When_TheErrorProvidesOne(string scheduleDelay)
    {
        // arrange
        var clock = new ManualTimeProvider();
        var delay = TimeSpan.FromMinutes(1);
        var starts = new List<TimeSpan>();
        var child = new Probe<int>(_ =>
        {
            starts.Add(clock.GetElapsedTime(0));
            return starts.Count == 1 ? Error(new Declined(true, delay)) : Ok(starts.Count);
        });
        var spaced = Spaced(TimeSpan.FromHours(1));
        var schedule = scheduleDelay == "longer" ? spaced : spaced.MaxDelay(TimeSpan.FromSeconds(1));
        var plan = Provide(child.Retry(On<Declined>(schedule, delay: error => error.RetryAfter)), (TimeProvider)clock);

        // act
        var run = TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask();
        clock.Advance(delay - TimeSpan.FromTicks(1));
        var completedBeforeDue = run.IsCompleted;
        clock.Advance(TimeSpan.FromTicks(1));
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // assert
        Assert.False(completedBeforeDue);
        Assert.Equal([TimeSpan.Zero, delay], starts);
        Assert.Equal(1, clock.TimerCount);
        Assert.Equal(2, result.Value);
    }

    [Fact]
    public async Task Retry_Should_UseTheSchedulesDelay_When_TheErrorProvidesNone()
    {
        // arrange
        var clock = new ManualTimeProvider();
        var delay = TimeSpan.FromMinutes(1);
        var starts = new List<TimeSpan>();
        var child = new Probe<int>(_ =>
        {
            starts.Add(clock.GetElapsedTime(0));
            return starts.Count == 1 ? Error(new Declined(true)) : Ok(starts.Count);
        });
        var policy = On<Declined>(Spaced(delay), delay: error => error.RetryAfter);
        var plan = Provide(child.Retry(policy), (TimeProvider)clock);

        // act
        var run = TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask();
        clock.Advance(delay - TimeSpan.FromTicks(1));
        var completedBeforeDue = run.IsCompleted;
        clock.Advance(TimeSpan.FromTicks(1));
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // assert
        Assert.False(completedBeforeDue);
        Assert.Equal([TimeSpan.Zero, delay], starts);
        Assert.Equal(2, result.Value);
    }

    [Theory]
    [InlineData(0, 0, 2)]
    [InlineData(-1, 0, 2)]
    [InlineData(long.MinValue, 0, 2)]
    [InlineData(-1, 2, 1)]
    [InlineData(long.MinValue, 2, 1)]
    public async Task Retry_Should_RetryAtOnce_When_TheErrorsDelayIsNotPositive(
        long delayTicks,
        int attemptMinutes,
        int expectedCalls)
    {
        // arrange
        var clock = new ManualTimeProvider();
        var calls = 0;
        var child = new Probe<int>(_ =>
        {
            clock.Advance(TimeSpan.FromMinutes(attemptMinutes));
            return ++calls == 1 ? Error(new Busy()) : Ok(calls);
        });
        var schedule = Spaced(TimeSpan.FromSeconds(1)).UpTo(TimeSpan.FromMinutes(1));
        var policy = On<Busy>(schedule, delay: _ => TimeSpan.FromTicks(delayTicks));
        var plan = Provide(child.Retry(policy), (TimeProvider)clock);

        // act
        await TestExecutor
            .ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken)
            .AsTask()
            .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedCalls, calls);
        Assert.Equal(0, clock.TimerCount);
    }

    [Fact]
    public async Task Retry_Should_StopWhenTheScheduleEnds_When_TheErrorProvidesADelay()
    {
        // arrange
        var failures = new List<Busy>();
        var child = new Probe<int>(_ =>
        {
            failures.Add(new Busy());
            return Error(failures[^1]);
        });
        IStep<int> plan = child.Retry(On<Busy>(Recurs(2), delay: _ => TimeSpan.Zero));

        // act
        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(3, failures.Count);
        Assert.Same(failures[^1], result.Error.Value);
    }

    [Theory]
    [InlineData("when")]
    [InlineData("delay")]
    public async Task Retry_Should_PropagateTheException_When_ACallbackThrows(string callback)
    {
        // arrange
        var exception = new InvalidOperationException();
        var calls = 0;
        var child = new Probe<int>(_ =>
        {
            calls++;
            return Error(new Busy());
        });
        var policy =
            callback == "when"
                ? On<Busy>(Recurs(2), when: _ => throw exception)
                : On<Busy>(Recurs(2), delay: _ => throw exception);
        IStep<int> plan = child.Retry(policy);

        // act
        var actual = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask()
        );

        // assert
        Assert.Same(exception, actual);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Retry_Should_PassTheTypedError_When_ThePayloadIsMoreSpecificOrAStruct()
    {
        // arrange
        var specific = new TimeoutException();
        var exceptions = new List<Exception>();
        var throttled = new List<Throttled>();
        IStep<int> first = new Probe<int>(_ => Error<Exception>(specific));
        IStep<int> second = new Probe<int>(_ => Error(new Throttled(429)));
        IStep<int> retriedException = first.Retry(
            On<Exception>(
                Recurs(1),
                when: error => error is TimeoutException,
                delay: error =>
                {
                    exceptions.Add(error);
                    return TimeSpan.Zero;
                }));
        IStep<int> retriedStruct = second.Retry(
            On<Throttled>(
                Recurs(1),
                when: error => error.Code == 429,
                delay: error =>
                {
                    throttled.Add(error);
                    return TimeSpan.Zero;
                }));

        // act
        await TestExecutor.ExecuteAsync(retriedException, cancellationToken: TestContext.Current.CancellationToken);
        await TestExecutor.ExecuteAsync(retriedStruct, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal([specific, specific], exceptions);
        Assert.Equal([new Throttled(429), new Throttled(429)], throttled);
    }

    [Theory]
    [InlineData(2 * TimeSpan.TicksPerMinute)]
    [InlineData(long.MaxValue)]
    public async Task Retry_Should_NotWait_When_TheErrorsDelayExceedsTheBudget(long delayTicks)
    {
        // arrange
        var clock = new ManualTimeProvider();
        var failure = new Busy();
        var calls = 0;
        var child = new Probe<int>(_ =>
        {
            calls++;
            return Error(failure);
        });
        var schedule = Recurs(3).UpTo(TimeSpan.FromMinutes(1));
        var policy = On<Busy>(schedule, delay: _ => TimeSpan.FromTicks(delayTicks));
        var plan = Provide(child.Retry(policy), (TimeProvider)clock);

        // act
        var result = await TestExecutor
            .ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken)
            .AsTask()
            .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, calls);
        Assert.Equal(0, clock.TimerCount);
        Assert.Same(failure, result.Error.Value);
    }

    [Theory]
    [InlineData(3, 2)]
    [InlineData(11, 1)]
    public async Task Retry_Should_OfferTheErrorsDelayToEveryBranch_When_TheBudgetsDiffer(
        int delaySeconds,
        int expectedCalls)
    {
        // arrange
        var clock = new ManualTimeProvider();
        var delay = TimeSpan.FromSeconds(delaySeconds);
        var starts = new List<TimeSpan>();
        var child = new Probe<int>(_ =>
        {
            starts.Add(clock.GetElapsedTime(0));
            return starts.Count == 1 ? Error(new Busy()) : Ok(starts.Count);
        });
        var schedule =
            Recurs(1).UpTo(TimeSpan.FromSeconds(1)) | Spaced(TimeSpan.FromSeconds(5)).UpTo(TimeSpan.FromSeconds(10));
        var plan = Provide(child.Retry(On<Busy>(schedule, delay: _ => delay)), (TimeProvider)clock);

        // act
        var run = TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask();
        clock.Advance(delay - TimeSpan.FromTicks(1));
        var completedBeforeDue = run.IsCompleted;
        clock.Advance(TimeSpan.FromTicks(1));
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedCalls == 1, completedBeforeDue);
        Assert.Equal(new[] { TimeSpan.Zero, delay }.Take(expectedCalls), starts);
        Assert.Equal(expectedCalls - 1, clock.TimerCount);
        Assert.Equal(expectedCalls == 2, result.IsOk);
    }

    [Fact]
    public async Task Retry_Should_StartNoAttempt_When_TheTimerFiresAfterTheBudgetOfTheErrorsDelay()
    {
        // arrange
        var clock = new ManualTimeProvider();
        var calls = 0;
        var child = new Probe<int>(_ =>
        {
            calls++;
            return Error(new Busy());
        });
        var schedule = Recurs(3).UpTo(TimeSpan.FromSeconds(3));
        var policy = On<Busy>(schedule, delay: _ => TimeSpan.FromSeconds(1));
        var plan = Provide(child.Retry(policy), (TimeProvider)clock);

        // act
        var run = TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask();
        clock.Advance(TimeSpan.FromSeconds(10));
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, calls);
        Assert.Equal(1, clock.TimerCount);
        Assert.IsType<Busy>(result.Error.Value);
    }

    [Fact]
    public async Task Retry_Should_UseTheExactDelay_When_TheErrorProvidesOneOnAJitteredSchedule()
    {
        // arrange
        var clock = new ManualTimeProvider();
        var delay = TimeSpan.FromSeconds(4);
        var starts = new List<TimeSpan>();
        var child = new Probe<int>(_ =>
        {
            starts.Add(clock.GetElapsedTime(0));
            return starts.Count == 1 ? Error(new Busy()) : Ok(starts.Count);
        });
        var schedule = Spaced(TimeSpan.FromSeconds(10)).Jittered();
        var policy = On<Busy>(schedule, delay: _ => delay);
        var plan = Provide(Provide(child.Retry(policy), (TimeProvider)clock), (Random)new FixedRandom(0.5));

        // act
        var run = TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask();
        clock.Advance(delay - TimeSpan.FromTicks(1));
        var completedBeforeDue = run.IsCompleted;
        clock.Advance(TimeSpan.FromTicks(1));
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // assert
        Assert.False(completedBeforeDue);
        Assert.Equal([TimeSpan.Zero, delay], starts);
        Assert.Equal(2, result.Value);
    }

    [Theory]
    [InlineData("schedule")]
    [InlineData("right")]
    [InlineData("left")]
    public void Schedule_Should_RejectNullArguments_When_ProducingPoliciesOrCombiningSchedules(string parameter)
    {
        // arrange
        Func<object> configure = parameter switch
        {
            "schedule" => () => On<Busy>(null!),
            "right" => () => Recurs(2) & null!,
            "left" => () => null! | Recurs(2),
            _ => throw new ArgumentOutOfRangeException(nameof(parameter))
        };

        // act
        var error = Record.Exception(configure);

        // assert
        var nullArgument = Assert.IsType<ArgumentNullException>(error);
        Assert.Equal(parameter, nullArgument.ParamName);
    }

    [Fact]
    public async Task Finally_Should_RetainBothFailures_When_CleanupThrows()
    {
        // arrange
        var source = new Probe<int>(_ => Error(new Busy()));
        var cleanup = new Probe<Unit>(_ => throw new ApplicationException());
        IStep<int> plan = source.Finally(cleanup).Retry(On<Busy>(Recurs(2)));

        // act
        var fault = await Assert.ThrowsAsync<CleanupException>(() =>
            TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask()
        );

        // assert
        Assert.IsType<ApplicationException>(fault.InnerException);
        Assert.IsType<Busy>(fault.BodyFailure!.Value.Value);
    }

    private sealed class RetryChildRewriter(IStep<int> replacement) : PlanVisitor
    {
        protected override PlanNode VisitInvoke<TRoot, TResult>(InvokeNode<TRoot, TResult> node)
            => node is InvokeNode<RetryWithSuppliedChild, int> invoke
                ? invoke.Update(PlanNode.CallAsync<RetryWithSuppliedChild, IStep<int>, int>(
                    (ref RetryWithSuppliedChild _, Scope _) => replacement))
                : base.VisitInvoke(node);
    }

    private sealed class RetryChildVisitor : PlanVisitor
    {
        private int _invokeDepth;

        public List<Type> ChildSteps { get; } = [];

        protected override PlanNode VisitInvoke<TRoot, TResult>(InvokeNode<TRoot, TResult> node)
        {
            _invokeDepth++;
            try
            {
                return base.VisitInvoke(node);
            }
            finally
            {
                _invokeDepth--;
            }
        }

        protected override PlanNode VisitCall<TRoot, TStep, TResult>(
            CallNode<TRoot, TStep, TResult> node)
        {
            if (_invokeDepth > 0)
            {
                ChildSteps.Add(typeof(TStep));
            }

            return base.VisitCall(node);
        }
    }

    private sealed class FixedRandom(double sample) : Random
    {
        public override double NextDouble() => sample;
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
}
