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
            .CreateTimer(
                static state => ((TaskCompletionSource)state!).TrySetResult(),
                elapsed,
                delay,
                Timeout.InfiniteTimeSpan)
            .ConfigureAwait(false);
        await using var registration = cancellationToken
            .UnsafeRegister(
                static (state, token) => ((TaskCompletionSource)state!).TrySetCanceled(token),
                elapsed)
            .ConfigureAwait(false);

        await elapsed.Task.ConfigureAwait(false);
    }
}
