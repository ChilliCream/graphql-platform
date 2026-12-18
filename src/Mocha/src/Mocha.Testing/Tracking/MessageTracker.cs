using System.Collections.Immutable;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Mocha.Events;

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
    private readonly RunLedger _ledger = new();
    private readonly List<CausalScope> _scopes = [];
    private readonly List<CausalScope> _causalRuns = [];
    private readonly List<TrackedMessage> _unobserved = [];
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();
    private long _sequence;
    private long _attempt;
    private TaskCompletionSource? _changed;
    private RunScope? _exclusive;
    private ImmutableArray<long> _leftRunning = [];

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
        var budget = timeout ?? TimeSpan.FromSeconds(10);
        var session = BeginSession(budget);
        await using var lifetime = session.ConfigureAwait(false);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(budget);
        try
        {
            await action().AsTask().WaitAsync(deadline.Token).ConfigureAwait(false);
            await until(session).WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested
            && !cancellationToken.IsCancellationRequested)
        {
            throw ThrowHelper.TrackingFailure(
                $"Timed out after {budget:c} running the action and its condition.",
                session.Snapshot().Timeline);
        }

        return session.Snapshot();
    }

    public Task<TestRun> RunAsync(
        Func<ValueTask> action,
        CancellationToken cancellationToken = default)
        => RunAsync(action, TestRunOptions.Default, cancellationToken);

    public Task<TestRun> RunAsync(
        Func<ValueTask> action,
        TestRunOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(options);
        return RunAsync(null, 0, action, options, cancellationToken);
    }

    internal Task<TestRun> RunAsync(
        CausalScope? continued,
        int from,
        Func<ValueTask> action,
        TestRunOptions options,
        CancellationToken cancellationToken)
    {
        if (options is { Attribution: RunAttribution.Exclusive, Include: not null })
        {
            throw ThrowHelper.IncludeNeedsCausalRun();
        }

        return RunCoreAsync(continued, from, action, options, cancellationToken);
    }

    private async Task<TestRun> RunCoreAsync(
        CausalScope? continued,
        int from,
        Func<ValueTask> action,
        TestRunOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = options.TimeProvider ?? TimeProvider.System;
        var timeout = options.EffectiveTimeout;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (timeout != Timeout.InfiniteTimeSpan)
        {
            deadline.CancelAfter(timeout);
        }

        var scope = Open(continued, options);
        var completed = false;
        var returned = false;
        try
        {
            try
            {
                await TestRunContext.InvokeAsync(scope as CausalScope, action)
                    .AsTask()
                    .WaitAsync(deadline.Token)
                    .ConfigureAwait(false);
            }
            catch (RemoteErrorException error)
            {
                TrackedMessage? failure;
                lock (_history)
                {
                    failure = scope.FirstFailureOf(error.MessageId, from);
                }

                throw ThrowHelper.RequestFailed(error, failure, Slice(scope, from));
            }

            returned = true;
            while (true)
            {
                TrackedMessage? failure;
                TestRun? candidate = null;
                Task signal;
                lock (_history)
                {
                    failure = options.AllowFailures ? null : scope.FirstFailure(from);
                    if (failure is null && scope.IsIdle(time.GetUtcNow()))
                    {
                        candidate = new TestRun(scope, from, scope.Count, options);
                    }

                    signal = scope.Changed;
                }

                if (failure is not null)
                {
                    throw ThrowHelper.RunFailed(failure, Slice(scope, from));
                }

                if (candidate is not null)
                {
                    if (options.Until is { } until ? until(candidate) : true)
                    {
                        if (options.Until is null && Untracked(scope, from) is { } untracked)
                        {
                            throw ThrowHelper.RunNeedsCondition(untracked, candidate.Timeline);
                        }

                        completed = true;
                        return candidate;
                    }
                }

                await signal.WaitAsync(deadline.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested
            && !cancellationToken.IsCancellationRequested)
        {
            string pending;
            lock (_history)
            {
                pending = scope.DescribePending(time.GetUtcNow());
            }

            throw ThrowHelper.RunTimedOut(
                timeout,
                pending,
                returned,
                options.Until is not null,
                Slice(scope, from));
        }
        finally
        {
            Close(scope, completed);
        }
    }

    private RunScope Open(CausalScope? continued, TestRunOptions options)
    {
        lock (_history)
        {
            RunScope scope;
            if (options.Attribution == RunAttribution.Exclusive)
            {
                if ((_exclusive ?? _causalRuns.FirstOrDefault()) is { } open)
                {
                    throw ThrowHelper.RunAlreadyOpen(open.Slice(0, open.Count));
                }

                if (_ledger.Executing(_leftRunning) is { Count: > 0 } executing)
                {
                    throw ThrowHelper.WorkLeftRunning(
                        TrackingDiagnostics.FormatPending(executing, []));
                }

                _leftRunning = [];
                scope = _exclusive = new RunScope(this, _ledger);
            }
            else
            {
                if (_exclusive is not null)
                {
                    throw ThrowHelper.ExclusiveRunOpen(_exclusive.Slice(0, _exclusive.Count));
                }

                var causal = continued ?? new CausalScope(this);
                causal.Include = options.Include;
                if (!_scopes.Contains(causal))
                {
                    _scopes.Add(causal);
                }

                _causalRuns.Add(causal);
                scope = causal;
            }

            scope.WaitForOutboxRelay = options.WaitForOutboxRelay;
            return scope;
        }
    }

    private void Close(RunScope scope, bool completed)
    {
        lock (_history)
        {
            if (scope is CausalScope causal)
            {
                _causalRuns.Remove(causal);
                if (!completed || !causal.HasParkedWork)
                {
                    _scopes.Remove(causal);
                }
            }
            else
            {
                _exclusive = null;
                if (!completed)
                {
                    _leftRunning = _ledger.OpenAttempts();
                }
            }
        }
    }

    internal IReadOnlyList<TrackedMessage> TakeUnobserved()
    {
        lock (_history)
        {
            var result = _unobserved.ToArray();
            _unobserved.Clear();
            return result;
        }
    }

    private ImmutableArray<TrackedMessage> Slice(RunScope scope, int from)
    {
        lock (_history)
        {
            return scope.Slice(from, scope.Count);
        }
    }

    private TrackedMessage? Untracked(RunScope scope, int from)
    {
        lock (_history)
        {
            return scope.FirstUntracked(from);
        }
    }

    internal long NextAttemptId() => Interlocked.Increment(ref _attempt);

    internal void Record(TrackedMessage item)
    {
        TaskCompletionSource? signal;
        List<TaskCompletionSource>? scopes = null;
        lock (_history)
        {
            var index = (int)(_sequence % _history.Length);
            item = item with { Sequence = ++_sequence, Timestamp = _elapsed.Elapsed };
            _history[index] = item;
            signal = _changed;
            _changed = null;

            var note = _ledger.Account(item);
            var observed = false;
            if (_exclusive is { } exclusive)
            {
                exclusive.Append(item, note);
                observed = true;
                if (exclusive.TakeSignal() is { } changed)
                {
                    (scopes ??= []).Add(changed);
                }
            }

            foreach (var scope in _scopes)
            {
                if (scope.TryAccept(item))
                {
                    observed = true;
                    if (scope.TakeSignal() is { } changed)
                    {
                        (scopes ??= []).Add(changed);
                    }
                }
            }

            if (!observed && item.Stage == MessageStage.DispatchStarted && _unobserved.Count < 100)
            {
                _unobserved.Add(item);
            }
        }

        signal?.TrySetResult();
        if (scopes is not null)
        {
            foreach (var changed in scopes)
            {
                changed.TrySetResult();
            }
        }
    }

    internal MessageTrackingResult Snapshot(long position, Func<TrackedMessage, bool>? filter = null)
    {
        TrackedMessage[] items;
        lock (_history)
        {
            items = CopySince(position);
        }

        return new([.. items], filter);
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
        if (TryRegister(builder, null, host))
        {
            builder.Services.AddSingleton(
                sp => sp.GetRequiredService<MessageTracker>().ForHost(host, builder.Name));
        }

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
        return TryRegister(builder, tracker, host)
            ? builder.AddDiagnosticEventListener(tracker.ForHost(host, builder.Name))
            : builder;
    }

    private static bool TryRegister(
        IMessageBusHostBuilder builder,
        MessageTracker? tracker,
        string host)
    {
        var registration = new TrackingRegistration(tracker, host, builder.Name);
        if (builder.Services.Any(d => d.ServiceType == typeof(TrackingRegistration)
            && registration.Equals(d.ImplementationInstance)))
        {
            return false;
        }

        builder.Services.AddSingleton(registration);
        return true;
    }

    private sealed record TrackingRegistration(MessageTracker? Tracker, string Host, string Bus);
}
