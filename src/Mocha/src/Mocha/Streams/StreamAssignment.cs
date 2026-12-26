using System.Threading.Channels;

namespace Mocha;

/// <summary>
/// The time during which this process owns a partition. A partition that comes back gets a new
/// assignment, so nothing that belongs to an earlier one has an effect.
/// </summary>
/// <remarks>
/// The thread that reads the stream adds records and ends the assignment. The first record of the buffer
/// is run, or its dead-letter copy written, by one task at a time, and leaves the buffer only when it is
/// finished. Other threads read <see cref="GetStatus"/>.
/// </remarks>
internal sealed class StreamAssignment<TRecord>
{
    private static readonly TimeSpan s_firstPause = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan s_longestPause = TimeSpan.FromSeconds(30);

    private readonly Lock _lock = new();
    private readonly Queue<(long Offset, TRecord Record, int Size, long? Timestamp)> _records = [];
    private readonly ChannelWriter<StreamAssignment<TRecord>> _ready;
    private readonly CancellationTokenSource _abort = new();
    private readonly CancellationTokenSource _stop = new();
    private RunState _state;
    private long _bufferedBytes;
    private bool _isStopping;
    private bool _isClosed;
    private long? _finished;
    private TaskCompletionSource? _stopped;
    private long? _blockedSince;

    // Whether the dead-letter copy of the first record is still to be written, so that it must not run.
    private bool _isCopyPending;
    private Exception? _copyFailure;

    // The number of the current pause, so that the end of an earlier one has no effect.
    private int _pause;

    private long _startOffset;
    private long _nextOffset;
    private long _reachedEnd;
    private long _end = -1;
    private long _unreadSince;
    private long _endUnknownSince;
    private volatile bool _isPaused;
    private volatile bool _isStalled;
    private volatile bool _isHeldByEarlierHandler;
    private volatile Exception? _lookupFailure;
    private volatile Exception? _readFailure;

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
    /// The offset that the first lookup returned.
    /// </summary>
    public long StartOffset => Volatile.Read(ref _startOffset);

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
    /// partition is read again.
    /// </summary>
    public Exception? ReadFailure
    {
        get => _readFailure;
        set => _readFailure = value;
    }

    /// <summary>
    /// The length of the last pause before the partition was read again. Used by the reading thread.
    /// </summary>
    public TimeSpan ReadPause { get; set; }

    /// <summary>
    /// Whether a handler of an earlier assignment of the partition has not ended in time, so that no
    /// record of this one runs.
    /// </summary>
    public bool IsHeldByEarlierHandler
    {
        get => _isHeldByEarlierHandler;
        set => _isHeldByEarlierHandler = value;
    }

    /// <summary>
    /// Why the last lookup of the start offset failed, or <c>null</c>.
    /// </summary>
    public Exception? LookupFailure
    {
        get => _lookupFailure;
        set => _lookupFailure = value;
    }

    /// <summary>
    /// Whether the partition stands still, because the stored position is beyond its end.
    /// </summary>
    public bool IsStalled
    {
        get => _isStalled;
        set => _isStalled = value;
    }

    /// <summary>
    /// Whether the client was told to stop reading the partition.
    /// </summary>
    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            _isPaused = value;
            ForgetUnread();
        }
    }

    /// <summary>
    /// The offset that the next record that is added must have at least.
    /// </summary>
    public long NextOffset
    {
        get => Volatile.Read(ref _nextOffset);
        set => Volatile.Write(ref _nextOffset, value);
    }

    // Up to where the client has delivered everything, which can be beyond the last record.
    private long ReadOffset => Math.Max(Math.Max(NextOffset, StartOffset), Volatile.Read(ref _reachedEnd));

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
    /// The timestamp of the clock since which the partition is blocked, or <c>null</c> when it is not.
    /// </summary>
    public long? BlockedSince
    {
        get
        {
            lock (_lock)
            {
                return _blockedSince;
            }
        }
    }

    /// <summary>
    /// The exception that blocks the partition.
    /// </summary>
    public Exception? Failure { get; private set; }

    /// <summary>
    /// Appends a record and returns the size of the records in the buffer.
    /// </summary>
    public long Add(long offset, TRecord record, int size, long? timestamp)
    {
        ForgetUnread();

        lock (_lock)
        {
            _records.Enqueue((offset, record, size, timestamp));
            _bufferedBytes += size;
            Schedule(RunState.Idle);

            return _bufferedBytes;
        }
    }

    /// <summary>
    /// Notes that the client has delivered every record before the offset.
    /// </summary>
    public void ReachEnd(long offset)
    {
        Volatile.Write(ref _reachedEnd, offset);
        ForgetUnread();
    }

    /// <summary>
    /// Notes that the end of the partition is asked for.
    /// </summary>
    /// <param name="now">The timestamp of the clock.</param>
    public void BeginEndLookup(long now) => Interlocked.CompareExchange(ref _endUnknownSince, now, 0);

    /// <summary>
    /// Notes the end of the partition. Records before it that the client has not delivered count from
    /// now as unread, unless they did before.
    /// </summary>
    /// <param name="end">The offset that the next record of the partition gets.</param>
    /// <param name="now">The timestamp of the clock.</param>
    public void CompleteEndLookup(long end, long now)
    {
        Volatile.Write(ref _end, end);
        Volatile.Write(ref _endUnknownSince, 0);

        if (IsConfirmed && end > ReadOffset)
        {
            Interlocked.CompareExchange(ref _unreadSince, now, 0);
        }
        else
        {
            ForgetUnread();
        }
    }

    /// <summary>
    /// What health reports and metrics need to know, as it is at one moment.
    /// </summary>
    public StreamPartitionStatus GetStatus()
    {
        lock (_lock)
        {
            var hasRecord = _records.TryPeek(out var first);
            var end = Volatile.Read(ref _end);
            var unreadSince = Volatile.Read(ref _unreadSince);
            var endUnknownSince = Volatile.Read(ref _endUnknownSince);

            return new StreamPartitionStatus
            {
                Position = !IsConfirmed || IsStalled ? null : hasRecord ? first.Offset : ReadOffset,
                Offset = hasRecord ? first.Offset : ReadOffset,
                Timestamp = hasRecord ? first.Timestamp : null,
                End = end < 0 ? null : end,
                IsPaused = IsPaused,
                IsStalled = IsStalled,
                IsHeldByEarlierHandler = IsHeldByEarlierHandler,
                LookupFailure = LookupFailure,
                ReadFailure = ReadFailure,
                CopyFailure = _copyFailure,
                Failure = Failure,
                BlockedSince = _blockedSince,
                UnreadSince = unreadSince == 0 ? null : unreadSince,
                EndUnknownSince = endUnknownSince == 0 ? null : endUnknownSince
            };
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
        Volatile.Write(ref _startOffset, offset);

        lock (_lock)
        {
            if (discard)
            {
                Clear();
                NextOffset = 0;
                Volatile.Write(ref _reachedEnd, 0);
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
            (offset, record, _, _) = _records.Peek();
            cancellationToken = _abort.Token;
            return true;
        }
    }

    /// <summary>
    /// Finishes the record that runs, or whose copy is written, unless the assignment has ended.
    /// </summary>
    public void Succeed()
    {
        lock (_lock)
        {
            if (!_isClosed)
            {
                var (offset, _, size, _) = _records.Dequeue();
                _bufferedBytes -= size;
                _finished = offset + 1;
                Failures = 0;
                _blockedSince = null;
                Failure = null;
                _isCopyPending = false;
                _copyFailure = null;
            }

            _state = RunState.Idle;
            Schedule(RunState.Idle);
            SignalStopped();
        }
    }

    /// <summary>
    /// Keeps the record that runs in the buffer, and either pauses it before it can run again or keeps it
    /// running until its dead-letter copy is written.
    /// </summary>
    /// <param name="exception">Why the record failed.</param>
    /// <param name="now">The timestamp of the clock.</param>
    /// <param name="decide">
    /// Decides, from the offset of the record, what happens to it. Called only when the assignment does
    /// not stop, so that no dead letter is counted that is never written.
    /// </param>
    /// <returns><c>null</c> when the assignment stops.</returns>
    public StreamFailure<TRecord>? Fail(Exception exception, long now, Func<long, StreamFailureAction> decide)
    {
        lock (_lock)
        {
            if (_isStopping)
            {
                _state = RunState.Idle;
                SignalStopped();
                return null;
            }

            var offset = _records.Peek().Offset;
            var action = decide(offset);

            Failure = exception;
            _blockedSince ??= now;

            if (action == StreamFailureAction.Block)
            {
                return new StreamFailure<TRecord>(action, offset, Pause(), default);
            }

            _isCopyPending = true;
            Failures = 0;

            return new StreamFailure<TRecord>(action, offset, default, TakeCopy());
        }
    }

    /// <summary>
    /// Pauses before the copy that could not be written is tried again. Returns <c>null</c> when the
    /// assignment stops.
    /// </summary>
    public StreamPause? FailCopy(Exception exception)
    {
        lock (_lock)
        {
            if (_isStopping)
            {
                _state = RunState.Idle;
                SignalStopped();
                return null;
            }

            _copyFailure = exception;

            return Pause();
        }
    }

    /// <summary>
    /// Ends a pause, unless the assignment stops or another pause has started since. Schedules the blocked
    /// record again, or returns the copy that is to be written.
    /// </summary>
    /// <param name="pause">The number of the pause that ends.</param>
    public StreamCopy<TRecord>? Retry(int pause)
    {
        lock (_lock)
        {
            if (_state != RunState.Waiting || pause != _pause)
            {
                return null;
            }

            if (_isCopyPending)
            {
                return TakeCopy();
            }

            Schedule(RunState.Waiting);

            return null;
        }
    }

    /// <summary>
    /// Returns the copy of the blocked record when an operator releases it. A record that runs is not
    /// affected.
    /// </summary>
    /// <param name="isReleased">Whether the record at an offset is released.</param>
    public StreamCopy<TRecord>? TryRelease(Func<long, bool> isReleased)
    {
        lock (_lock)
        {
            if (_state is not (RunState.Waiting or RunState.Queued)
                || _isCopyPending
                || Failure is null
                || !isReleased(_records.Peek().Offset))
            {
                return null;
            }

            _isCopyPending = true;
            Failures = 0;

            return TakeCopy();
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

    private void ForgetUnread() => Volatile.Write(ref _unreadSince, 0);

    private StreamPause Pause()
    {
        _state = RunState.Waiting;

        var pause = s_firstPause * Math.Pow(2, Math.Min(Failures++, 10));

        return new StreamPause(pause < s_longestPause ? pause : s_longestPause, ++_pause);
    }

    private StreamCopy<TRecord> TakeCopy()
    {
        _state = RunState.Running;
        var (offset, record, _, _) = _records.Peek();

        return new StreamCopy<TRecord>(offset, record, Failure!, _abort.Token);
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
