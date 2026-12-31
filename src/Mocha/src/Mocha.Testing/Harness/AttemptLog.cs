using Mocha.Middlewares;

namespace Mocha.Testing;

/// <summary>
/// Holds one entry for each ended attempt of a handler and for each message that went to an error
/// queue.
/// </summary>
internal sealed class AttemptLog
{
    private readonly List<AttemptEntry> _entries = [];

    // The failed attempts, and the dead letters of deliveries without one, that no read of the
    // test has covered yet.
    private readonly List<AttemptEntry> _unread = [];

    // The last handler event of each running attempt, by the context of the attempt. A context
    // serves another attempt later, so its key is removed when the attempt ends.
    private readonly Dictionary<object, HarnessEvent> _running = [];

    // The end of each attempt, for a dead letter that names no consumer.
    private readonly List<HarnessEvent> _ended = [];

    public void Observe(HarnessEvent item)
    {
        switch (item.Delivery)
        {
            case MessageDeliveryKind.HandlerSucceeded or MessageDeliveryKind.HandlerFailed
                when item.Work is { } attempt:
                _running[attempt] = item;
                break;

            case MessageDeliveryKind.AttemptSucceeded or MessageDeliveryKind.AttemptFailed
                when item.Work is { } attempt:
                _running.Remove(attempt, out var handled);
                End(item, handled);
                break;

            case MessageDeliveryKind.DeadLettered:
                AddDeadLetter(item);
                break;
        }
    }

    public AttemptEntry[] Of(AttemptKind kind) => [.. _entries.Where(e => e.Kind == kind)];

    /// <summary>
    /// Reads the failures recorded so far whose message the read covers.
    /// </summary>
    public void MarkRead(Predicate<object?> covers) => _unread.RemoveAll(e => covers(e.Message));

    /// <summary>
    /// The failed attempts and the dead letters of deliveries without one that no read covered,
    /// and the dead letters that no list holds.
    /// </summary>
    public AttemptEntry[] Unread() => [.. _unread, .. Of(AttemptKind.UnhandledDeadLetter)];

    private void End(HarnessEvent end, HarnessEvent? handled)
    {
        if (HandlerOf(end.Consumer) is not { } handler)
        {
            return;
        }

        _ended.Add(end);

        // The attempt of a batch has no envelope.
        if (end.Envelope is null)
        {
            return;
        }

        // A middleware can swallow the exception of the handler.
        var failure = end.Delivery == MessageDeliveryKind.AttemptFailed
            ? end.Exception
            : handled?.Exception;

        // Without a handler event the handler did not run, as for a duplicate that an inbox found.
        if (failure is null && handled is null)
        {
            return;
        }

        var entry = new AttemptEntry(
            failure is null ? AttemptKind.Consumed : AttemptKind.Failed,
            end,
            end.Message,
            end.Envelope,
            handler,
            end.Attempt,
            failure);
        _entries.Add(entry);

        if (entry.Kind == AttemptKind.Failed)
        {
            _unread.Add(entry);
        }
    }

    private void AddDeadLetter(HarnessEvent item)
    {
        // A transport reports a dead letter without a consumer and without the message object.
        // It can move the message with its delivery id, so that a handler of the error queue
        // ends an attempt of that id before the report.
        var last = item is { Consumer: null, DeliveryId: { } id }
            ? _ended.FindLast(e => e.DeliveryId == id && e.Source != item.Address)
            : null;
        var handler = HandlerOf(item.Consumer ?? last?.Consumer);
        // Without a context the envelope can hold a message id only.
        var envelope = item.HasContext ? item.Envelope : last?.Envelope ?? item.Envelope;
        var exception = item.Exception ?? last?.Exception;
        var kind = handler is null || envelope is null || exception is null
            ? AttemptKind.UnhandledDeadLetter
            : AttemptKind.DeadLettered;

        var entry = new AttemptEntry(
            kind,
            item,
            item.Message ?? last?.Message,
            envelope,
            handler,
            Attempt: null,
            exception);
        _entries.Add(entry);

        // A handler can succeed, or not run at all, and its message still go to the error queue.
        if (kind == AttemptKind.DeadLettered
            && !_entries.Exists(
                e => e.Kind == AttemptKind.Failed && e.Event.DeliveryId == item.DeliveryId))
        {
            _unread.Add(entry);
        }
    }

    // Mocha's own consumer of replies is not a handler of the application.
    private static Type? HandlerOf(Consumer? consumer)
        => consumer is ReplyConsumer ? null : consumer?.Identity;
}

/// <summary>
/// The list that an entry is in, named like the method that reads it.
/// </summary>
internal enum AttemptKind
{
    Consumed,
    Failed,
    DeadLettered,

    /// <summary>A dead letter that no handler caused. No list reads it.</summary>
    UnhandledDeadLetter
}

/// <summary>
/// One entry, with the event that created it. A null message cannot be deserialized, or a
/// transport reported its dead letter without one. Only an unhandled dead letter can lack the
/// envelope, the handler or the exception.
/// </summary>
internal sealed record AttemptEntry(
    AttemptKind Kind,
    HarnessEvent Event,
    object? Message,
    MessageEnvelope? Envelope,
    Type? Handler,
    int? Attempt,
    Exception? Exception);
