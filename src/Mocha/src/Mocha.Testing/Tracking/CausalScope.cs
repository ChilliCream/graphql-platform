using System.Collections.Immutable;
using System.Text;

namespace Mocha.Testing;

internal sealed class CausalScope(MessageTracker tracker)
{
    private readonly HashSet<string> _conversations = [with(StringComparer.Ordinal)];
    private readonly HashSet<string> _messages = [with(StringComparer.Ordinal)];
    private readonly HashSet<string> _tokens = [with(StringComparer.Ordinal)];
    private readonly Dictionary<long, TrackedMessage> _open = [];
    private readonly Dictionary<(string Message, string Address), Queued> _queued = [];
    private readonly Dictionary<string, TrackedMessage> _scheduled = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, TrackedMessage> _releasing = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, TrackedMessage> _staged = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, TrackedMessage> _relaying = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, int> _sending = [with(StringComparer.Ordinal)];
    private readonly List<TrackedMessage> _events = [];
    private readonly List<int> _failures = [];
    private readonly List<int> _unrouted = [];
    private readonly List<int> _untracked = [];
    private TaskCompletionSource? _changed;

    public MessageTracker Tracker { get; } = tracker;

    public Func<TrackedMessage, bool>? Include { get; set; }

    public bool WaitForOutboxRelay { get; set; } = true;

    public int Count => _events.Count;

    public bool HasParkedWork => _scheduled.Count > 0;

    public void IncludeConversation(string conversationId) => _conversations.Add(conversationId);

    public bool TryAccept(TrackedMessage item)
    {
        if (!Belongs(item))
        {
            return false;
        }

        Remember(item);
        Account(item, _events.Count);
        _events.Add(item);
        return true;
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

    public ImmutableArray<TrackedMessage> Unrouted(int from, int to)
        => [.. _unrouted.Where(i => i >= from && i < to).Select(i => _events[i])];

    public ImmutableArray<TrackedMessage> Parked()
        => [.. _scheduled.Values.OrderBy(m => m.Sequence)];

    public bool IsIdle(DateTimeOffset now)
        => _open.Count == 0
            && _queued.Count == 0
            && _releasing.Count == 0
            && _staged.Count == 0
            && (!WaitForOutboxRelay || _relaying.Count == 0)
            && !_scheduled.Values.Any(m => IsDue(m, now));

    public string DescribePending(DateTimeOffset now)
    {
        var pending = new List<(TrackedMessage Item, string State)>();
        foreach (var item in _open.Values)
        {
            pending.Add((item, item.Stage switch
            {
                MessageStage.DispatchStarted => "dispatch in progress",
                MessageStage.ReceiveStarted => $"receive in progress at {item.Endpoint}",
                _ => $"consumer {item.ConsumerName} still running"
            }));
        }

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

        if (WaitForOutboxRelay)
        {
            foreach (var item in _relaying.Values)
            {
                pending.Add((item, "committed to the outbox, not yet relayed to the transport"));
            }
        }

        var output = new StringBuilder();
        foreach (var (item, state) in pending.OrderBy(p => p.Item.Sequence))
        {
            output.Append("  #").Append(item.Sequence).Append(' ')
                .Append(NameOf(item)).Append(' ').Append(item.MessageId)
                .Append(": ").Append(state).AppendLine();
        }

        return output.ToString();
    }

    private string NameOf(TrackedMessage item)
    {
        if (item.MessageType is { } type)
        {
            return type.Name;
        }

        foreach (var other in _events)
        {
            if (other.MessageId == item.MessageId && other.MessageType is { } known)
            {
                return known.Name;
            }
        }

        return item.MessageIdentity ?? "<unknown>";
    }

    private static bool IsDue(TrackedMessage scheduled, DateTimeOffset now)
        => scheduled.ScheduledTime is not { } time || time <= now;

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

    private bool Belongs(TrackedMessage item)
    {
        if (item.Stage == MessageStage.DispatchStarted
            && item.CausationId is null
            && (ReferenceEquals(item.Origin, this) || Include?.Invoke(item) == true))
        {
            return true;
        }

        return (item.ConversationId is { } conversation && _conversations.Contains(conversation))
            || (item.MessageId is { } message && _messages.Contains(message))
            || (item.CausationId is { } cause && _messages.Contains(cause))
            || (item.Token is { } token && _tokens.Contains(token));
    }

    private void Remember(TrackedMessage item)
    {
        if (item.ConversationId is { } conversation)
        {
            _conversations.Add(conversation);
        }

        if (item.MessageId is { } message)
        {
            _messages.Add(message);
        }

        if (item.Token is { } token)
        {
            _tokens.Add(token);
        }
    }

    private void Account(TrackedMessage item, int index)
    {
        if (item.Error is not null)
        {
            _failures.Add(index);
        }

        switch (item.Stage)
        {
            case MessageStage.DispatchStarted
                or MessageStage.ReceiveStarted
                or MessageStage.ConsumeStarted
                when item.AttemptId is { } opened:
                _open[opened] = item;
                return;

            case MessageStage.Dispatched or MessageStage.Received or MessageStage.Consumed
                or MessageStage.ShortCircuited or MessageStage.Failed
                when item.AttemptId is { } closed:
                _open.Remove(closed);
                return;

            case MessageStage.Delivery:
                AccountDelivery(item, index);
                return;
        }
    }

    private void AccountDelivery(TrackedMessage item, int index)
    {
        var id = item.MessageId;
        switch (item.Delivery)
        {
            case MessageDeliveryKind.TransportSending when id is not null:
                _sending[id] = 0;
                if (!item.ReportsDeliveries)
                {
                    _untracked.Add(index);
                }

                break;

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
                    _unrouted.Add(index);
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
    }

    private readonly record struct Queued(TrackedMessage Event, int Count);
}
