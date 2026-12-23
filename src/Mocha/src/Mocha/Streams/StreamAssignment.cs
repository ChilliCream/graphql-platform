using System.Threading.Channels;

namespace Mocha;

/// <summary>
/// The time during which this process owns a partition. A partition that comes back gets a new
/// assignment, so nothing that belongs to an earlier one has an effect.
/// </summary>
/// <remarks>
/// The thread that reads the stream adds records and ends the assignment. One runner at a time runs the
/// first record of the buffer, which leaves the buffer only when it is finished.
/// </remarks>
internal sealed class StreamAssignment<TRecord>
{
    private static readonly TimeSpan s_firstPause = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan s_longestPause = TimeSpan.FromSeconds(30);

    private readonly Lock _lock = new();
    private readonly Queue<(long Offset, TRecord Record, int Size)> _records = [];
    private readonly ChannelWriter<StreamAssignment<TRecord>> _ready;
    private readonly CancellationTokenSource _abort = new();
    private readonly CancellationTokenSource _stop = new();
    private RunState _state;
    private long _bufferedBytes;
    private bool _isStopping;
    private bool _isClosed;
    private long? _finished;
    private TaskCompletionSource? _stopped;

    public StreamAssignment(int partition, ChannelWriter<StreamAssignment<TRecord>> ready)
    {
        Partition = partition;
        _ready = ready;
        Stopping = _stop.Token;
    }

    public int Partition { get; }

    /// <summary>
    /// Cancelled when no further record of the assignment is started.
    /// </summary>
    public CancellationToken Stopping { get; }

    /// <summary>
    /// The lookup of the offset to start to read from, or <c>null</c> when none is pending. A lookup that
    /// returns <c>null</c> leaves the partition where it is. Used by the reading thread.
    /// </summary>
    public Task<long?>? Start { get; set; }

    /// <summary>
    /// Whether the first lookup has ended. The records that are read before are held until then.
    /// </summary>
    public bool IsConfirmed { get; private set; }

    /// <summary>
    /// The offset that the first lookup returned. Used by the reading thread.
    /// </summary>
    public long StartOffset { get; private set; }

    /// <summary>
    /// Whether the client does not read the partition by itself and has to be assigned with an offset.
    /// </summary>
    public bool MustStart { get; set; }

    /// <summary>
    /// Whether the client is known to read the partition: it delivered a record or the end of the
    /// partition, or was assigned with an offset. Used by the reading thread.
    /// </summary>
    public bool IsClientReading { get; set; }

    /// <summary>
    /// The pause before the partition is read again from the first offset that was not read, or
    /// <c>null</c> when nothing is to be read again. Used by the reading thread.
    /// </summary>
    public Task? Rewind { get; set; }

    /// <summary>
    /// Why data of the partition could not be read, or <c>null</c> once a record or the end of the
    /// partition is read again. Used by the reading thread.
    /// </summary>
    public Exception? ReadFailure { get; set; }

    /// <summary>
    /// The length of the last pause before the partition was read again. Used by the reading thread.
    /// </summary>
    public TimeSpan ReadPause { get; set; }

    /// <summary>
    /// Whether a handler of an earlier assignment of the partition has not ended in time, so that no
    /// record of this one runs.
    /// </summary>
    public bool IsHeldByEarlierHandler { get; set; }

    /// <summary>
    /// Why the last lookup of the start offset failed, or <c>null</c>.
    /// </summary>
    public Exception? LookupFailure { get; set; }

    /// <summary>
    /// Whether the partition stands still, because the stored position is beyond its end. Used by the
    /// reading thread.
    /// </summary>
    public bool IsStalled => MustStart && Start is null;

    /// <summary>
    /// Whether the client was told to stop reading the partition. Used by the reading thread.
    /// </summary>
    public bool IsPaused { get; set; }

    /// <summary>
    /// The offset that the next record that is added must have at least. Used by the reading thread.
    /// </summary>
    public long NextOffset { get; set; }

    /// <summary>
    /// The offset that the group has stored. Used by the reading thread.
    /// </summary>
    public long? Committed { get; set; }

    /// <summary>
    /// The offset after the last finished record, or <c>null</c> when no record is finished.
    /// </summary>
    public long? Finished
    {
        get
        {
            lock (_lock)
            {
                return _finished;
            }
        }
    }

    /// <summary>
    /// The size of the records in the buffer.
    /// </summary>
    public long BufferedBytes
    {
        get
        {
            lock (_lock)
            {
                return _bufferedBytes;
            }
        }
    }

    /// <summary>
    /// The number of times the first record of the buffer has failed.
    /// </summary>
    public int Failures { get; private set; }

    /// <summary>
    /// The time since which the partition is blocked, or <c>null</c> when it is not.
    /// </summary>
    public DateTimeOffset? BlockedSince { get; private set; }

    /// <summary>
    /// The exception that blocks the partition.
    /// </summary>
    public Exception? Failure { get; private set; }

    /// <summary>
    /// Appends a record and returns the size of the records in the buffer.
    /// </summary>
    public long Add(long offset, TRecord record, int size)
    {
        lock (_lock)
        {
            _records.Enqueue((offset, record, size));
            _bufferedBytes += size;
            Schedule(RunState.Idle);

            return _bufferedBytes;
        }
    }

    /// <summary>
    /// Ends the first lookup, after which the buffered records run.
    /// </summary>
    /// <param name="offset">The offset that the lookup returned.</param>
    /// <param name="discard">
    /// Whether the buffered records are dropped, because they are read again from the offset.
    /// </param>
    public void Confirm(long offset, bool discard)
    {
        StartOffset = offset;

        lock (_lock)
        {
            if (discard)
            {
                Clear();
                NextOffset = 0;
            }

            IsConfirmed = true;
            Schedule(RunState.Idle);
        }
    }

    /// <summary>
    /// Takes the first record of the buffer to run it. The record stays in the buffer.
    /// </summary>
    public bool TryBeginRun(out long offset, out TRecord record, out CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_state != RunState.Queued)
            {
                offset = 0;
                record = default!;
                cancellationToken = default;
                return false;
            }

            _state = RunState.Running;
            (offset, record, _) = _records.Peek();
            cancellationToken = _abort.Token;
            return true;
        }
    }

    /// <summary>
    /// Finishes the record that runs, unless the assignment has ended.
    /// </summary>
    public void Succeed()
    {
        lock (_lock)
        {
            if (!_isClosed)
            {
                var (offset, _, size) = _records.Dequeue();
                _bufferedBytes -= size;
                _finished = offset + 1;
                Failures = 0;
                BlockedSince = null;
                Failure = null;
            }

            _state = RunState.Idle;
            Schedule(RunState.Idle);
            SignalStopped();
        }
    }

    /// <summary>
    /// Keeps the record that runs in the buffer. Returns the pause before it can run again, or
    /// <c>null</c> when the assignment stops.
    /// </summary>
    public TimeSpan? Fail(Exception exception, DateTimeOffset now)
    {
        lock (_lock)
        {
            if (_isStopping)
            {
                _state = RunState.Idle;
                SignalStopped();
                return null;
            }

            _state = RunState.Waiting;
            Failure = exception;
            BlockedSince ??= now;

            var pause = s_firstPause * Math.Pow(2, Math.Min(Failures++, 10));

            return pause < s_longestPause ? pause : s_longestPause;
        }
    }

    /// <summary>
    /// Schedules the blocked record again, unless the assignment stops.
    /// </summary>
    public void Retry()
    {
        lock (_lock)
        {
            Schedule(RunState.Waiting);
        }
    }

    /// <summary>
    /// Starts no further record. A record that runs can still be finished.
    /// </summary>
    public void Stop()
    {
        lock (_lock)
        {
            _isStopping = true;

            if (_state != RunState.Running)
            {
                _state = RunState.Idle;
            }
        }

        // The callbacks of the waits must not run on the reading thread.
        _ = _stop.CancelAsync();
    }

    /// <summary>
    /// Ends the assignment. No record is finished afterwards, and the handler that runs is cancelled.
    /// </summary>
    public void Close()
    {
        // Stopped before the buffer is cleared, so that no runner takes from an empty buffer.
        Stop();

        // Closed before the cancellation, so that a handler that returns because it was cancelled does not
        // finish its record.
        lock (_lock)
        {
            _isClosed = true;
            Clear();
        }

        _ = _abort.CancelAsync();
    }

    /// <summary>
    /// Completes when no record runs. Only for an assignment that was stopped.
    /// </summary>
    public Task WhenStopped()
    {
        lock (_lock)
        {
            return _state == RunState.Running
                ? (_stopped ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task
                : Task.CompletedTask;
        }
    }

    private void Clear()
    {
        _records.Clear();
        _bufferedBytes = 0;
    }

    private void Schedule(RunState from)
    {
        if (_state == from && IsConfirmed && !_isStopping && _records.Count > 0)
        {
            _state = RunState.Queued;
            _ready.TryWrite(this);
        }
    }

    private void SignalStopped()
    {
        if (_state != RunState.Running)
        {
            _stopped?.TrySetResult();
        }
    }

    private enum RunState
    {
        Idle,
        Queued,
        Running,
        Waiting
    }
}
