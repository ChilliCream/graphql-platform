using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using GreenDonut;

namespace HotChocolate.Fetching;

/// <summary>
/// <para>
/// The default batch dispatcher that coordinates efficient batch dispatching between DataLoader and
/// the Hot Chocolate execution engine. This dispatcher uses timing and prioritization strategies
/// to optimize batching efficiency while maintaining low latency.
/// </para>
/// <para>
/// The dispatcher processes batches based on their modification timestamps, prioritizing
/// batches that haven't received new keys for the longest time. This allows newer batches
/// to accumulate additional keys while older, "settled" batches are dispatched for
/// optimal throughput.
/// </para>
/// </summary>
public sealed partial class BatchDispatcher : IBatchDispatcher
{
    private const long MinEscalationThresholdUs = 2_000;

    private readonly AsyncAutoResetEvent _signal = new();
#if NET9_0_OR_GREATER
    private readonly Lock _sync = new();
#else
    private readonly object _sync = new();
#endif
    private readonly HashSet<Batch> _enqueuedBatches = [];
    private readonly IDataLoaderDiagnosticEvents _diagnosticEvents;
    private readonly BatchDispatcherOptions _options;
    private List<Task>? _dispatchTasks;
    private List<Task>? _inFlightDispatches;
    private int _openBatches;
    private int _isCoordinatorRunning;
    private ImmutableArray<ExecutorSession> _sessions = [];
    private CancellationTokenSource? _coordinatorCts;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="BatchDispatcher"/> class.
    /// </summary>
    public BatchDispatcher(IDataLoaderDiagnosticEvents diagnosticEvents, BatchDispatcherOptions options = default)
    {
        ArgumentNullException.ThrowIfNull(diagnosticEvents);

        _diagnosticEvents = diagnosticEvents;
        _options = options;
    }

    /// <summary>
    /// <para>Subscribe to the batch dispatcher events.</para>
    /// <para>
    /// Subscribers will be notified when the coordinator starts/completes and
    /// when batches are enqueued, evaluated and dispatched.
    /// </para>
    /// </summary>
    /// <param name="observer">
    /// The observer that will be notified. about dispatcher events.
    /// </param>
    /// <returns>
    /// Returns the subscription session that when being disposed will unsubscribe the observer.
    /// </returns>
    public IDisposable Subscribe(IObserver<BatchDispatchEventArgs> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        return new ExecutorSession(observer, this);
    }

    /// <inheritdoc cref="IBatchDispatcher"/>
    public void BeginDispatch(CancellationToken cancellationToken = default)
    {
        _signal.Set();
        EnsureCoordinatorIsRunning();
    }

    private void EnsureCoordinatorIsRunning()
    {
        if (_isCoordinatorRunning == 1)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _isCoordinatorRunning, 1, 0) == 0)
        {
            _ = CoordinatorAsync(GetCoordinatorToken());
        }
    }

    /// <summary>
    /// Gets the token that stops the coordinator when the dispatcher is disposed.
    /// </summary>
    private CancellationToken GetCoordinatorToken()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_coordinatorCts is null)
            {
                _coordinatorCts = new CancellationTokenSource();
                _coordinatorCts.Token.Register(_signal.Set);
            }

            return _coordinatorCts.Token;
        }
    }

    private async Task CoordinatorAsync(CancellationToken stoppingToken)
    {
        using var scope = _diagnosticEvents.RunBatchDispatchCoordinator();

        var backlog = new PriorityQueue<Batch, long>();
        _dispatchTasks ??= new List<Task>(4);
        _inFlightDispatches ??= new List<Task>(4);

        Send(BatchDispatchEventType.CoordinatorStarted);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await _signal;

                if (stoppingToken.IsCancellationRequested)
                {
                    break;
                }

                await EvaluateAndDispatchAsync(
                        backlog,
                        _dispatchTasks,
                        _inFlightDispatches,
                        stoppingToken)
                    .ConfigureAwait(false);
            }

            // Dispatches that completed before the coordinator stopped are still reported.
            var completedDispatches = await CompleteInFlightDispatchesAsync(_inFlightDispatches)
                .ConfigureAwait(false);

            if (completedDispatches > 0)
            {
                _diagnosticEvents.BatchDispatched(completedDispatches);
                Send(BatchDispatchEventType.Dispatched);
            }
        }
        catch (Exception ex)
        {
            _diagnosticEvents.BatchDispatchError(ex);
            throw;
        }
        finally
        {
            Interlocked.Exchange(ref _isCoordinatorRunning, 0);
            Send(BatchDispatchEventType.CoordinatorCompleted);
        }
    }

    private async Task EvaluateAndDispatchAsync(
        PriorityQueue<Batch, long> backlog,
        List<Task> dispatchTasks,
        List<Task> inFlightDispatches,
        CancellationToken stoppingToken)
    {
        // Stopwatch timestamp marking the start of the current streak of
        // evaluation rounds without a dispatch. A value of 0 means no streak is active.
        long noDispatchSince = 0;

        // The escalation threshold is twice the settle time floored at 2 ms.
        var batchSettleTimeUs = _options.BatchSettleTimeUs;
        var escalationThresholdUs = Math.Max(2 * batchSettleTimeUs, MinEscalationThresholdUs);

        while (!stoppingToken.IsCancellationRequested)
        {
            var completedDispatches = await CompleteInFlightDispatchesAsync(inFlightDispatches)
                .ConfigureAwait(false);

            if (completedDispatches > 0)
            {
                _diagnosticEvents.BatchDispatched(completedDispatches);
                Send(BatchDispatchEventType.Dispatched);
                noDispatchSince = 0;
            }

            var openBatches = Volatile.Read(ref _openBatches);

            // If we have no open batches to evaluate and all in-flight dispatches
            // are completed, we can stop and wait for another signal.
            // If there are in-flight dispatches still running we also stop and
            // wait for their completion signal.
            if (openBatches == 0)
            {
                return;
            }

            // Clear the state for the next evaluation round.
            backlog.Clear();
            dispatchTasks.Clear();

            EvaluateOpenBatches(backlog, dispatchTasks);

            // If the evaluation selected batches for dispatch, we register them
            // as in-flight and continue evaluation without waiting for completion.
            if (dispatchTasks.Count > 0)
            {
                RegisterInFlightDispatches(dispatchTasks, inFlightDispatches);
                noDispatchSince = 0;
                await Task.Yield();
                continue;
            }

            // Signal once per no-dispatch streak that we have evaluated all
            // enqueued batches without dispatching any.
            if (noDispatchSince == 0)
            {
                noDispatchSince = Stopwatch.GetTimestamp();
                _diagnosticEvents.BatchEvaluated(openBatches);
                Send(BatchDispatchEventType.Evaluated);
            }

            // Yield between evaluation rounds so executing resolvers get time
            // to add more data requirements to the open batches. Under load the
            // yield queues behind real work, which widens the aggregation window.
            await Task.Yield();

            // If we have gone a long stretch without any dispatch, back off with
            // a real delay to avoid busy-spinning while resolvers are stalled.
            var noDispatchStreakUs = TicksToUs(Stopwatch.GetTimestamp() - noDispatchSince);
            if (noDispatchStreakUs > escalationThresholdUs)
            {
                await Task.Delay(1, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private void RegisterInFlightDispatches(
        List<Task> dispatchTasks,
        List<Task> inFlightDispatches)
    {
        foreach (var dispatchTask in dispatchTasks)
        {
            if (!dispatchTask.IsCompleted)
            {
                _ = dispatchTask.ContinueWith(
                    static (_, state) => ((AsyncAutoResetEvent)state!).Set(),
                    _signal,
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }

            inFlightDispatches.Add(dispatchTask);
        }
    }

    private static async Task<int> CompleteInFlightDispatchesAsync(List<Task> inFlightDispatches)
    {
        var completedDispatches = 0;

        for (var i = inFlightDispatches.Count - 1; i >= 0; i--)
        {
            var dispatchTask = inFlightDispatches[i];

            if (!dispatchTask.IsCompleted)
            {
                continue;
            }

            await dispatchTask.ConfigureAwait(false);
            inFlightDispatches.RemoveAt(i);
            completedDispatches++;
        }

        return completedDispatches;
    }

    private void EvaluateOpenBatches(
        PriorityQueue<Batch, long> backlog,
        List<Task> dispatchTasks)
    {
        Batch? singleBatch = null;

        // Fill the evaluation backlog with the current enqueued batches.
        // The backlog orders batches by ModifiedTimestamp, so batches that
        // haven't been touched by a DataLoader for the longest time are evaluated first,
        // giving them the highest likelihood of being dispatched.
        lock (_enqueuedBatches)
        {
            if (_enqueuedBatches.Count == 1)
            {
                singleBatch = _enqueuedBatches.First();
            }
            else
            {
                foreach (var batch in _enqueuedBatches)
                {
                    backlog.Enqueue(batch, batch.ModifiedTimestamp);
                }
            }
        }

        // In each evaluation round, we try to touch all batches in the backlog.
        // If a batch has had no interaction with a DataLoader since the last evaluation
        // (i.e., we can touch it twice without the DataLoader resetting its status)
        // and it has received no new items for at least the configured settle time,
        // we complete the batch by dispatching it.
        //
        // Additionally, if a batch has been waiting longer than maxBatchAgeUs,
        // we force dispatch it regardless of its status to prevent starvation
        // under continuous high load.
        //
        // We stop evaluation when we have touched all batches.
        if (singleBatch is not null)
        {
            // we have an optimized path if there is only a single batch to evaluate.
            EvaluateSingleOpenBatches(singleBatch, dispatchTasks);
        }
        else
        {
            EvaluateMultipleOpenBatches(backlog, dispatchTasks);
        }
    }

    private void EvaluateMultipleOpenBatches(
        PriorityQueue<Batch, long> backlog,
        List<Task> dispatchTasks)
    {
        var now = Stopwatch.GetTimestamp();
        var maxBatchAgeUs = _options.MaxBatchWaitTimeUs;
        var batchSettleTimeUs = _options.BatchSettleTimeUs;

        while (backlog.TryDequeue(out var batch, out _))
        {
            var shouldDispatch =
                batch.Touch()
                && TicksToUs(now - batch.ModifiedTimestamp) >= batchSettleTimeUs;

            if (!shouldDispatch && maxBatchAgeUs != 0)
            {
                shouldDispatch = TicksToUs(now - batch.CreatedTimestamp) > maxBatchAgeUs;
            }

            if (shouldDispatch)
            {
                lock (_enqueuedBatches)
                {
                    _enqueuedBatches.Remove(batch);
                }

                Interlocked.Decrement(ref _openBatches);
                dispatchTasks.Add(batch.DispatchAsync());
            }
        }
    }

    private void EvaluateSingleOpenBatches(
        Batch batch,
        List<Task> dispatchTasks)
    {
        var now = Stopwatch.GetTimestamp();
        var maxBatchAgeUs = _options.MaxBatchWaitTimeUs;
        var batchSettleTimeUs = _options.BatchSettleTimeUs;

        var shouldDispatch =
            batch.Touch()
            && TicksToUs(now - batch.ModifiedTimestamp) >= batchSettleTimeUs;

        if (!shouldDispatch && maxBatchAgeUs != 0)
        {
            shouldDispatch = TicksToUs(now - batch.CreatedTimestamp) > maxBatchAgeUs;
        }

        if (shouldDispatch)
        {
            lock (_enqueuedBatches)
            {
                _enqueuedBatches.Remove(batch);
            }

            Interlocked.Decrement(ref _openBatches);
            dispatchTasks.Add(batch.DispatchAsync());
        }
    }

    private void Send(BatchDispatchEventType type)
    {
        var sessions = _sessions;
        var eventAgs = new BatchDispatchEventArgs(type);

        foreach (var session in sessions)
        {
            session.OnNext(eventAgs);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long TicksToUs(long ticks)
        => ticks * 1_000_000 / Stopwatch.Frequency;

    public void Dispose()
    {
        CancellationTokenSource? coordinatorCts;

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            coordinatorCts = _coordinatorCts;
        }

        coordinatorCts?.Cancel();
        coordinatorCts?.Dispose();
        _signal.Set();
    }
}
