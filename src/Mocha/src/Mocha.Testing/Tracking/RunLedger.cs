using System.Collections.Immutable;

namespace Mocha.Testing;

internal enum LedgerNote
{
    None,
    Unrouted,
    Untracked
}

internal sealed class RunLedger
{
    private readonly Dictionary<long, TrackedMessage> _open = [];
    private readonly Dictionary<(string Message, string Address), Queued> _queued = [];
    private readonly Dictionary<string, TrackedMessage> _scheduled = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, TrackedMessage> _releasing = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, TrackedMessage> _staged = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, TrackedMessage> _relaying = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, int> _sending = [with(StringComparer.Ordinal)];

    public bool HasParkedWork => _scheduled.Count > 0;

    public ImmutableArray<long> OpenAttempts() => [.. _open.Keys];

    public bool IsOpen(long attempt) => _open.ContainsKey(attempt);

    public ImmutableArray<TrackedMessage> Parked()
        => [.. _scheduled.Values.OrderBy(m => m.Sequence)];

    public bool IsIdle(DateTimeOffset now, bool waitForOutboxRelay)
        => _open.Count == 0
            && _queued.Count == 0
            && _releasing.Count == 0
            && _staged.Count == 0
            && (!waitForOutboxRelay || _relaying.Count == 0)
            && !_scheduled.Values.Any(m => IsDue(m, now));

    public List<(TrackedMessage Item, string State)> Pending(
        DateTimeOffset now,
        bool waitForOutboxRelay)
    {
        var pending = Executing(_open.Values);
        foreach (var (key, queued) in _queued)
        {
            pending.Add((queued.Event, $"queued on {key.Address}, not yet acknowledged"));
        }

        foreach (var item in _releasing.Values)
        {
            pending.Add((item, "released by the scheduler, not yet sent"));
        }

        foreach (var item in _scheduled.Values.Where(m => IsDue(m, now)))
        {
            pending.Add((item, $"scheduled for {item.ScheduledTime:O}, due but not released"));
        }

        foreach (var item in _staged.Values)
        {
            pending.Add((
                item,
                "staged in an outbox transaction that has not committed or rolled back"));
        }

        if (waitForOutboxRelay)
        {
            foreach (var item in _relaying.Values)
            {
                pending.Add((item, "committed to the outbox, not yet relayed to the transport"));
            }
        }

        return pending;
    }

    public List<(TrackedMessage Item, string State)> Executing(ImmutableArray<long> attempts)
        => Executing(attempts.Where(_open.ContainsKey).Select(id => _open[id]));

    public LedgerNote Account(TrackedMessage item)
    {
        switch (item.Stage)
        {
            case MessageStage.DispatchStarted
                or MessageStage.ReceiveStarted
                or MessageStage.ConsumeStarted
                when item.AttemptId is { } opened:
                _open[opened] = item;
                return LedgerNote.None;

            case MessageStage.Dispatched or MessageStage.Received or MessageStage.Consumed
                or MessageStage.ShortCircuited or MessageStage.Failed
                when item.AttemptId is { } closed:
                _open.Remove(closed);
                return LedgerNote.None;

            case MessageStage.Delivery:
                return AccountDelivery(item);

            default:
                return LedgerNote.None;
        }
    }

    private LedgerNote AccountDelivery(TrackedMessage item)
    {
        var id = item.MessageId;
        switch (item.Delivery)
        {
            case MessageDeliveryKind.TransportSending when id is not null:
                _sending[id] = 0;
                return item.ReportsDeliveries ? LedgerNote.None : LedgerNote.Untracked;

            case MessageDeliveryKind.Enqueued
                when id is not null && item.Destination is { } address:
                if (_sending.TryGetValue(id, out var enqueued))
                {
                    _sending[id] = enqueued + 1;
                }

                _queued[(id, address)] = _queued.TryGetValue((id, address), out var queued)
                    ? queued with { Count = queued.Count + 1 }
                    : new Queued(item, 1);
                break;

            case MessageDeliveryKind.Acknowledged or MessageDeliveryKind.Discarded
                or MessageDeliveryKind.SettlementSkipped or MessageDeliveryKind.SettlementFailed
                when id is not null && item.Destination is { } address
                    && _queued.TryGetValue((id, address), out var settled):
                if (settled.Count == 1)
                {
                    _queued.Remove((id, address));
                }
                else
                {
                    _queued[(id, address)] = settled with { Count = settled.Count - 1 };
                }

                break;

            case MessageDeliveryKind.TransportSent or MessageDeliveryKind.TransportFailed
                when id is not null:
                _releasing.Remove(id);
                _relaying.Remove(id);
                if (_sending.Remove(id, out var count)
                    && count == 0
                    && item.ReportsDeliveries
                    && item.Delivery == MessageDeliveryKind.TransportSent)
                {
                    return LedgerNote.Unrouted;
                }

                break;

            case MessageDeliveryKind.Scheduled when item.Token is { } token:
                _scheduled[token] = item;
                break;

            case MessageDeliveryKind.ScheduleCancelled when item.Token is { } token:
                _scheduled.Remove(token);
                break;

            case MessageDeliveryKind.ScheduleReleased:
                if (item.Token is { } released)
                {
                    _scheduled.Remove(released);
                }

                if (id is not null)
                {
                    _releasing[id] = item;
                }

                break;

            case MessageDeliveryKind.OutboxStaged when id is not null:
                _staged[id] = item;
                break;

            case MessageDeliveryKind.OutboxCommitted when id is not null:
                if (_staged.Remove(id))
                {
                    _relaying[id] = item;
                }

                break;

            case MessageDeliveryKind.OutboxRolledBack when id is not null:
                _staged.Remove(id);
                break;
        }

        return LedgerNote.None;
    }

    private static List<(TrackedMessage Item, string State)> Executing(
        IEnumerable<TrackedMessage> attempts)
    {
        var executing = new List<(TrackedMessage Item, string State)>();
        foreach (var item in attempts)
        {
            executing.Add((item, item.Stage switch
            {
                MessageStage.DispatchStarted => "dispatch in progress",
                MessageStage.ReceiveStarted => $"receive in progress at {item.Endpoint}",
                _ => $"consumer {item.ConsumerName} still running"
            }));
        }

        return executing;
    }

    private static bool IsDue(TrackedMessage scheduled, DateTimeOffset now)
        => scheduled.ScheduledTime is not { } time || time <= now;

    private readonly record struct Queued(TrackedMessage Event, int Count);
}
