using System.Diagnostics;

namespace Mocha.Testing;

/// <summary>An independent observation interval. Dispose it to cancel all its pending waits.</summary>
public sealed class MessageTrackingSession : IAsyncDisposable, IDisposable
{
    private readonly MessageTracker _tracker;
    private readonly long _start;
    private readonly TimeSpan _timeout;
    private readonly Func<TrackedMessage, bool>? _filter;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _disposed;

    internal MessageTrackingSession(
        MessageTracker tracker,
        long start,
        TimeSpan timeout,
        Func<TrackedMessage, bool>? filter)
    {
        if (timeout != System.Threading.Timeout.InfiniteTimeSpan)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);
        }

        _tracker = tracker;
        _start = start;
        _filter = filter;
        _timeout = timeout;
        _disposed = _lifetime.Token;
    }

    internal TimeSpan Timeout => _timeout;

    public MessageTrackingResult Snapshot() => _tracker.Snapshot(_start, _filter);

    /// <summary>Waits for a successful consumption, including one that finished before this call.</summary>
    public Task<T> WaitForConsumedAsync<T>(
        Func<T, bool>? predicate = null,
        string? host = null,
        CancellationToken cancellationToken = default)
        => WaitForConsumedAsync(null, predicate, host, cancellationToken);

    /// <summary>Waits for the specified application consumer to finish processing the message.</summary>
    public Task<T> WaitForConsumedAsync<T, TConsumer>(
        Func<T, bool>? predicate = null,
        string? host = null,
        CancellationToken cancellationToken = default)
        => WaitForConsumedAsync(typeof(TConsumer), predicate, host, cancellationToken);

    /// <summary>Waits for a successful publish dispatch, which may have staged a message.</summary>
    public Task<T> WaitForPublishedAsync<T>(
        Func<T, bool>? predicate = null,
        string? host = null,
        CancellationToken cancellationToken = default)
        => WaitForDispatchedAsync(MessageKind.Publish, predicate, host, cancellationToken);

    public Task<T> WaitForSentAsync<T>(
        Func<T, bool>? predicate = null,
        string? host = null,
        CancellationToken cancellationToken = default)
        => WaitForDispatchedAsync(MessageKind.Send, predicate, host, cancellationToken);

    /// <summary>Returns the first closed consumer attempt, including a failed or skipped attempt.</summary>
    public Task<TrackedMessage> WaitForConsumeAsync<T, TConsumer>(
        Func<T, bool>? predicate = null,
        string? host = null,
        CancellationToken cancellationToken = default)
        => WaitForAsync(
            m => m.StartedAt == MessageStage.ConsumeStarted
                && m.Stage is MessageStage.Consumed or MessageStage.ShortCircuited or MessageStage.Failed
                && m.ConsumerType == typeof(TConsumer)
                && (host is null || host == m.Host)
                && m.Message is T t
                && (predicate is null || predicate(t)),
            $"attempt of {typeof(TConsumer).Name} for {typeof(T).Name}",
            cancellationToken);

    /// <summary>Waits for the terminal handler. An enclosing middleware or transaction may still fail.</summary>
    public Task<TrackedMessage> WaitForHandledAsync<T, TConsumer>(
        Func<T, bool>? predicate = null,
        string? host = null,
        CancellationToken cancellationToken = default)
        => WaitForDeliveryAsync(
            MessageDeliveryKind.HandlerSucceeded,
            m => m.ConsumerType == typeof(TConsumer)
                && (host is null || host == m.Host)
                && m.Message is T t
                && (predicate is null || predicate(t)),
            cancellationToken);

    public Task<TrackedMessage> WaitForFailedAsync<T>(
        Func<T, bool>? predicate = null,
        string? host = null,
        CancellationToken cancellationToken = default)
        => WaitForAsync(
            m => m.Stage == MessageStage.Failed
                && (host is null || m.Host == host)
                && (m.Message is T t ? predicate is null || predicate(t)
                    : m.MessageType == typeof(T) && predicate is null),
            $"failed {typeof(T).Name} on {host ?? "any host"}",
            cancellationToken);

    /// <summary>Returns the first delivery decision with matching metadata.</summary>
    public Task<TrackedMessage> WaitForDeliveryAsync(
        MessageDeliveryKind kind,
        Func<TrackedMessage, bool>? predicate = null,
        CancellationToken cancellationToken = default)
        => WaitForAsync(
            m => m.Delivery == kind && (predicate is null || predicate(m)),
            kind.ToString(),
            cancellationToken);

    /// <summary>Matches a timeline entry, including a specific consumer, attempt or conversation.</summary>
    public async Task<TrackedMessage> WaitForAsync(
        Func<TrackedMessage, bool> predicate,
        string description,
        CancellationToken cancellationToken = default)
    {
        var items = await WaitForCountAsync(predicate, 1, description, cancellationToken).ConfigureAwait(false);
        return items[0];
    }

    /// <summary>Waits for at least the given count, returning the first matching events in order.</summary>
    public Task<IReadOnlyList<TrackedMessage>> WaitForCountAsync(
        Func<TrackedMessage, bool> predicate,
        int count,
        string description,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        return WaitAsync(predicate, count, description, null, cancellationToken);
    }

    /// <summary>
    /// Waits for a quiet interval beginning at this call. Inactivity cannot establish delivery or completion.
    /// </summary>
    public Task WaitForQuietPeriodAsync(TimeSpan interval, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);
        if (!IsUnlimited)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(interval, _timeout);
        }

        return WaitAsync(null, 0, $"inactivity for {interval}", interval, cancellationToken);
    }

    /// <summary>Fails on a matching event since session start or during the observation window.</summary>
    public async Task ShouldObserveNoneDuringAsync(
        Func<TrackedMessage, bool> predicate,
        TimeSpan window,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentOutOfRangeException.ThrowIfLessThan(window, TimeSpan.Zero);
        var items = await WaitAsync(predicate, 1, "no matches", window, cancellationToken).ConfigureAwait(false);
        if (items.Count > 0)
        {
            throw ThrowHelper.TrackingFailure($"Unexpected event #{items[0].Sequence}.", Snapshot().Timeline);
        }
    }

    private async Task<T> WaitForDispatchedAsync<T>(
        string kind,
        Func<T, bool>? predicate,
        string? host,
        CancellationToken cancellationToken)
    {
        var item = await WaitForAsync(
            m => m.Stage == MessageStage.Dispatched
                && kind == m.Kind
                && (host is null || host == m.Host)
                && m.Message is T t
                && (predicate is null || predicate(t)),
            $"{kind} {typeof(T).Name} by any consumer on {host ?? "any host"}",
            cancellationToken).ConfigureAwait(false);
        return (T)item.Message!;
    }

    private async Task<T> WaitForConsumedAsync<T>(
        Type? consumer,
        Func<T, bool>? predicate,
        string? host,
        CancellationToken cancellationToken)
    {
        var description = $"{MessageStage.Consumed} {typeof(T).Name} "
            + $"by {consumer?.Name ?? "any consumer"} on {host ?? "any host"}";
        var outcomes = new ConsumerOutcomes();
        var items = await WaitAsync(
            static _ => true,
            1,
            description,
            null,
            cancellationToken,
            Resolve).ConfigureAwait(false);
        return (T)items[0].Message!;

        TrackedMessage? Resolve(TrackedMessage item)
        {
            foreach (var outcome in outcomes.Add(item))
            {
                var attempt = outcome.Attempt;
                if ((consumer is not null && consumer != attempt.ConsumerType)
                    || (host is not null && host != attempt.Host)
                    || (_filter is not null && !_filter(attempt)))
                {
                    continue;
                }

                if (outcome.Failure is null)
                {
                    if (attempt.Message is T t && (predicate is null || predicate(t)))
                    {
                        return attempt;
                    }
                }
                else if (consumer is not null && Matches(outcome))
                {
                    throw ThrowHelper.WaitAborted(
                        description,
                        outcome.Failure,
                        Snapshot().Timeline);
                }
            }

            return null;
        }

        bool Matches(ConsumerOutcome outcome)
            => outcome.Message is null
                ? predicate is null
                    && (outcome.Attempt.MessageType is not { } type
                        || typeof(T).IsAssignableFrom(type))
                : outcome.Message is T t && (predicate is null || predicate(t));
    }

    private async Task<IReadOnlyList<TrackedMessage>> WaitAsync(
        Func<TrackedMessage, bool>? predicate,
        int count,
        string description,
        TimeSpan? window,
        CancellationToken cancellationToken,
        Func<TrackedMessage, TrackedMessage?>? resolve = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_disposed, cancellationToken);
        var matches = new List<TrackedMessage>();
        var start = Stopwatch.GetTimestamp();
        var quietSince = start;
        var position = predicate is null ? _tracker.CreateCheckpoint().Position : _start;

        while (true)
        {
            linked.Token.ThrowIfCancellationRequested();
            var (items, signal) = _tracker.Read(position);
            foreach (var observed in items)
            {
                position = observed.Sequence;
                var item = resolve is null ? observed : resolve(observed);
                if (item is null || (resolve is null && _filter is not null && !_filter(item)))
                {
                    continue;
                }

                if (predicate is null)
                {
                    quietSince = Stopwatch.GetTimestamp();
                }
                else if (predicate(item))
                {
                    matches.Add(item);
                    if (matches.Count == count)
                    {
                        return matches;
                    }
                }
            }

            var remaining = IsUnlimited
                ? System.Threading.Timeout.InfiniteTimeSpan
                : _timeout - Stopwatch.GetElapsedTime(start);
            if (window.HasValue)
            {
                var untilWindow = window.Value - Stopwatch.GetElapsedTime(quietSince);
                if (untilWindow <= TimeSpan.Zero)
                {
                    return matches;
                }

                if (IsUnlimited || untilWindow < remaining || predicate is not null)
                {
                    remaining = untilWindow;
                }
            }

            if (!IsUnlimited && remaining <= TimeSpan.Zero)
            {
                throw ThrowHelper.TrackingFailure(
                    $"Timed out after {_timeout:c} waiting for {description}."
                    + (count == 0 ? string.Empty : $" Matched {matches.Count} of {count}."),
                    Snapshot().Timeline);
            }

            try
            {
                await signal.WaitAsync(remaining, linked.Token).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Recheck history after the timer and publisher race.
            }
        }
    }

    private bool IsUnlimited => _timeout == System.Threading.Timeout.InfiniteTimeSpan;

    public void Dispose()
    {
        if (!_disposed.IsCancellationRequested)
        {
            _lifetime.Cancel();
            _lifetime.Dispose();
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
