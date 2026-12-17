using System.Diagnostics;

namespace Mocha.Testing;

/// <summary>
/// Records messages in arrival order. Each wait reads the full history independently and
/// can match an earlier delivery or one that arrives while waiting.
/// </summary>
public sealed class MessageProbe<T> where T : notnull
{
    private readonly List<T> _messages = [];
    private TaskCompletionSource? _changed;

    /// <summary>Gets a snapshot of the messages recorded so far.</summary>
    public IReadOnlyList<T> Messages
    {
        get
        {
            lock (_messages)
            {
                return _messages.ToArray();
            }
        }
    }

    /// <summary>Records a message by reference and wakes any pending waits.</summary>
    public void Record(T message)
    {
        ArgumentNullException.ThrowIfNull(message);

        TaskCompletionSource? changed;
        lock (_messages)
        {
            _messages.Add(message);
            changed = _changed;
            _changed = null;
        }

        changed?.TrySetResult();
    }

    /// <summary>
    /// Returns the first matching message, or throws <see cref="TimeoutException"/> if none
    /// arrives within the timeout. The default timeout is ten seconds.
    /// </summary>
    public async Task<T> WaitAsync(
        Func<T, bool>? predicate = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var duration = timeout ?? TimeSpan.FromSeconds(10);
        if (duration != Timeout.InfiniteTimeSpan)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(duration, TimeSpan.Zero, nameof(timeout));
        }

        var start = Stopwatch.GetTimestamp();
        int existing;
        lock (_messages)
        {
            existing = _messages.Count;
        }

        var index = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            Task? pending = null;
            T message = default!;
            lock (_messages)
            {
                if (index < _messages.Count)
                {
                    message = _messages[index++];
                }
                else
                {
                    _changed ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
                    pending = _changed.Task;
                }
            }

            // Run predicates outside the lock so slow assertions never block the handler.
            if (pending is null && (predicate is null || predicate(message)))
            {
                return message;
            }

            var remaining = duration == Timeout.InfiniteTimeSpan
                ? duration
                : duration - Stopwatch.GetElapsedTime(start);
            if (index >= existing && duration != Timeout.InfiniteTimeSpan && remaining <= TimeSpan.Zero)
            {
                throw ThrowHelper.ProbeTimedOut(typeof(T), duration, index);
            }

            if (pending is not null)
            {
                try
                {
                    await pending.WaitAsync(remaining, cancellationToken).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    throw ThrowHelper.ProbeTimedOut(typeof(T), duration, index);
                }
            }
        }
    }
}

/// <summary>Registers message probes on a configured bus.</summary>
public static class MessageProbeExtensions
{
    /// <summary>Subscribes a new probe to deliveries of <typeparamref name="T"/>.</summary>
    public static MessageProbe<T> Observe<T>(this IMessageBusHostBuilder builder) where T : notnull
        => builder.SubscribeProbe<T>();

    /// <summary>Adds a real event subscriber that records its own deliveries.</summary>
    public static MessageProbe<T> SubscribeProbe<T>(this IMessageBusHostBuilder builder) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(builder);

        var probe = new MessageProbe<T>();
        builder.AddEventHandler<T>(probe.Record);
        return probe;
    }
}
