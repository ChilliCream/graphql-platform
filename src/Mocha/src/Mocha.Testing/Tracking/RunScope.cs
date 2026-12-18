using System.Collections.Immutable;

namespace Mocha.Testing;

internal class RunScope(MessageTracker tracker, RunLedger ledger)
{
    private readonly List<TrackedMessage> _events = [];
    private readonly List<int> _failures = [];
    private readonly List<int> _unrouted = [];
    private readonly List<int> _untracked = [];
    private readonly List<int> _unconsumed = [];
    private TaskCompletionSource? _changed;

    public MessageTracker Tracker { get; } = tracker;

    public RunLedger Ledger { get; } = ledger;

    public bool WaitForOutboxRelay { get; set; } = true;

    public IReadOnlyCollection<string> ExternalQueues { get; set; } = [];

    public int Count => _events.Count;

    public bool HasParkedWork => Ledger.HasParkedWork;

    public void Append(TrackedMessage item, LedgerNote note)
    {
        var index = _events.Count;
        if (item.Error is not null)
        {
            _failures.Add(index);
        }

        if (note == LedgerNote.Unrouted)
        {
            _unrouted.Add(index);
        }
        else if (note == LedgerNote.Untracked)
        {
            _untracked.Add(index);
        }
        else if (note == LedgerNote.Unconsumed
            && item.QueueAddress is { } address
            && !ExternalQueues.Contains(RunLedger.QueueName(address)))
        {
            _unconsumed.Add(index);
        }

        _events.Add(item);
    }

    public TaskCompletionSource? TakeSignal()
    {
        var signal = _changed;
        _changed = null;
        return signal;
    }

    public Task Changed
    {
        get
        {
            _changed ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            return _changed.Task;
        }
    }

    public ImmutableArray<TrackedMessage> Slice(int from, int to)
        => [.. _events.Skip(from).Take(to - from)];

    public TrackedMessage? FirstFailure(int from) => First(_failures, from);

    public TrackedMessage? FirstFailureOf(string? messageId, int from)
    {
        if (messageId is not null)
        {
            foreach (var index in _failures)
            {
                if (index >= from && _events[index].MessageId == messageId)
                {
                    return _events[index];
                }
            }
        }

        return null;
    }

    public TrackedMessage? FirstUntracked(int from) => First(_untracked, from);

    public TrackedMessage? FirstUnconsumed(int from) => First(_unconsumed, from);

    public ImmutableArray<TrackedMessage> Unrouted(int from, int to)
        => [.. _unrouted.Where(i => i >= from && i < to).Select(i => _events[i])];

    public ImmutableArray<TrackedMessage> Parked() => Ledger.Parked();

    public bool IsIdle(DateTimeOffset now)
        => Ledger.IsIdle(now, WaitForOutboxRelay, ExternalQueues);

    public string DescribePending(DateTimeOffset now)
        => TrackingDiagnostics.FormatPending(
            Ledger.Pending(now, WaitForOutboxRelay, ExternalQueues),
            _events);

    private TrackedMessage? First(List<int> indices, int from)
    {
        foreach (var index in indices)
        {
            if (index >= from)
            {
                return _events[index];
            }
        }

        return null;
    }
}
