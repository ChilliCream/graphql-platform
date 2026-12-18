using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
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
    private readonly RunLedger _ledger;
    private readonly List<CausalScope> _scopes = [];
    private readonly List<CausalScope> _causalRuns = [];
    private readonly List<Leftover> _leftRunning = [];
    private readonly List<TrackedMessage> _outside = [];
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();
    private long _sequence;
    private long _attempt;
    private TaskCompletionSource? _changed;
    private RunScope? _exclusive;
    private bool _started;
    private int _outsideCount;

    /// <summary>The maximum number of events to retain. An expired checkpoint fails explicitly.</summary>
    public MessageTracker(int capacity = 8192)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _history = new TrackedMessage[capacity];
        _ledger = new RunLedger(Consumed);
    }

    internal ConsumedQueues Consumed { get; } = new();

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
        return RunAsync(null, 0, _ => action(), options, cancellationToken);
    }

    public Task<TestRun> RunAsync(
        Func<CancellationToken, ValueTask> action,
        CancellationToken cancellationToken = default)
        => RunAsync(action, TestRunOptions.Default, cancellationToken);

    public Task<TestRun> RunAsync(
        Func<CancellationToken, ValueTask> action,
        TestRunOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(options);
        return RunAsync(null, 0, action, options, cancellationToken);
    }

    public void ShouldHaveNoWorkOutsideRuns()
    {
        MessageTrackingException? error;
        lock (_history)
        {
            error = LeftRunning(includeOutside: true) ?? OutsideRuns();
            ClearOutside();
        }

        if (error is not null)
        {
            throw error;
        }
    }

    internal Task<TestRun> RunAsync(
        CausalScope? continued,
        int from,
        Func<CancellationToken, ValueTask> action,
        TestRunOptions options,
        CancellationToken cancellationToken)
    {
        if (options is { Attribution: RunAttribution.Exclusive, Include: not null })
        {
            throw ThrowHelper.IncludeNeedsCausalRun();
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(options.StopTimeout, TimeSpan.Zero);
        return RunCoreAsync(continued, from, action, options, cancellationToken);
    }

    private async Task<TestRun> RunCoreAsync(
        CausalScope? continued,
        int from,
        Func<CancellationToken, ValueTask> action,
        TestRunOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = options.TimeProvider ?? TimeProvider.System;
        var timeout = options.EffectiveTimeout;
        var scope = Open(continued, options);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var deadline = new CancellationTokenSource();
        Task? started = null;
        var returnedByDeadline = false;
        var registration = deadline.Token.Register(() =>
        {
            returnedByDeadline = started is { IsCompletedSuccessfully: true };
            try
            {
                stop.Cancel();
            }
            catch (AggregateException)
            {
            }
        });
        await using var expiry = registration.ConfigureAwait(false);
        var running = Task.CompletedTask;
        var returnedAtOnce = false;
        Func<Exception> ending;
        try
        {
            if (timeout != Timeout.InfiniteTimeSpan)
            {
                deadline.CancelAfter(timeout);
            }

            running = TestRunContext.InvokeAsync(scope as CausalScope, action, stop.Token);
            returnedAtOnce = running.IsCompletedSuccessfully;
            started = running;
            _ = running.ContinueWith(
                static task => _ = task.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted
                | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            while (true)
            {
                var returned = running.IsCompleted;
                stop.Token.ThrowIfCancellationRequested();
                TrackedMessage? failure;
                TrackedMessage? unconsumed;
                TrackedMessage? untracked;
                TestRun? candidate = null;
                Task signal;
                lock (_history)
                {
                    failure = options.AllowFailures ? null : scope.FirstFailure(from);
                    unconsumed = scope.FirstUnconsumed(from);
                    untracked = scope.FirstUntracked(from);
                    if (returned
                        && failure is null
                        && unconsumed is null
                        && untracked is null
                        && scope.IsIdle(time.GetUtcNow()))
                    {
                        candidate = new TestRun(scope, from, scope.Count, options);
                    }

                    signal = scope.Changed;
                }

                if (returned && ActionFailure(running) is { } thrown)
                {
                    ending = () => Translate(scope, from, thrown);
                    break;
                }

                if (untracked is not null
                    && Precedes(untracked, failure)
                    && Precedes(untracked, unconsumed))
                {
                    ending = () => ThrowHelper.QueuesNotObserved(untracked, Slice(scope, from));
                    break;
                }

                if (unconsumed is not null && Precedes(unconsumed, failure))
                {
                    ending = () => ThrowHelper.QueueNotConsumed(unconsumed, Slice(scope, from));
                    break;
                }

                if (failure is not null)
                {
                    ending = () =>
                        ActionFailure(running) is { } own and not OperationCanceledException
                            ? Translate(scope, from, own)
                            : ThrowHelper.RunFailed(failure, Slice(scope, from));
                    break;
                }

                if (candidate is not null)
                {
                    Close(scope, true, running);
                    return candidate;
                }

                await (returned ? signal : Task.WhenAny(signal, running))
                    .WaitAsync(stop.Token)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            ending = () => new OperationCanceledException(cancellationToken);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            string pending;
            lock (_history)
            {
                pending = scope.DescribePending(time.GetUtcNow());
            }

            var actionReturned = returnedAtOnce || returnedByDeadline;
            ending = () => ThrowHelper.RunTimedOut(
                timeout,
                pending,
                actionReturned,
                Slice(scope, from));
        }
        catch (Exception error)
        {
            ending = () => error;
        }

        Exception original;
        try
        {
            await CancelAsync(stop).ConfigureAwait(false);
            await StopAsync(scope, running, time, options.StopTimeout).ConfigureAwait(false);
            original = ending();
        }
        finally
        {
            Close(scope, false, running);
        }

        return await Task.FromException<TestRun>(original).ConfigureAwait(false);
    }

    private static async Task CancelAsync(CancellationTokenSource stop)
    {
        try
        {
            await stop.CancelAsync().ConfigureAwait(false);
        }
        catch (AggregateException)
        {
        }
    }

    private async Task StopAsync(
        RunScope scope,
        Task running,
        TimeProvider time,
        TimeSpan bound)
    {
        using var limit = new CancellationTokenSource(bound);
        try
        {
            while (true)
            {
                Task signal;
                lock (_history)
                {
                    if (running.IsCompleted && scope.IsIdle(time.GetUtcNow()))
                    {
                        return;
                    }

                    signal = scope.Changed;
                }

                await (running.IsCompleted ? signal : Task.WhenAny(signal, running))
                    .WaitAsync(limit.Token)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
        }
    }

    private static Exception? ActionFailure(Task running)
    {
        if (!running.IsCompleted || running.IsCompletedSuccessfully)
        {
            return null;
        }

        try
        {
            running.GetAwaiter().GetResult();
            return null;
        }
        catch (Exception error)
        {
            return error;
        }
    }

    private Exception Translate(RunScope scope, int from, Exception error)
    {
        if (error is not RemoteErrorException remote)
        {
            return error;
        }

        TrackedMessage? failure;
        lock (_history)
        {
            failure = scope.FirstFailureOf(remote.MessageId, from);
        }

        return ThrowHelper.RequestFailed(remote, failure, Slice(scope, from));
    }

    private RunScope Open(CausalScope? continued, TestRunOptions options)
    {
        lock (_history)
        {
            RunScope scope;
            if (!_started)
            {
                _started = true;
                ClearOutside();
            }

            if (options.Attribution == RunAttribution.Exclusive)
            {
                if ((_exclusive ?? _causalRuns.FirstOrDefault()) is { } open)
                {
                    throw ThrowHelper.RunAlreadyOpen(open.Slice(0, open.Count));
                }

                if (LeftRunning(includeOutside: false) is { } running)
                {
                    throw running;
                }

                if (OutsideRuns() is { } outside)
                {
                    ClearOutside();
                    throw outside;
                }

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
            scope.ExternalQueues = options.ExternalQueues;
            return scope;
        }
    }

    private void Close(RunScope scope, bool completed, Task running)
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
            }

            if (!completed)
            {
                var attempts = scope.Ledger.OpenAttempts();
                if (!running.IsCompleted || attempts.Length > 0)
                {
                    _leftRunning.Add(new Leftover(running, attempts));
                }
            }
        }
    }

    private MessageTrackingException? LeftRunning(bool includeOutside)
    {
        _leftRunning.RemoveAll(l => l.Action.IsCompleted && !l.Attempts.Any(_ledger.IsOpen));
        if (_leftRunning.Count == 0)
        {
            return null;
        }

        var executing = new StringBuilder();
        foreach (var leftover in _leftRunning)
        {
            if (!leftover.Action.IsCompleted)
            {
                executing.AppendLine("  (the action of an earlier run)");
            }

            executing.Append(
                TrackingDiagnostics.FormatPending(_ledger.Executing(leftover.Attempts), []));
        }

        return includeOutside
            ? ThrowHelper.WorkLeftRunning(executing.ToString(), _outside, _outsideCount)
            : ThrowHelper.WorkLeftRunning(executing.ToString(), [], 0);
    }

    private MessageTrackingException? OutsideRuns()
        => _outsideCount == 0 ? null : ThrowHelper.WorkOutsideRuns(_outside, _outsideCount);

    private void ClearOutside()
    {
        _outside.Clear();
        _outsideCount = 0;
    }

    private ImmutableArray<TrackedMessage> Slice(RunScope scope, int from)
    {
        lock (_history)
        {
            return scope.Slice(from, scope.Count);
        }
    }

    private static bool Precedes(TrackedMessage item, TrackedMessage? other)
        => other is null || item.Sequence < other.Sequence;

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

            var receiver = item.Delivery
                is MessageDeliveryKind.ReceiverStarted or MessageDeliveryKind.ReceiverStopped;
            if (receiver)
            {
                Consumed.Account(item);
            }

            var note = _ledger.Account(item);
            var observed = receiver;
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
                }
                else if (!receiver)
                {
                    continue;
                }

                if (scope.TakeSignal() is { } changed)
                {
                    (scopes ??= []).Add(changed);
                }
            }

            if (!observed && _causalRuns.Count == 0)
            {
                _outsideCount++;
                if (_outside.Count < TrackingDiagnostics.MaxRows)
                {
                    _outside.Add(item);
                }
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

    private sealed record Leftover(Task Action, ImmutableArray<long> Attempts);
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
