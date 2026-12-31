using Mocha.Middlewares;

namespace Mocha.Testing;

/// <summary>
/// Holds one entry for each ended attempt of a handler and for each message that went to an error
/// queue, and what was lost without a failed handler.
/// </summary>
internal sealed class AttemptLog
{
    private readonly List<AttemptEntry> _entries = [];

    // The failed attempts, and the dead letters of deliveries without a failed handler, that no
    // read of the test has covered yet.
    private readonly List<AttemptEntry> _unread = [];

    // The dead letters that no handler caused and the messages dropped with an exception, both
    // of deliveries without a failed handler. No read covers them.
    private readonly List<AttemptEntry> _lost = [];

    // The last handler event of each running attempt, by the context of the attempt. A context
    // serves another attempt later, so its key is removed when the attempt ends.
    private readonly Dictionary<object, HarnessEvent> _running = [];

    // The end of each attempt, for what a dead letter and a dropped message do not say about
    // their delivery.
    private readonly List<HarnessEvent> _ended = [];

    public void Observe(HarnessEvent item)
    {
        // What the harness plays is the other service, whose attempts and losses do not count.
        if (item.Endpoint?.Features.Get<PlayedEndpointFeature>() is not null)
        {
            return;
        }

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

            // A message that is dropped without an exception, as an expired one, is no failure.
            case MessageDeliveryKind.Discarded
                when item.Exception is not null && !HasFailedHandler(item):
                _lost.Add(
                    new AttemptEntry(
                        AttemptKind.Dropped,
                        item,
                        item.Message,
                        item.Envelope,
                        Handler: null,
                        Attempt: null,
                        item.Exception));
                break;
        }
    }

    public void Clear()
    {
        _entries.Clear();
        _unread.Clear();
        _lost.Clear();
        _running.Clear();
        _ended.Clear();
    }

    public AttemptEntry[] Of(AttemptKind kind) => [.. _entries.Where(e => e.Kind == kind)];

    /// <summary>
    /// The attempts and the dead letters, without the dropped messages.
    /// </summary>
    public AttemptEntry[] All() => [.. _entries];

    /// <summary>
    /// Reads the failures recorded so far whose message the read covers.
    /// </summary>
    public void MarkRead(Predicate<object?> covers) => _unread.RemoveAll(e => covers(e.Message));

    /// <summary>
    /// The failed attempts and the dead letters of deliveries without a failed handler that no
    /// read covered, and the dead letters and dropped messages that no read can cover.
    /// </summary>
    public AttemptEntry[] Unread() => [.. _unread, .. _lost];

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
        var last = item.Consumer is null ? AttemptsOf(item).LastOrDefault() : null;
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
        if (!HasFailedHandler(item))
        {
            (kind == AttemptKind.DeadLettered ? _unread : _lost).Add(entry);
        }
    }

    // Whether the last attempt of at least one handler for the delivery failed.
    private bool HasFailedHandler(HarnessEvent lost)
        => AttemptsOf(lost)
            .GroupBy(e => HandlerOf(e.Consumer))
            .Any(
                attempts =>
                {
                    var last = attempts.Last();
                    return _entries.Exists(
                        e => e.Kind == AttemptKind.Failed && ReferenceEquals(e.Event, last));
                });

    // The ended attempts of the delivery of a dead letter or a dropped message. A context names
    // the queue of that delivery. A transport names the error queue for a dead letter, and the
    // handlers of that queue can get the message with its delivery id before the report.
    private IEnumerable<HarnessEvent> AttemptsOf(HarnessEvent lost)
    {
        if (lost.DeliveryId is not { } id)
        {
            return [];
        }

        var errorQueue = lost.Delivery == MessageDeliveryKind.DeadLettered ? lost.Address : null;

        return _ended.Where(
            e => e.DeliveryId == id
                && (lost.Source is null ? e.Source != errorQueue : e.Source == lost.Source));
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
    UnhandledDeadLetter,

    /// <summary>
    /// A message dropped with an exception without a failed handler. No list reads it.
    /// </summary>
    Dropped
}

/// <summary>
/// One entry, with the event that created it. A null message cannot be deserialized, or a
/// transport reported its dead letter without one. Only an unhandled dead letter and a dropped
/// message can lack the envelope or the handler, and only the former the exception.
/// </summary>
internal sealed record AttemptEntry(
    AttemptKind Kind,
    HarnessEvent Event,
    object? Message,
    MessageEnvelope? Envelope,
    Type? Handler,
    int? Attempt,
    Exception? Exception);
