using Mocha.Threading;

namespace Mocha.Transport.Postgres;

/// <summary>
/// A trigger that schedules a wake-up signal at a specific time, used to avoid busy-waiting
/// on scheduled messages. When the scheduled time arrives, the trigger sets the
/// <see cref="AsyncAutoResetEvent"/> to wake up the receive endpoint's polling loop.
/// </summary>
internal sealed class PostgresDelayedTrigger : IAsyncDisposable
{
    // A timer cannot wait longer than about 49 days. A trigger for a later time fires after a day,
    // and the endpoint arms it again.
    private static readonly TimeSpan s_maxDelay = TimeSpan.FromDays(1);

    private readonly CancellationTokenSource _cts;
    private readonly AsyncAutoResetEvent _signal;
    private readonly Task _delayTask;
    private bool _isSet;

    public PostgresDelayedTrigger(
        DateTimeOffset scheduledAt,
        AsyncAutoResetEvent receiveMessageSignal,
        TimeProvider timeProvider)
    {
        ScheduledAt = scheduledAt;
        _signal = receiveMessageSignal;
        _cts = new CancellationTokenSource();
        _delayTask = DelayedTriggerAsync(timeProvider, _cts.Token);
    }

    /// <summary>
    /// Gets the time at which this trigger is scheduled to fire.
    /// </summary>
    public DateTimeOffset ScheduledAt { get; }

    /// <summary>
    /// Gets whether this trigger has already fired.
    /// </summary>
    public bool IsSet => _isSet;

    private async Task DelayedTriggerAsync(TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        try
        {
            var latest = timeProvider.GetUtcNow() + s_maxDelay;

            await timeProvider
                .DelayUntilAsync(ScheduledAt < latest ? ScheduledAt : latest, cancellationToken)
                .ConfigureAwait(false);

            _isSet = true;
            _signal.Set();
        }
        catch (OperationCanceledException)
        {
            // Expected when disposed before scheduled time
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        await _delayTask.ConfigureAwait(false);
        _cts.Dispose();
    }
}
