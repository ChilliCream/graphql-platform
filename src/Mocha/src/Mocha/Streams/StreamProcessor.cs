using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Mocha;

/// <summary>
/// Runs the records of the partitions that one stream endpoint owns: the records of a partition in
/// offset order, one record or one batch at a time, the partitions at the same time, and the stored
/// position never past an unfinished record.
/// </summary>
/// <remarks>
/// Every method is called by the one thread that reads the stream, except <see cref="CheckHealth"/> and
/// <see cref="GetPartitions"/>. The handlers run on the thread pool.
/// </remarks>
internal sealed partial class StreamProcessor<TRecord> : IObservedStream
{
    /// <summary>
    /// The size of the records that are buffered, split evenly between the owned partitions.
    /// </summary>
    public const long DefaultBufferSize = 64 * 1024 * 1024;

    private static readonly TimeSpan s_commitInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan s_handlerTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan s_finalCommitTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan s_finalCommitPause = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan s_firstRetryPause = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan s_longestRetryPause = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan s_endLookupInterval = TimeSpan.FromSeconds(15);

    private readonly StreamEndpoint<TRecord> _endpoint;
    private readonly IStreamSource _source;
    private readonly Func<TRecord, StreamBatch?, CancellationToken, ValueTask<bool>> _execute;
    private readonly Func<TRecord, Exception, CancellationToken, Task> _deadLetter;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly StreamBrake _brake = new();
    private readonly StreamReleases _releases;
    private readonly long _bufferSize;
    // Changed by the reading thread only, and read by others.
    private readonly ConcurrentDictionary<int, StreamAssignment<TRecord>> _assignments = [];

    // The assignments that wait for a lookup, a pause before they are read again, or room in the buffer.
    private readonly List<StreamAssignment<TRecord>> _pending = [];

    // The records of ended assignments that still run, by partition.
    private readonly Dictionary<int, Task> _retired = [];
    private readonly Channel<StreamAssignment<TRecord>> _ready =
        Channel.CreateUnbounded<StreamAssignment<TRecord>>();
    private Task _commit = Task.CompletedTask;
    private List<(StreamAssignment<TRecord> Assignment, long Offset)>? _committing;
    private long _committedAt;
    private Task _endLookups = Task.CompletedTask;
    private long _endsLookedUpAt;
    private long _stoppedAt;

    // Read by the health check. A time of 0 stands for no time.
    private long _polledAt;
    private long _uncommittedSince;
    private volatile Exception? _commitFailure;
    // The part of the buffer that one partition can fill.
    private long _share;
    private bool _isStopping;

    /// <summary>
    /// Creates the processor and starts its runners.
    /// </summary>
    /// <param name="endpoint">The endpoint whose records are run.</param>
    /// <param name="source">The client of the transport.</param>
    /// <param name="execute">
    /// Runs a record, on its own or as part of a batch, and returns whether a handler has handled
    /// it. A record that is passed over or discarded returns <c>false</c>.
    /// </param>
    /// <param name="deadLetter">
    /// Writes the dead-letter copy of a record that failed. It starts no write once the token is
    /// cancelled.
    /// </param>
    /// <param name="timeProvider">The clock of all pauses and times.</param>
    /// <param name="logger">A logger that does not throw.</param>
    /// <param name="bufferSize">The size of the records that are buffered.</param>
    public StreamProcessor(
        StreamEndpoint<TRecord> endpoint,
        IStreamSource source,
        Func<TRecord, StreamBatch?, CancellationToken, ValueTask<bool>> execute,
        Func<TRecord, Exception, CancellationToken, Task> deadLetter,
        TimeProvider timeProvider,
        ILogger logger,
        long bufferSize = DefaultBufferSize)
    {
        _endpoint = endpoint;
        _source = source;
        _execute = execute;
        _deadLetter = deadLetter;
        _timeProvider = timeProvider;
        _logger = logger;
        _bufferSize = bufferSize;
        _committedAt = timeProvider.GetTimestamp();
        _endsLookedUpAt = _committedAt;
        _polledAt = _committedAt;
        _releases = new StreamReleases(endpoint, logger, ReleaseBlocked);
        StreamMetrics.Add(this);

        // The runners live as long as the endpoint, so they take nothing from the caller of the start.
        using (ExecutionContext.SuppressFlow())
        {
            for (var i = 0; i < endpoint.MaxConcurrency; i++)
            {
                _ = Task.Run(RunAsync);
            }
        }
    }

    /// <summary>
    /// The number of commits in a row that failed.
    /// </summary>
    public int CommitFailures { get; private set; }

    /// <summary>
    /// Whether a partition waits for the reading thread, which then has to call <see cref="Tick"/> soon.
    /// </summary>
    public bool HasPending => _pending.Count > 0;

    /// <summary>
    /// The longest that <see cref="Stop"/> and <see cref="Complete"/> wait for running records and for
    /// the last commit.
    /// </summary>
    public TimeSpan StopTimeout => s_handlerTimeout + s_finalCommitTimeout;

    /// <summary>
    /// Whether a record still runs that <see cref="Stop"/> gives time to end, which is 20 seconds.
    /// </summary>
    public bool IsDraining
        => _assignments.Values.Any(static a => !a.WhenStopped().IsCompleted)
            && _timeProvider.GetElapsedTime(_stoppedAt) < s_handlerTimeout;

    /// <summary>
    /// Whether a partition is owned.
    /// </summary>
    public bool HasAssignments => !_assignments.IsEmpty;

    /// <summary>
    /// The assignment of a partition, or <c>null</c> when the partition is not owned.
    /// </summary>
    public StreamAssignment<TRecord>? GetAssignment(int partition)
        => _assignments.GetValueOrDefault(partition);

    StreamEndpoint IObservedStream.Endpoint => _endpoint;

    TimeProvider IObservedStream.TimeProvider => _timeProvider;

    /// <summary>
    /// The owned partitions and their state.
    /// </summary>
    public IEnumerable<(int Partition, StreamPartitionStatus Status)> GetPartitions()
    {
        foreach (var (partition, assignment) in _assignments)
        {
            yield return (partition, assignment.GetStatus());
        }
    }

    /// <summary>
    /// Takes ownership of a partition. Its records run once the start offset is known.
    /// </summary>
    /// <param name="partition">The partition.</param>
    /// <param name="isNew">
    /// Whether the partition was added to the stream while the process runs. Such a partition is read from
    /// its first record.
    /// </param>
    public void Assign(int partition, bool isNew)
    {
        if (_isStopping)
        {
            return;
        }

        if (_assignments.TryRemove(partition, out var replaced))
        {
            Close(replaced);
        }

        var assignment = new StreamAssignment<TRecord>(partition, _ready.Writer, _timeProvider);
        var previous = _retired.GetValueOrDefault(partition, Task.CompletedTask);
        var startFrom = isNew ? StreamPosition.Earliest : _endpoint.StartFrom!;
        var cancellationToken = assignment.Stopping;

        long? resolved = null;

        assignment.Start = Task.Run(
            () => LookUpAsync(
                assignment,
                async token =>
                {
                    // Records of a partition run one after another, also across assignments.
                    await WaitForEarlierHandlerAsync(assignment, previous, token).ConfigureAwait(false);

                    if (await _source.GetCommittedAsync(partition, token).ConfigureAwait(false) is { } committed)
                    {
                        return committed;
                    }

                    // Resolved once, so that a commit that is tried again does not move 'Latest' on.
                    resolved ??= await _source
                        .ResolveStartAsync(partition, startFrom, token)
                        .ConfigureAwait(false);

                    // A partition that is not owned anymore must not get a position from here.
                    token.ThrowIfCancellationRequested();

                    // Stored before the first record runs, or a restart would resolve the start again.
                    await _source
                        .CommitAsync([new StreamCommit(partition, resolved.Value)], token)
                        .ConfigureAwait(false);

                    // Without a stored position the client does not read by itself.
                    assignment.MustStart = true;

                    return resolved;
                },
                cancellationToken),
            CancellationToken.None);

        _assignments[partition] = assignment;
        UpdateShare();
        _pending.Add(assignment);
    }

    /// <summary>
    /// Buffers a record that was read. A record of a partition that is read again from an earlier offset,
    /// or not at all, is dropped.
    /// </summary>
    /// <param name="partition">The partition.</param>
    /// <param name="offset">The offset of the record.</param>
    /// <param name="record">The record.</param>
    /// <param name="size">The memory that the record takes, in bytes.</param>
    /// <param name="timestamp">
    /// The timestamp of the record as Unix milliseconds, or <c>null</c> when it has none.
    /// </param>
    public void Receive(int partition, long offset, TRecord record, int size, long? timestamp)
    {
        if (!_assignments.TryGetValue(partition, out var assignment))
        {
            return;
        }

        assignment.IsClientReading = true;

        if (!IsReading(assignment) || offset < assignment.NextOffset)
        {
            return;
        }

        assignment.NextOffset = offset + 1;
        ClearReadFailure(assignment);
        var consumer = _endpoint.PlanBatch(record);

        if (assignment.Add(offset, record, size, timestamp, consumer) >= _share
            && !assignment.IsPaused
            && !_isStopping)
        {
            Pause(assignment);
            Watch(assignment);
        }
    }

    /// <summary>
    /// Handles the end of a partition, up to which the client has delivered every record.
    /// </summary>
    /// <param name="partition">The partition.</param>
    /// <param name="offset">The offset of the end.</param>
    public void ReportEnd(int partition, long offset)
    {
        if (!_assignments.TryGetValue(partition, out var assignment))
        {
            return;
        }

        assignment.IsClientReading = true;

        // An end that was queued behind an error says nothing about the next read.
        if (IsReading(assignment))
        {
            ClearReadFailure(assignment);
            assignment.ReachEnd(offset);
        }
    }

    /// <summary>
    /// Handles a partition that the client does not read, because it has no offset for it: it found no
    /// stored position, or the partition does not hold the offset.
    /// </summary>
    public void ReportNoPosition(int partition)
    {
        if (!_assignments.TryGetValue(partition, out var assignment) || _isStopping)
        {
            return;
        }

        if (!assignment.IsConfirmed)
        {
            assignment.MustStart = true;
        }
        else if (assignment is { Start: null, IsStalled: false })
        {
            var offset = Math.Max(assignment.NextOffset, assignment.StartOffset);
            Restart(assignment, LookUpRestart(assignment, offset));
        }
    }

    /// <summary>
    /// Handles an error of the client that names no offset. Every partition that the client is not
    /// known to read is assigned again with an offset.
    /// </summary>
    public void ReportErrorWithoutOffset()
    {
        foreach (var (partition, assignment) in _assignments)
        {
            if (!assignment.IsClientReading)
            {
                ReportNoPosition(partition);
            }
        }
    }

    /// <summary>
    /// Handles data that the client cannot read. Nothing after it runs, and the partition is read again
    /// from the first record that was not read, after a pause.
    /// </summary>
    public void ReportUnreadable(int partition, Exception exception)
    {
        if (!_assignments.TryGetValue(partition, out var assignment)
            || !IsReading(assignment)
            || _isStopping)
        {
            return;
        }

        var pause = assignment.ReadPause == TimeSpan.Zero ? s_firstRetryPause : Lengthen(assignment.ReadPause);
        assignment.ReadPause = pause;
        assignment.ReadFailure = exception;
        assignment.Rewind = Task.Delay(pause, _timeProvider, assignment.Stopping);

        if (!assignment.IsPaused)
        {
            Pause(assignment);
        }

        Watch(assignment);
        _logger.DataUnreadable(exception, _endpoint.StreamName, partition, _endpoint.Group, pause);
    }

    /// <summary>
    /// Starts and resumes the partitions that are ready for it, and commits when it is due.
    /// </summary>
    public void Tick()
    {
        Volatile.Write(ref _polledAt, _timeProvider.GetTimestamp());

        for (var i = _pending.Count - 1; i >= 0; i--)
        {
            if (!TryProceed(_pending[i]))
            {
                continue;
            }

            _pending.RemoveAt(i);
        }

        CommitWhenDue();
        LookUpEndsWhenDue();
    }

    /// <summary>
    /// Gives up partitions: starts no further record, waits for the running ones for up to 20 seconds,
    /// cancels the rest and commits the finished positions.
    /// </summary>
    /// <param name="partitions">The partitions to give up.</param>
    /// <param name="cancellationToken">Ends the wait for the running records early.</param>
    public void Revoke(IReadOnlyList<int> partitions, CancellationToken cancellationToken)
    {
        var revoked = Remove(partitions);

        if (revoked.Count == 0)
        {
            return;
        }

        using (var deadline = new CancellationTokenSource(s_handlerTimeout, _timeProvider))
        using (var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancellationToken))
        {
            try
            {
                Task.WhenAll(revoked.Select(static a => a.WhenStopped())).Wait(linked.Token);
            }
            catch (OperationCanceledException)
            {
                _logger.HandlersCancelled(_endpoint.StreamName, _endpoint.Group);
            }
        }

        foreach (var assignment in revoked)
        {
            Close(assignment);
        }

        CommitFinished(revoked);
    }

    /// <summary>
    /// Drops partitions that another member owns already: cancels their handlers and commits nothing.
    /// </summary>
    public void Lose(IReadOnlyList<int> partitions)
    {
        foreach (var assignment in Remove(partitions))
        {
            Close(assignment);
        }
    }

    /// <summary>
    /// Drops all partitions, because the client cannot be used anymore.
    /// </summary>
    public void LoseAll() => Lose([.. _assignments.Keys]);

    /// <summary>
    /// Starts no further record on any partition. The caller keeps calling <see cref="Tick"/> while
    /// <see cref="IsDraining"/> and until it gives up, and then calls <see cref="Complete"/>.
    /// </summary>
    public void Stop()
    {
        _isStopping = true;
        _stoppedAt = _timeProvider.GetTimestamp();
        _pending.Clear();

        foreach (var assignment in _assignments.Values)
        {
            assignment.Stop();

            if (!assignment.IsPaused)
            {
                Pause(assignment);
            }
        }
    }

    /// <summary>
    /// Cancels the running handlers, commits the finished positions and ends the runners.
    /// </summary>
    public void Complete()
    {
        var assignments = Remove([.. _assignments.Keys]);

        foreach (var assignment in assignments)
        {
            Close(assignment);
        }

        CommitFinished(assignments);
        _ready.Writer.TryComplete();
        _releases.Dispose();
        StreamMetrics.Remove(this);
    }

    private List<StreamAssignment<TRecord>> Remove(IReadOnlyList<int> partitions)
    {
        var removed = new List<StreamAssignment<TRecord>>(partitions.Count);

        // All stop before any is waited for.
        foreach (var partition in partitions)
        {
            if (_assignments.TryRemove(partition, out var assignment))
            {
                assignment.Stop();
                _pending.Remove(assignment);
                removed.Add(assignment);
            }
        }

        UpdateShare();

        return removed;
    }

    private void Close(StreamAssignment<TRecord> assignment)
    {
        assignment.Close();

        // The client keeps a partition paused after it is given up, also when it gets it again.
        if (assignment.IsPaused)
        {
            _source.Resume(assignment.Partition);
        }

        // A record of an assignment before this one can still run, also when this one never ran a record.
        var stopped = assignment.WhenStopped();
        _retired[assignment.Partition] =
            _retired.TryGetValue(assignment.Partition, out var earlier) && !earlier.IsCompleted
                ? Task.WhenAll(earlier, stopped)
                : stopped;
    }

    private void UpdateShare()
    {
        _share = _bufferSize / Math.Max(1, _assignments.Count);

        foreach (var assignment in _assignments.Values)
        {
            assignment.SetShare(_share);
        }
    }

    private void Pause(StreamAssignment<TRecord> assignment)
    {
        _source.Pause(assignment.Partition);
        assignment.IsPaused = true;
    }

    private void Watch(StreamAssignment<TRecord> assignment)
    {
        if (!_pending.Contains(assignment))
        {
            _pending.Add(assignment);
        }
    }

    // A call that the client refused is not repeated at once.
    private void TryAgainLater(StreamAssignment<TRecord> assignment)
        => assignment.Rewind = Task.Delay(s_firstRetryPause, _timeProvider, assignment.Stopping);

    private static void ClearReadFailure(StreamAssignment<TRecord> assignment)
    {
        assignment.ReadFailure = null;
        assignment.ReadPause = TimeSpan.Zero;
    }

    // Whether the records that the client delivers for the partition are the next ones.
    private static bool IsReading(StreamAssignment<TRecord> assignment)
        => !assignment.MustStart
            && assignment.Rewind is null
            && (!assignment.IsConfirmed || assignment.Start is null);

    // Assigns the partition again, with the offset that the lookup returns.
    private void Restart(StreamAssignment<TRecord> assignment, Task<long?> start)
    {
        assignment.MustStart = true;
        assignment.Start = start;

        if (!assignment.IsPaused)
        {
            Pause(assignment);
        }

        Watch(assignment);
    }

    private Task<long?> LookUpRestart(StreamAssignment<TRecord> assignment, long offset)
    {
        var cancellationToken = assignment.Stopping;

        return Task.Run(
            () => LookUpAsync(
                assignment,
                token => FindRestartAsync(assignment.Partition, offset, token),
                cancellationToken),
            CancellationToken.None);
    }

    // Returns whether the assignment needs no further attention.
    private bool TryProceed(StreamAssignment<TRecord> assignment)
    {
        if (assignment.Start is { } start)
        {
            if (!start.IsCompletedSuccessfully)
            {
                return false;
            }

            if (start.Result is not { } offset)
            {
                assignment.Start = null;
                assignment.IsStalled = true;
                return true;
            }

            if (!assignment.IsConfirmed)
            {
                // Records that are held are read again when the partition is assigned with the offset.
                assignment.Confirm(offset, discard: assignment.MustStart);
            }

            if (assignment.MustStart)
            {
                // The pause before data is read again also holds when the client is assigned again.
                if (assignment.Rewind is { IsCompletedSuccessfully: false })
                {
                    return false;
                }

                var next = Math.Max(assignment.NextOffset, offset);

                if (!_source.TryStart(assignment.Partition, next))
                {
                    TryAgainLater(assignment);
                    return false;
                }

                assignment.MustStart = false;
                assignment.IsClientReading = true;
                assignment.NextOffset = next;
                assignment.Rewind = null;
            }

            assignment.Start = null;
        }

        if (assignment.Rewind is { } rewind)
        {
            if (!rewind.IsCompletedSuccessfully)
            {
                return false;
            }

            var next = Math.Max(assignment.NextOffset, assignment.StartOffset);

            if (!_source.TrySeek(assignment.Partition, next))
            {
                TryAgainLater(assignment);
                return false;
            }

            assignment.Rewind = null;
        }

        if (assignment.IsPaused)
        {
            if (assignment.BufferedBytes > _share / 2)
            {
                return false;
            }

            _source.Resume(assignment.Partition);
            assignment.IsPaused = false;
        }

        return true;
    }

    private void CommitWhenDue()
    {
        if (!_commit.IsCompleted)
        {
            return;
        }

        ObserveCommit();

        if (_timeProvider.GetElapsedTime(_committedAt) < s_commitInterval)
        {
            return;
        }

        _committedAt = _timeProvider.GetTimestamp();
        _committing = GetUncommitted(_assignments.Values);

        if (_committing is null)
        {
            // Nothing waits to be stored, also when the partitions of a failed commit are gone.
            ClearCommitFailure();
            return;
        }

        if (Volatile.Read(ref _uncommittedSince) == 0)
        {
            Volatile.Write(ref _uncommittedSince, _committedAt);
        }

        _commit = _source.CommitAsync(ToCommits(_committing), CancellationToken.None);
    }

    private void ClearCommitFailure()
    {
        Volatile.Write(ref _uncommittedSince, 0);
        _commitFailure = null;
    }

    private void LookUpEndsWhenDue()
    {
        if (_isStopping
            || !_endLookups.IsCompleted
            || _timeProvider.GetElapsedTime(_endsLookedUpAt) < s_endLookupInterval)
        {
            return;
        }

        _endsLookedUpAt = _timeProvider.GetTimestamp();

        // Not waited for, also not by a stop. Each partition takes its answer on its own.
        _endLookups = Task.WhenAll(_assignments.Values.Select(LookUpEndAsync));
    }

    private async Task LookUpEndAsync(StreamAssignment<TRecord> assignment)
    {
        assignment.BeginEndLookup(_timeProvider.GetTimestamp());

        try
        {
            var end = await _source
                .GetEndAsync(assignment.Partition, assignment.Stopping)
                .ConfigureAwait(false);
            assignment.CompleteEndLookup(end, _timeProvider.GetTimestamp());
        }
        catch (Exception ex)
        {
            // The end stays unknown, which the health check reports after a while.
            _logger.EndUnknown(ex, _endpoint.StreamName, assignment.Partition, _endpoint.Group);
        }
    }

    private void ObserveCommit()
    {
        if (_committing is null || !_commit.IsCompleted)
        {
            return;
        }

        if (_commit.IsCompletedSuccessfully)
        {
            CommitFailures = 0;
            ClearCommitFailure();

            foreach (var (assignment, offset) in _committing)
            {
                assignment.Committed = offset;
            }
        }
        else
        {
            CommitFailures++;
            _commitFailure = _commit.Exception!.GetBaseException();
            _logger.CommitFailed(_commitFailure, _endpoint.StreamName, _endpoint.Group);
        }

        _committing = null;
    }

    private void CommitFinished(IEnumerable<StreamAssignment<TRecord>> assignments)
    {
        ObserveCommit();

        if (GetUncommitted(assignments) is not { } uncommitted)
        {
            return;
        }

        using var deadline = new CancellationTokenSource(s_finalCommitTimeout, _timeProvider);
        var commit = CommitAfterAsync(_commit, ToCommits(uncommitted), deadline.Token);

        if (commit.GetAwaiter().GetResult() is { } failure)
        {
            CommitFailures++;
            _logger.LastCommitFailed(failure, _endpoint.StreamName, _endpoint.Group);
        }
    }

    // Waits for the earlier commit, which has older positions, and repeats a refused one until the
    // deadline, after which another member can own the partitions. Returns why it failed, or null.
    private async Task<Exception?> CommitAfterAsync(
        Task earlier,
        StreamCommit[] commits,
        CancellationToken deadline)
    {
        Exception? refusal = null;

        try
        {
            await earlier
                .WaitAsync(deadline)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

            while (true)
            {
                deadline.ThrowIfCancellationRequested();

                try
                {
                    await _source
                        .CommitAsync(commits, deadline)
                        .WaitAsync(deadline)
                        .ConfigureAwait(false);
                    return null;
                }
                catch (Exception ex) when (!deadline.IsCancellationRequested)
                {
                    refusal = ex;
                }

                await Task
                    .Delay(s_finalCommitPause, _timeProvider, deadline)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            return refusal ?? ex;
        }
    }

    private static List<(StreamAssignment<TRecord>, long)>? GetUncommitted(
        IEnumerable<StreamAssignment<TRecord>> assignments)
    {
        List<(StreamAssignment<TRecord>, long)>? uncommitted = null;

        foreach (var assignment in assignments)
        {
            if (assignment.Finished is { } finished && finished != assignment.Committed)
            {
                (uncommitted ??= []).Add((assignment, finished));
            }
        }

        return uncommitted;
    }

    private static StreamCommit[] ToCommits(List<(StreamAssignment<TRecord> Assignment, long Offset)> positions)
    {
        var commits = new StreamCommit[positions.Count];

        for (var i = 0; i < positions.Count; i++)
        {
            commits[i] = new StreamCommit(positions[i].Assignment.Partition, positions[i].Offset);
        }

        return commits;
    }

    private async Task WaitForEarlierHandlerAsync(
        StreamAssignment<TRecord> assignment,
        Task earlier,
        CancellationToken cancellationToken)
    {
        if (earlier.IsCompleted)
        {
            return;
        }

        try
        {
            await earlier.WaitAsync(s_handlerTimeout, _timeProvider, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Waited for further, because two handlers of a partition must not run at the same time.
            assignment.IsHeldByEarlierHandler = true;
            _logger.EarlierHandlerStillRuns(_endpoint.StreamName, assignment.Partition, _endpoint.Group);

            await earlier.WaitAsync(cancellationToken).ConfigureAwait(false);
            assignment.IsHeldByEarlierHandler = false;
        }
    }

    private async Task<long?> FindRestartAsync(int partition, long offset, CancellationToken cancellationToken)
    {
        var (first, end) = await _source.GetRangeAsync(partition, cancellationToken).ConfigureAwait(false);

        if (offset < first)
        {
            _logger.RecordsDeleted(_endpoint.StreamName, partition, _endpoint.Group, offset, first, first - offset);
            return first;
        }

        if (offset > end)
        {
            _logger.PositionBeyondEnd(_endpoint.StreamName, partition, _endpoint.Group, offset, end);
            return null;
        }

        return offset;
    }

    private async Task<long?> LookUpAsync(
        StreamAssignment<TRecord> assignment,
        Func<CancellationToken, Task<long?>> lookup,
        CancellationToken cancellationToken)
    {
        var pause = s_firstRetryPause;

        while (true)
        {
            try
            {
                var offset = await lookup(cancellationToken).ConfigureAwait(false);
                assignment.LookupFailure = null;

                return offset;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                assignment.LookupFailure = ex;
                _logger.StartPositionUnknown(
                    ex,
                    _endpoint.StreamName,
                    assignment.Partition,
                    _endpoint.Group,
                    pause);
            }

            await Task.Delay(pause, _timeProvider, cancellationToken).ConfigureAwait(false);
            pause = Lengthen(pause);
        }
    }

    private static TimeSpan Lengthen(TimeSpan pause)
        => TimeSpan.FromTicks(Math.Min(pause.Ticks * 2, s_longestRetryPause.Ticks));

    private async Task RunAsync()
    {
        var reader = _ready.Reader;

        while (await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            while (reader.TryRead(out var assignment))
            {
                if (!assignment.TryBeginRun(out var work))
                {
                    continue;
                }

                if (work.Batch is { } batch)
                {
                    await RunBatchAsync(assignment, batch, work.CancellationToken)
                        .ConfigureAwait(false);
                    continue;
                }

                try
                {
                    var handled = await _execute(work.Record, null, work.CancellationToken)
                        .ConfigureAwait(false);
                    ReleaseBrake(handled, work.CancellationToken);
                    assignment.Succeed();
                }
                catch (Exception ex)
                {
                    Fail(assignment, ex);
                }
            }
        }
    }

    // A handler that returns because it was cancelled has not handled its records.
    private void ReleaseBrake(bool handled, CancellationToken cancellationToken)
    {
        if (handled && !cancellationToken.IsCancellationRequested && _brake.Reset())
        {
            _logger.BrakeReleased(_endpoint.StreamName, _endpoint.Group);
        }
    }

    private void Fail(StreamAssignment<TRecord> assignment, Exception exception)
    {
        // Asked before the assignment is locked, because a predicate of a rule is user code.
        var isDeadLettered = _endpoint.IsDeadLettered(exception);
        var engaged = false;

        if (assignment.Fail(
                exception,
                _timeProvider.GetTimestamp(),
                offset => Decide(assignment.Partition, offset, isDeadLettered, out engaged))
            is not { } failure)
        {
            return;
        }

        if (failure.Action == StreamFailureAction.Block)
        {
            _ = RetryLaterAsync(assignment, failure.Pause);
            _logger.PartitionBlocked(
                exception,
                _endpoint.StreamName,
                assignment.Partition,
                _endpoint.Group,
                failure.Offset,
                failure.Pause.Length);
            return;
        }

        if (failure.Action == StreamFailureAction.Release)
        {
            LogReleased(assignment.Partition, failure.Copy);
        }
        else
        {
            _logger.RecordDeadLettered(
                exception,
                _endpoint.StreamName,
                assignment.Partition,
                _endpoint.Group,
                failure.Offset);
        }

        if (engaged)
        {
            _logger.BrakeEngaged(StreamBrake.Limit, _endpoint.StreamName, _endpoint.Group);
        }

        _ = CopyAsync(assignment, failure.Copy);
    }

    // The one place that decides whether a failed record blocks or is copied to the error topic.
    private StreamFailureAction Decide(int partition, long offset, bool isDeadLettered, out bool engaged)
    {
        engaged = false;

        if (_releases.Contains(partition, offset))
        {
            return StreamFailureAction.Release;
        }

        // A rule of the policy is explicit, so the brake does not apply to it.
        if (isDeadLettered)
        {
            return StreamFailureAction.DeadLetter;
        }

        return _endpoint.DeadLettersOnFailure && _brake.TryTake(out engaged)
            ? StreamFailureAction.DeadLetter
            : StreamFailureAction.Block;
    }

    // Called when the released records change, on a thread of the configuration.
    private void ReleaseBlocked()
    {
        foreach (var (partition, assignment) in _assignments)
        {
            if (assignment.TryRelease(offset => _releases.Contains(partition, offset)) is { } copy)
            {
                LogReleased(partition, copy);
                _ = Task.Run(() => CopyAsync(assignment, copy));
            }
        }
    }

    private void LogReleased(int partition, StreamCopy<TRecord> copy)
        => _logger.RecordReleased(
            copy.Failure,
            _endpoint.StreamName,
            partition,
            _endpoint.Group,
            copy.Offset);

    // Takes none of the concurrency, so that an error topic that answers slowly holds up no other partition.
    private async Task CopyAsync(StreamAssignment<TRecord> assignment, StreamCopy<TRecord> copy)
    {
        try
        {
            // The assignment can have ended since the copy was taken.
            copy.CancellationToken.ThrowIfCancellationRequested();

            // The token ends the wait for a write that is on its way, not the write itself.
            await _deadLetter(copy.Record, copy.Failure, copy.CancellationToken)
                .ObserveFailure()
                .WaitAsync(copy.CancellationToken)
                .ConfigureAwait(false);
            StreamMetrics.RecordDeadLettered(_endpoint, assignment.Partition);
            assignment.Succeed();
        }
        catch (Exception ex)
        {
            if (assignment.FailCopy(ex) is { } pause)
            {
                _ = RetryLaterAsync(assignment, pause);
                _logger.CopyFailed(
                    ex,
                    _endpoint.StreamName,
                    assignment.Partition,
                    _endpoint.Group,
                    copy.Offset,
                    pause.Length);
            }
        }
    }

    // The runner does not wait, so a blocked partition takes none of the concurrency.
    private async Task RetryLaterAsync(StreamAssignment<TRecord> assignment, StreamPause pause)
    {
        await Task
            .Delay(pause.Length, _timeProvider, assignment.Stopping)
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        if (assignment.Retry(pause.Number) is { } copy)
        {
            await CopyAsync(assignment, copy).ConfigureAwait(false);
        }
    }
}

internal static partial class StreamProcessorLogs
{
    [LoggerMessage(
        LogLevel.Error,
        "A record of '{Stream}' partition {Partition} failed for the group '{Group}' at offset {Offset}. The "
        + "partition is blocked, and the record runs again in {Pause}.")]
    public static partial void PartitionBlocked(
        this ILogger logger,
        Exception exception,
        string stream,
        int partition,
        string group,
        long offset,
        TimeSpan pause);

    [LoggerMessage(
        LogLevel.Warning,
        "Handlers of '{Stream}' for the group '{Group}' did not end in time and were cancelled. Their records "
        + "run again.")]
    public static partial void HandlersCancelled(this ILogger logger, string stream, string group);

    [LoggerMessage(
        LogLevel.Warning,
        "The positions of the group '{Group}' on '{Stream}' could not be committed. They are "
        + "committed again later.")]
    public static partial void CommitFailed(
        this ILogger logger,
        Exception exception,
        string stream,
        string group);

    [LoggerMessage(
        LogLevel.Error,
        "The last positions of the group '{Group}' on '{Stream}' could not be committed. The "
        + "records after the stored positions run again.")]
    public static partial void LastCommitFailed(
        this ILogger logger,
        Exception exception,
        string stream,
        string group);

    [LoggerMessage(
        LogLevel.Error,
        "Records of '{Stream}' partition {Partition} were deleted before the group '{Group}' read them. "
        + "Reading continues at offset {First} instead of {Offset}, which skips {Count} records.")]
    public static partial void RecordsDeleted(
        this ILogger logger,
        string stream,
        int partition,
        string group,
        long offset,
        long first,
        long count);

    [LoggerMessage(
        LogLevel.Critical,
        "The position of the group '{Group}' on '{Stream}' partition {Partition} is {Offset}, beyond its end "
        + "at {End}. The partition is not read until the position is corrected.")]
    public static partial void PositionBeyondEnd(
        this ILogger logger,
        string stream,
        int partition,
        string group,
        long offset,
        long end);

    [LoggerMessage(
        LogLevel.Error,
        "Data of '{Stream}' partition {Partition} cannot be read for the group '{Group}'. It is read again in "
        + "{Pause}, and nothing after it runs until then.")]
    public static partial void DataUnreadable(
        this ILogger logger,
        Exception exception,
        string stream,
        int partition,
        string group,
        TimeSpan pause);

    [LoggerMessage(
        LogLevel.Error,
        "A handler of an earlier assignment of '{Stream}' partition {Partition} has not ended. No record of "
        + "the partition runs for the group '{Group}' until it does.")]
    public static partial void EarlierHandlerStillRuns(
        this ILogger logger,
        string stream,
        int partition,
        string group);

    [LoggerMessage(
        LogLevel.Error,
        "The start position of '{Stream}' partition {Partition} for the group '{Group}' could not be found. "
        + "It is looked up again in {Pause}.")]
    public static partial void StartPositionUnknown(
        this ILogger logger,
        Exception exception,
        string stream,
        int partition,
        string group,
        TimeSpan pause);

    [LoggerMessage(
        LogLevel.Error,
        "{Limit} records of '{Stream}' were dead-lettered in a row for the group '{Group}'. A record that "
        + "fails now blocks its partition, until a record succeeds.")]
    public static partial void BrakeEngaged(this ILogger logger, int limit, string stream, string group);

    [LoggerMessage(
        LogLevel.Warning,
        "A record of '{Stream}' succeeded for the group '{Group}', so failed records are dead-lettered "
        + "again.")]
    public static partial void BrakeReleased(this ILogger logger, string stream, string group);

    [LoggerMessage(
        LogLevel.Error,
        "The record of '{Stream}' partition {Partition} at offset {Offset} failed for the group "
        + "'{Group}'. It is dead-lettered.")]
    public static partial void RecordDeadLettered(
        this ILogger logger,
        Exception exception,
        string stream,
        int partition,
        string group,
        long offset);

    [LoggerMessage(
        LogLevel.Warning,
        "The record of '{Stream}' partition {Partition} at offset {Offset} was released for the group "
        + "'{Group}'. It is dead-lettered.")]
    public static partial void RecordReleased(
        this ILogger logger,
        Exception exception,
        string stream,
        int partition,
        string group,
        long offset);

    [LoggerMessage(
        LogLevel.Error,
        "The dead-letter copy of '{Stream}' partition {Partition} at offset {Offset} could not be written "
        + "for the group '{Group}'. It is written again in {Pause}, and the partition is blocked.")]
    public static partial void CopyFailed(
        this ILogger logger,
        Exception exception,
        string stream,
        int partition,
        string group,
        long offset,
        TimeSpan pause);

    [LoggerMessage(
        LogLevel.Debug,
        "The end of '{Stream}' partition {Partition} could not be found for the group '{Group}'.")]
    public static partial void EndUnknown(
        this ILogger logger,
        Exception exception,
        string stream,
        int partition,
        string group);
}
