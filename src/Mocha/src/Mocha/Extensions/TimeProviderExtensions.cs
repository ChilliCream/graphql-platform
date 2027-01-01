using Microsoft.Extensions.DependencyInjection;

namespace Mocha;

internal static class TimeProviderExtensions
{
    public static TimeProvider GetTimeProvider(this IServiceProvider serviceProvider)
    {
        var timeProvider = serviceProvider.GetService<TimeProvider>();

        return timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Waits for the delay without cutting it to whole milliseconds, and completes at once for a
    /// delay of zero or less. The wait counts from the moment of the call.
    /// </summary>
    public static async Task DelayExactlyAsync(
        this TimeProvider timeProvider,
        TimeSpan delay,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (delay <= TimeSpan.Zero)
        {
            return;
        }

        var elapsed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var timer = timeProvider
            .CreateElapsedTimer(elapsed, delay)
            .ConfigureAwait(false);

        await elapsed.WaitOrCancelAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Waits until the clock of the provider reaches the deadline, without cutting the wait to whole
    /// milliseconds, and completes at once for a deadline that has come.
    /// </summary>
    public static async Task DelayUntilAsync(
        this TimeProvider timeProvider,
        DateTimeOffset deadline,
        CancellationToken cancellationToken)
    {
        var delay = deadline - timeProvider.GetUtcNow();

        if (delay <= TimeSpan.Zero)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();

        var elapsed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timer = timeProvider.CreateElapsedTimer(elapsed, delay);
        await using var timerDisposal = timer.ConfigureAwait(false);

        // The timer counts from when it is armed, so a clock that moved since the delay was
        // computed makes it fire late.
        var remaining = deadline - timeProvider.GetUtcNow();

        if (remaining <= TimeSpan.Zero)
        {
            return;
        }

        if (remaining < delay)
        {
            timer.Change(remaining, Timeout.InfiniteTimeSpan);
        }

        await elapsed.WaitOrCancelAsync(cancellationToken).ConfigureAwait(false);
    }

    // Cancels the source itself, so that the caller resumes on the thread pool and not inside the
    // cancellation, as Task.WaitAsync would let it.
    private static async Task WaitOrCancelAsync(
        this TaskCompletionSource elapsed,
        CancellationToken cancellationToken)
    {
        await using var registration = cancellationToken
            .UnsafeRegister(
                static (state, token) => ((TaskCompletionSource)state!).TrySetCanceled(token),
                elapsed)
            .ConfigureAwait(false);

        await elapsed.Task.ConfigureAwait(false);
    }

    private static ITimer CreateElapsedTimer(
        this TimeProvider timeProvider,
        TaskCompletionSource elapsed,
        TimeSpan delay)
        => timeProvider.CreateTimer(
            static state => ((TaskCompletionSource)state!).TrySetResult(),
            elapsed,
            delay,
            Timeout.InfiniteTimeSpan);
}
