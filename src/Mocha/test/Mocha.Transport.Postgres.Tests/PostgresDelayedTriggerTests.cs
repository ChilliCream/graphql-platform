using Microsoft.Extensions.Time.Testing;
using Mocha.Threading;

namespace Mocha.Transport.Postgres.Tests;

public sealed class PostgresDelayedTriggerTests
{
    private static readonly DateTimeOffset s_start = new(2050, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task DelayedTrigger_Should_SetSignal_When_ScheduledTimeArrives()
    {
        // arrange
        using var signal = new AsyncAutoResetEvent();
        var scheduledAt = DateTimeOffset.UtcNow.AddMilliseconds(50);

        await using var trigger = new PostgresDelayedTrigger(scheduledAt, signal, TimeProvider.System);

        // act
        await signal.WaitAsync(CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // assert
        Assert.True(trigger.IsSet);
    }

    [Fact]
    public async Task DelayedTrigger_Should_NotSetSignal_When_DisposedBeforeScheduledTime()
    {
        // arrange
        using var signal = new AsyncAutoResetEvent();
        var scheduledAt = DateTimeOffset.UtcNow.AddSeconds(30);

        var trigger = new PostgresDelayedTrigger(scheduledAt, signal, TimeProvider.System);

        // act
        await trigger.DisposeAsync();

        // assert
        Assert.False(trigger.IsSet);
    }

    [Fact]
    public void ScheduledAt_Should_ReturnConfiguredTime_When_Created()
    {
        // arrange
        using var signal = new AsyncAutoResetEvent();
        var scheduledAt = DateTimeOffset.UtcNow.AddMinutes(5);

        // act
        var trigger = new PostgresDelayedTrigger(scheduledAt, signal, TimeProvider.System);

        // assert
        Assert.Equal(scheduledAt, trigger.ScheduledAt);

        // cleanup
        _ = trigger.DisposeAsync();
    }

    [Fact]
    public async Task DelayedTrigger_Should_SetSignalImmediately_When_ScheduledTimeInPast()
    {
        // arrange
        using var signal = new AsyncAutoResetEvent();
        var scheduledAt = DateTimeOffset.UtcNow.AddMilliseconds(-100);

        await using var trigger = new PostgresDelayedTrigger(scheduledAt, signal, TimeProvider.System);

        // act
        await signal.WaitAsync(CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // assert
        Assert.True(trigger.IsSet);
    }

    [Fact]
    public void IsSet_Should_ReturnFalse_When_JustCreated()
    {
        // arrange
        using var signal = new AsyncAutoResetEvent();
        var scheduledAt = DateTimeOffset.UtcNow.AddMinutes(10);

        // act
        var trigger = new PostgresDelayedTrigger(scheduledAt, signal, TimeProvider.System);

        // assert
        Assert.False(trigger.IsSet);

        // cleanup
        _ = trigger.DisposeAsync();
    }

    [Fact]
    public async Task DelayedTrigger_Should_SetSignal_When_TheClockOfItsProviderReachesTheTime()
    {
        // arrange
        var clock = new FakeTimeProvider(s_start);
        var delay = TimeSpan.FromHours(1) + TimeSpan.FromTicks(4_567);
        using var signal = new AsyncAutoResetEvent();
        await using var trigger = new PostgresDelayedTrigger(s_start + delay, signal, clock);
        var wasSet = trigger.IsSet;

        // act
        clock.Advance(delay);

        // assert
        await signal.WaitAsync(CancellationToken.None)
            .WaitAsync(s_timeout, TestContext.Current.CancellationToken);
        Assert.False(wasSet);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task DelayedTrigger_Should_SetSignalAtTheTime_When_ClockMovesAsTimerIsArmed(int minutes)
    {
        // arrange
        var moved = TimeSpan.FromMinutes(minutes);
        var clock = new AdvanceOnFirstTimerTimeProvider(s_start, moved);
        var scheduledAt = s_start.AddMinutes(3);
        using var signal = new AsyncAutoResetEvent();
        await using var trigger = new PostgresDelayedTrigger(scheduledAt, signal, clock);

        // act
        if (scheduledAt > clock.GetUtcNow())
        {
            clock.Advance(scheduledAt - clock.GetUtcNow());
        }

        // assert
        await signal.WaitAsync(CancellationToken.None)
            .WaitAsync(s_timeout, TestContext.Current.CancellationToken);
        Assert.True(trigger.IsSet);
    }

    [Fact]
    public async Task DelayedTrigger_Should_FireAfterADay_When_ScheduledTimeIsYearsAhead()
    {
        // arrange
        var clock = new FakeTimeProvider(s_start);
        using var signal = new AsyncAutoResetEvent();
        await using var trigger = new PostgresDelayedTrigger(s_start.AddYears(30), signal, clock);

        // act
        clock.Advance(TimeSpan.FromDays(1));

        // assert
        await signal.WaitAsync(CancellationToken.None)
            .WaitAsync(s_timeout, TestContext.Current.CancellationToken);
        Assert.True(trigger.IsSet);
    }

    private sealed class AdvanceOnFirstTimerTimeProvider(DateTimeOffset start, TimeSpan advance)
        : FakeTimeProvider(start)
    {
        private bool _advanced;

        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period)
        {
            if (!_advanced)
            {
                _advanced = true;
                Advance(advance);
            }

            return base.CreateTimer(callback, state, dueTime, period);
        }
    }
}
