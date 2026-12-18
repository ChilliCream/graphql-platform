using System.Collections.Immutable;

namespace Mocha.Testing;

internal enum LedgerNote
{
    None,
    Unrouted,
    Untracked,
    Unconsumed
}

internal sealed class ConsumedQueues
{
    private readonly Dictionary<string, int> _receivers = [with(StringComparer.Ordinal)];

    public bool Contains(string address) => _receivers.ContainsKey(address);

    public void Account(TrackedMessage item)
    {
        if (item.QueueAddress is not { } address)
        {
            return;
        }

        if (item.Delivery == MessageDeliveryKind.ReceiverStarted)
        {
            _receivers[address] = _receivers.GetValueOrDefault(address) + 1;
        }
        else if (_receivers.TryGetValue(address, out var count))
        {
            if (count == 1)
            {
                _receivers.Remove(address);
            }
            else
            {
                _receivers[address] = count - 1;
            }
        }
    }
}

internal sealed class RecentTokens
{
    private const int Capacity = 1024;

    private readonly HashSet<string> _tokens = [with(StringComparer.Ordinal)];
    private readonly Queue<string> _order = [];

    public bool Contains(string token) => _tokens.Contains(token);

    public void Add(string token)
    {
        if (_tokens.Add(token))
        {
            _order.Enqueue(token);
            while (_order.Count > Capacity)
            {
                _tokens.Remove(_order.Dequeue());
            }
        }
    }
}

internal sealed class RunLedger(ConsumedQueues consumed)
{
    private const int MaxEarlyClosings = 1024;

    private readonly Dictionary<long, TrackedMessage> _open = [];
    private readonly Dictionary<(string Id, string Address), List<TrackedMessage>> _copies = [];
    private readonly Dictionary<string, List<string>> _closedEarly = [with(StringComparer.Ordinal)];
    private readonly Queue<string> _closedEarlyOrder = [];
    private readonly Dictionary<string, TrackedMessage> _scheduled = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, TrackedMessage> _queued = [with(StringComparer.Ordinal)];
    private readonly RecentTokens _settled = new();
    private readonly Dictionary<string, TrackedMessage> _releasing = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, OutboxEntry> _outbox = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, Send> _sending = [with(StringComparer.Ordinal)];

    public bool HasParkedWork => _scheduled.Count > 0 || ScheduledCopies().Any();

    public ImmutableArray<long> OpenAttempts() => [.. _open.Keys];

    public bool IsOpen(long attempt) => _open.ContainsKey(attempt);

    public ImmutableArray<TrackedMessage> Parked()
    {
        var parked = new Dictionary<string, TrackedMessage>(_scheduled, StringComparer.Ordinal);
        foreach (var copy in ScheduledCopies())
        {
            parked.TryAdd(copy.Token!, _queued.GetValueOrDefault(copy.Token!, copy));
        }

        return [.. parked.Values.OrderBy(m => m.Sequence)];
    }

    public bool IsIdle(
        DateTimeOffset now,
        bool waitForOutboxRelay,
        IReadOnlyCollection<string> externalQueues)
        => _open.Count == 0
            && !PendingCopies(now, externalQueues).Any()
            && _releasing.Count == 0
            && _sending.Count == 0
            && !_outbox.Values.Any(e => e.IsPending(waitForOutboxRelay))
            && !_scheduled.Values.Any(m => IsDue(m, now));

    public List<(TrackedMessage Item, string State)> Pending(
        DateTimeOffset now,
        bool waitForOutboxRelay,
        IReadOnlyCollection<string> externalQueues)
    {
        var pending = Executing(_open.Values);
        foreach (var copy in PendingCopies(now, externalQueues))
        {
            pending.Add((copy, $"queued on {copy.QueueAddress}, not yet acknowledged"));
        }

        foreach (var item in _releasing.Values)
        {
            pending.Add((item, "released by the scheduler, not yet sent"));
        }

        foreach (var send in _sending.Values)
        {
            pending.Add((send.Sending, "handed to the transport, send not yet finished"));
        }

        foreach (var item in _scheduled.Values.Where(m => IsDue(m, now)))
        {
            pending.Add((item, $"scheduled for {item.ScheduledTime:O}, due but not released"));
        }

        foreach (var entry in _outbox.Values.Where(e => e.IsPending(waitForOutboxRelay)))
        {
            pending.Add((
                entry.Staged,
                entry.Committed
                    ? "committed to the outbox, not yet relayed to the transport"
                    : "staged in an outbox transaction that has not committed or rolled back"));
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
        if (id is not null
            && item.Delivery is MessageDeliveryKind.TransportSent
                or MessageDeliveryKind.TransportFailed
                or MessageDeliveryKind.Expired
                or MessageDeliveryKind.Scheduled)
        {
            _outbox.Remove(id);
        }

        switch (item.Delivery)
        {
            case MessageDeliveryKind.TransportSending when id is not null:
                _sending[id] = new Send(item);
                return item.ReportsDeliveries ? LedgerNote.None : LedgerNote.Untracked;

            case MessageDeliveryKind.Enqueued
                when id is not null && item.QueueAddress is { } address:
                if (_sending.TryGetValue(id, out var send))
                {
                    send.Enqueued++;
                }

                var opened = Open(id, address, item);
                if (IsScheduled(item))
                {
                    Hold(item.Token!);
                }

                if (opened && !consumed.Contains(address))
                {
                    return LedgerNote.Unconsumed;
                }

                break;

            case MessageDeliveryKind.Acknowledged or MessageDeliveryKind.Discarded
                or MessageDeliveryKind.SettlementSkipped
                when id is not null && item.QueueAddress is { } address:
                Close(id, address, item);
                break;

            case MessageDeliveryKind.TransportSent or MessageDeliveryKind.TransportFailed
                when id is not null:
                _releasing.Remove(id);
                _closedEarly.Remove(id);
                if (_sending.Remove(id, out var sent)
                    && sent.Enqueued == 0
                    && item.ReportsDeliveries
                    && !item.Forward
                    && item.Delivery == MessageDeliveryKind.TransportSent)
                {
                    return LedgerNote.Unrouted;
                }

                break;

            case MessageDeliveryKind.Scheduled when item.Token is { } token:
                if (token.Length == 0)
                {
                    return LedgerNote.Unrouted;
                }

                if (HasCopies(token))
                {
                    _queued[token] = item;
                }
                else if (!_settled.Contains(token))
                {
                    _scheduled[token] = item;
                }

                break;

            case MessageDeliveryKind.ScheduleCancelled when item.Token is { } token:
                _scheduled.Remove(token);
                Cancel(token);
                break;

            case MessageDeliveryKind.ScheduleReleased:
                if (item.Token is { } released && !_scheduled.Remove(released))
                {
                    _settled.Add(released);
                }

                if (id is not null)
                {
                    _releasing[id] = item;
                }

                break;

            case MessageDeliveryKind.OutboxStaged when id is not null:
                _outbox[id] = new OutboxEntry(item);
                break;

            case MessageDeliveryKind.OutboxCommitted when id is not null:
                if (_outbox.TryGetValue(id, out var entry))
                {
                    entry.Committed = true;
                }

                break;

            case MessageDeliveryKind.OutboxRolledBack or MessageDeliveryKind.OutboxOutcomeUnknown
                when id is not null:
                _outbox.Remove(id);
                break;
        }

        return LedgerNote.None;
    }

    public static string QueueName(string address)
    {
        var path = address.AsSpan().TrimEnd('/');
        return Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..].ToString());
    }

    private bool Open(string id, string address, TrackedMessage item)
    {
        if (_closedEarly.TryGetValue(id, out var closed) && closed.Remove(address))
        {
            if (closed.Count == 0)
            {
                _closedEarly.Remove(id);
            }

            return false;
        }

        if (!_copies.TryGetValue((id, address), out var copies))
        {
            _copies[(id, address)] = copies = [];
        }

        copies.Add(item);
        return true;
    }

    private void Close(string id, string address, TrackedMessage closing)
    {
        if (_copies.TryGetValue((id, address), out var copies))
        {
            var index = Math.Max(
                0,
                copies.FindIndex(c => c.ScheduledTime == closing.ScheduledTime));
            var copy = copies[index];
            copies.RemoveAt(index);
            if (copies.Count == 0)
            {
                _copies.Remove((id, address));
            }

            if (IsScheduled(copy))
            {
                Settle(copy.Token!);
            }

            return;
        }

        if (!_closedEarly.TryGetValue(id, out var closed))
        {
            _closedEarly[id] = closed = [];
            _closedEarlyOrder.Enqueue(id);
            while (_closedEarlyOrder.Count > MaxEarlyClosings)
            {
                _closedEarly.Remove(_closedEarlyOrder.Dequeue());
            }
        }

        closed.Add(address);
    }

    private void Hold(string token)
    {
        if (_scheduled.Remove(token, out var scheduled))
        {
            _queued[token] = scheduled;
        }

        Settle(token);
    }

    private void Settle(string token)
    {
        if (!HasCopies(token))
        {
            _queued.Remove(token);
            _settled.Add(token);
        }
    }

    private void Cancel(string token)
    {
        foreach (var key in _copies.Keys.ToArray())
        {
            var copies = _copies[key];
            if (copies.RemoveAll(c => c.Token == token) > 0 && copies.Count == 0)
            {
                _copies.Remove(key);
            }
        }

        Settle(token);
    }

    private bool HasCopies(string token) => ScheduledCopies().Any(c => c.Token == token);

    private IEnumerable<TrackedMessage> ScheduledCopies()
        => _copies.Values.SelectMany(copies => copies).Where(IsScheduled);

    private IEnumerable<TrackedMessage> PendingCopies(
        DateTimeOffset now,
        IReadOnlyCollection<string> externalQueues)
    {
        foreach (var (key, copies) in _copies)
        {
            if (consumed.Contains(key.Address)
                && (externalQueues.Count == 0
                    || !externalQueues.Contains(QueueName(key.Address))))
            {
                foreach (var copy in copies)
                {
                    if (!IsScheduled(copy) || IsDue(copy, now))
                    {
                        yield return copy;
                    }
                }
            }
        }
    }

    private static bool IsScheduled(TrackedMessage copy) => copy.Token is { Length: > 0 };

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

    private sealed class Send(TrackedMessage sending)
    {
        public TrackedMessage Sending => sending;

        public int Enqueued { get; set; }
    }

    private sealed class OutboxEntry(TrackedMessage staged)
    {
        public TrackedMessage Staged => staged;

        public bool Committed { get; set; }

        public bool IsPending(bool waitForOutboxRelay) => !Committed || waitForOutboxRelay;
    }
}
