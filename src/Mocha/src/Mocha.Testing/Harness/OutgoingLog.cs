using Mocha.Middlewares;

namespace Mocha.Testing;

/// <summary>
/// Holds one entry for each bus call whose message left the host or was scheduled. A message
/// that goes through the outbox or is scheduled in a transaction has its entry once the
/// transaction committed.
/// </summary>
internal sealed class OutgoingLog
{
    private readonly List<OutgoingMessage> _entries = [];

    // A message takes its place when its send starts. A consumer can send its own message before
    // that send has returned, and the consumed message still has to come first.
    private readonly Dictionary<object, int> _sending = [];

    // A scheduled message takes its place when its bus call starts. It can be due and handled
    // before the scheduling is reported, and the handler can schedule its own message.
    private readonly Dictionary<object, int> _calls = [];

    // The scheduled messages whose transaction has not reported an outcome, by token.
    private readonly Dictionary<string, (int Place, HarnessEvent Scheduled)> _uncommitted = [];

    // The messages in the outbox that have no entry yet, by row, with the event of their bus call.
    private readonly Dictionary<Guid, (int Place, HarnessEvent Staged)> _stored = [];
    private int _places;

    public void Observe(HarnessEvent item)
    {
        switch (item.Stage)
        {
            case HarnessStage.DispatchStarted when item is { Origin: not null, Call: { } call }:
                _calls.TryAdd(call, _places++);
                break;

            // A call that scheduled nothing leaves no place behind.
            case HarnessStage.DispatchEnded when item.Call is { } call:
                _calls.Remove(call);
                break;
        }

        switch (item.Delivery)
        {
            case MessageDeliveryKind.TransportSending
                when item is { Origin: not null, Work: { } send }:
                _sending[send] = _places++;
                break;

            case MessageDeliveryKind.TransportSent
                when item.Work is { } send && _sending.Remove(send, out var place):
                Add(place, KindOf(item.Origin?.Kind), item, viaOutbox: false);
                break;

            case MessageDeliveryKind.TransportFailed when item.Work is { } send:
                _sending.Remove(send);
                break;

            case MessageDeliveryKind.OutboxStaged
                when item is { Origin: not null, OutboxRowId: { } row }:
                _stored[row] = (_places++, item);
                break;

            // A scheduled message gets its entry from the relay, which hands it to the scheduling
            // store, or sends it when it is due by then.
            case MessageDeliveryKind.OutboxCommitted
                when item.OutboxRowId is { } row
                    && _stored.TryGetValue(row, out var stored)
                    && !stored.Staged.Origin!.IsScheduled:
                AddStored(row);
                break;

            case MessageDeliveryKind.OutboxRelayed or MessageDeliveryKind.Scheduled
                when item.OutboxRowId is { } row:
                AddStored(row);
                break;

            case MessageDeliveryKind.Scheduled
                when item.Call is { } call && _calls.Remove(call, out var place):
                if (item is { TransactionId: not null, Token: { } held })
                {
                    _uncommitted[held] = (place, item);
                }
                else
                {
                    Add(place, OutgoingKind.Scheduled, item, viaOutbox: false);
                }

                break;

            // A relayed message was stored, whatever is known about its transaction. A committed
            // cancellation proves the same, so the token alone counts.
            case MessageDeliveryKind.ScheduleCommitted or MessageDeliveryKind.ScheduleRelayed
                when item.Token is { } token:
                AddUncommitted(token);
                break;

            // Without a transaction, the bus reports a cancellation only when the store deleted
            // the message.
            case MessageDeliveryKind.ScheduleCancelled
                when item is { TransactionId: null, Token: { } token }:
                AddUncommitted(token);
                break;

            // The rollback of another transaction, which cancelled the message, keeps the entry.
            case MessageDeliveryKind.ScheduleRolledBack
                when item.Token is { } token
                    && _uncommitted.TryGetValue(token, out var entry)
                    && entry.Scheduled.TransactionId == item.TransactionId:
                _uncommitted.Remove(token);
                break;
        }
    }

    public void Clear()
    {
        _entries.Clear();
        _sending.Clear();
        _calls.Clear();
        _uncommitted.Clear();
        _stored.Clear();
        _places = 0;
    }

    public OutgoingMessage[] Of(OutgoingKind kind) => [.. All().Where(e => e.Kind == kind)];

    /// <summary>
    /// The messages of every list, in the order of their places.
    /// </summary>
    public OutgoingMessage[] All() => [.. _entries.OrderBy(e => e.Place)];

    private void AddUncommitted(string token)
    {
        if (_uncommitted.Remove(token, out var held))
        {
            Add(held.Place, OutgoingKind.Scheduled, held.Scheduled, viaOutbox: false);
        }
    }

    private void AddStored(Guid row)
    {
        if (_stored.Remove(row, out var stored))
        {
            var origin = stored.Staged.Origin!;
            var kind = origin.IsScheduled ? OutgoingKind.Scheduled : KindOf(origin.Kind);
            Add(stored.Place, kind, stored.Staged, viaOutbox: true);
        }
    }

    private void Add(int place, OutgoingKind kind, HarnessEvent item, bool viaOutbox)
    {
        // Without an origin no application code sent the message. An internal reply is an
        // acknowledgement, which the bus gives by itself.
        if (item is { Origin: { } origin, Envelope: { } envelope }
            && !(kind == OutgoingKind.Replied && origin.IsInternal))
        {
            _entries.Add(
                new OutgoingMessage(
                    place,
                    kind,
                    origin.Message,
                    envelope,
                    item.Sender,
                    viaOutbox));
        }
    }

    // A reply call can set a message kind of its own. The other calls always set theirs.
    private static OutgoingKind KindOf(string? messageKind)
        => messageKind switch
        {
            MessageKind.Publish => OutgoingKind.Published,
            MessageKind.Send => OutgoingKind.Sent,
            MessageKind.Request => OutgoingKind.Requested,
            _ => OutgoingKind.Replied
        };
}

/// <summary>
/// The list that a message is in, named like the method that reads it.
/// </summary>
internal enum OutgoingKind
{
    Published,
    Sent,
    Requested,
    Scheduled,
    Replied
}

/// <summary>
/// One message that left the host or was scheduled. A null sender means that no handler sent it.
/// </summary>
internal sealed record OutgoingMessage(
    int Place,
    OutgoingKind Kind,
    object Message,
    MessageEnvelope Envelope,
    Consumer? Sender,
    bool ViaOutbox);
