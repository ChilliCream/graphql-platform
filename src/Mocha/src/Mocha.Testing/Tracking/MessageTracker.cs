using System.Collections.Immutable;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Mocha.Testing;

/// <summary>A position in one tracker's history. Creating or using one never advances another reader.</summary>
public readonly struct MessageCheckpoint
{
    internal MessageCheckpoint(MessageTracker tracker, long position)
    {
        Tracker = tracker;
        Position = position;
    }

    internal MessageTracker Tracker { get; }
    internal long Position { get; }
}

/// <summary>Records a bounded timeline across one or more buses without registering subscribers.</summary>
public sealed class MessageTracker
{
    private readonly TrackedMessage[] _history;
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();
    private long _sequence;
    private long _attempt;
    private TaskCompletionSource? _changed;

    /// <summary>The maximum number of events to retain. An expired checkpoint fails explicitly.</summary>
    public MessageTracker(int capacity = 8192)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _history = new TrackedMessage[capacity];
    }

    /// <summary>Creates a listener to register on a host before building its runtime.</summary>
    public IMessagingDiagnosticEventListener ForHost(string host, string bus = "default")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        return new TrackingListener(this, host, string.IsNullOrEmpty(bus) ? "default" : bus);
    }

    public MessageCheckpoint CreateCheckpoint()
    {
        lock (_history)
        {
            return new(this, _sequence);
        }
    }

    /// <summary>Starts observing future operations. The default timeout per wait is ten seconds.</summary>
    public MessageTrackingSession BeginSession(
        TimeSpan? timeout = null,
        Func<TrackedMessage, bool>? filter = null)
        => BeginSession(CreateCheckpoint(), timeout, filter);

    /// <summary>Includes all events after a checkpoint, including events before the first wait.</summary>
    public MessageTrackingSession BeginSession(
        MessageCheckpoint checkpoint,
        TimeSpan? timeout = null,
        Func<TrackedMessage, bool>? filter = null)
        => new(this, Validate(checkpoint), timeout ?? TimeSpan.FromSeconds(10), filter);

    /// <summary>Returns the complete history since the checkpoint, failing on truncation.</summary>
    public MessageTrackingResult Since(MessageCheckpoint checkpoint) => Snapshot(Validate(checkpoint));

    /// <summary>Returns the complete history. Use a checkpoint for long-lived fixtures.</summary>
    public MessageTrackingResult Snapshot() => Snapshot(0);

    /// <summary>Runs an action and waits for an explicit condition within an independent session.</summary>
    public async Task<MessageTrackingResult> TrackAsync(
        Func<ValueTask> action,
        Func<MessageTrackingSession, Task> until,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(until);
        cancellationToken.ThrowIfCancellationRequested();
        var session = BeginSession(timeout);
        await using var lifetime = session.ConfigureAwait(false);
        await action().ConfigureAwait(false);
        await until(session).WaitAsync(cancellationToken).ConfigureAwait(false);
        return session.Snapshot();
    }

    internal long NextAttemptId() => Interlocked.Increment(ref _attempt);

    internal void Record(TrackedMessage item)
    {
        TaskCompletionSource? signal;
        lock (_history)
        {
            var index = (int)(_sequence % _history.Length);
            _history[index] = item with { Sequence = ++_sequence, Timestamp = _elapsed.Elapsed };
            signal = _changed;
            _changed = null;
        }

        signal?.TrySetResult();
    }

    internal MessageTrackingResult Snapshot(long position, Func<TrackedMessage, bool>? filter = null)
    {
        TrackedMessage[] items;
        lock (_history)
        {
            items = CopySince(position);
        }

        return new(filter is null ? [.. items] : items.Where(filter).ToImmutableArray());
    }

    internal (TrackedMessage[] Items, Task Signal) Read(long position)
    {
        lock (_history)
        {
            _changed ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            return (CopySince(position), _changed.Task);
        }
    }

    private long Validate(MessageCheckpoint checkpoint)
        => checkpoint.Tracker == this ? checkpoint.Position : throw ThrowHelper.InvalidCheckpoint();

    private TrackedMessage[] CopySince(long position)
    {
        var count = _sequence - position;
        if (count > _history.Length)
        {
            throw ThrowHelper.HistoryLost(_history.Length);
        }

        if (count == 0)
        {
            return [];
        }

        var result = new TrackedMessage[count];
        var index = (int)(position % _history.Length);
        var first = Math.Min(result.Length, _history.Length - index);
        Array.Copy(_history, index, result, 0, first);
        Array.Copy(_history, 0, result, first, result.Length - first);
        return result;
    }
}

/// <summary>Registers passive tracking with an existing Mocha bus.</summary>
public static class MessageTrackingExtensions
{
    /// <summary>Registers one tracker in the application's service collection.</summary>
    public static IMessageBusHostBuilder AddMessageTracking(
        this IMessageBusHostBuilder builder,
        string host = "default")
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(_ => new MessageTracker());
        builder.Services.AddSingleton(sp => sp.GetRequiredService<MessageTracker>().ForHost(host, builder.Name));
        return builder;
    }

    /// <summary>Registers a shared tracker with a host identifier for cross-service tests.</summary>
    public static IMessageBusHostBuilder AddMessageTracking(
        this IMessageBusHostBuilder builder,
        MessageTracker tracker,
        string host = "default")
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(tracker);
        builder.Services.TryAddSingleton(tracker);
        return builder.AddDiagnosticEventListener(tracker.ForHost(host, builder.Name));
    }
}
