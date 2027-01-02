using Mocha.Middlewares;
using Mocha.Sagas;

namespace Mocha.Testing;

/// <summary>
/// Holds one entry for each ended attempt of a handler, for each message that went to an error
/// queue and for each delivery that matched no handler, what was lost without a failed handler,
/// and the saga steps to another state.
/// </summary>
internal sealed class AttemptLog
{
    private readonly List<AttemptEntry> _entries = [];

    // The failed attempts, and the dead letters of deliveries without a failed handler, that no
    // read of the test has covered yet.
    private readonly List<AttemptEntry> _unread = [];

    // The skipped messages that no read of the test has covered yet.
    private readonly List<AttemptEntry> _unreadSkipped = [];

    // The dead letters that no handler caused and the messages dropped with an exception, both
    // of deliveries without a failed handler. No read covers them.
    private readonly List<AttemptEntry> _lost = [];

    // The last handler event of each running attempt, by the context of the attempt. A context
    // serves another attempt later, so its key is removed when the attempt ends.
    private readonly Dictionary<object, HarnessEvent> _running = [];

    // The end of each attempt, for what a dead letter and a dropped message do not say about
    // their delivery.
    private readonly List<HarnessEvent> _ended = [];

    // In the order of their reports. Two reports of one saga instance can arrive against the order
    // of its steps, so they are put in order when they are read.
    private readonly List<RecordedTransition> _transitions = [];

    // The step of each running attempt, by the context of the attempt.
    private readonly Dictionary<object, RecordedTransition> _stepped = [];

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

            case MessageDeliveryKind.SagaTransitioned
                when item is { Work: { } attempt, Transition: { } transition }:
                _transitions.Add(transition);
                _stepped[attempt] = transition;
                break;

            // The attempt runs again, so its failed handler is no failure of it. A conflicted
            // step has reported no transition.
            case MessageDeliveryKind.SagaConflict when item.Work is { } attempt:
                _running.Remove(attempt);
                break;

            case MessageDeliveryKind.AttemptSucceeded or MessageDeliveryKind.AttemptFailed
                when item.Work is { } attempt:
                _running.Remove(attempt, out var handled);
                _stepped.Remove(attempt, out var stepped);

                // The transaction that the step joined is rolled back with its attempt.
                if (item.Delivery == MessageDeliveryKind.AttemptFailed
                    && stepped is { IsCommitted: false })
                {
                    _transitions.Remove(stepped);
                    stepped = null;
                }

                End(item, handled, stepped);
                break;

            case MessageDeliveryKind.DeadLettered:
                AddDeadLetter(item);
                break;

            case MessageDeliveryKind.NoConsumerMatched:
                AddSkipped(item);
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
        _unreadSkipped.Clear();
        _lost.Clear();
        _running.Clear();
        _ended.Clear();
        _transitions.Clear();
        _stepped.Clear();
    }

    /// <summary>
    /// The saga steps to another state, with those of one instance in the order of its states.
    /// </summary>
    public RecordedTransition[] Transitions()
    {
        RecordedTransition[] transitions = [.. _transitions];
        var instances = Enumerable
            .Range(0, transitions.Length)
            .GroupBy(i => _transitions[i].Instance);

        // The steps of an instance change places among themselves only.
        foreach (var places in instances)
        {
            var ordered = InOrderOfStates([.. places.Select(i => _transitions[i])]);

            foreach (var (place, transition) in places.Zip(ordered))
            {
                transitions[place] = transition;
            }
        }

        return transitions;
    }

    public AttemptEntry[] Of(AttemptKind kind) => [.. _entries.Where(e => e.Kind == kind)];

    /// <summary>
    /// The attempts, the dead letters and the skipped messages, without the dropped messages.
    /// </summary>
    public AttemptEntry[] All() => [.. _entries];

    /// <summary>
    /// Reads the entries recorded so far whose message the read covers: the skipped messages for
    /// a read of the skipped messages, and the failures for a read of another list.
    /// </summary>
    public void MarkRead(AttemptKind kind, Predicate<object?> covers)
        => (kind == AttemptKind.Skipped ? _unreadSkipped : _unread)
            .RemoveAll(e => covers(e.Message));

    /// <summary>
    /// The failed attempts and the dead letters of deliveries without a failed handler that no
    /// read covered, and the dead letters and dropped messages that no read can cover.
    /// </summary>
    public AttemptEntry[] Unread() => [.. _unread, .. _lost];

    /// <summary>
    /// The skipped messages that no read covered.
    /// </summary>
    public AttemptEntry[] UnreadSkipped() => [.. _unreadSkipped];

    // Each step starts in the state that the step before it ended in. Where no step does, the
    // earliest reported one follows.
    private static IEnumerable<RecordedTransition> InOrderOfStates(
        List<RecordedTransition> reported)
    {
        // An instance that is older than the last reset has no step from the initial state.
        var next = reported.Find(t => t.From == StateNames.Initial)
            ?? reported.Find(t => !reported.Exists(other => other != t && other.To == t.From))
            ?? reported[0];

        while (true)
        {
            reported.Remove(next);
            yield return next;

            if (reported.Count == 0)
            {
                yield break;
            }

            next = reported.Find(t => t.From == next.To) ?? reported[0];
        }
    }

    private void End(HarnessEvent end, HarnessEvent? handled, RecordedTransition? transition)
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
            failure)
        {
            Transition = transition
        };
        _entries.Add(entry);

        if (entry.Kind == AttemptKind.Failed)
        {
            _unread.Add(entry);
        }
    }

    private void AddSkipped(HarnessEvent item)
    {
        var entry = new AttemptEntry(
            AttemptKind.Skipped,
            item,
            item.Message,
            item.Envelope,
            Handler: null,
            Attempt: null,
            Exception: null);
        _entries.Add(entry);
        _unreadSkipped.Add(entry);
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
    Skipped,

    /// <summary>A dead letter that no handler caused. No list reads it.</summary>
    UnhandledDeadLetter,

    /// <summary>
    /// A message dropped with an exception without a failed handler. No list reads it.
    /// </summary>
    Dropped
}

/// <summary>
/// One entry, with the event that created it. A null message cannot be deserialized, or a
/// transport reported its dead letter without one. An unhandled dead letter and a dropped message
/// can lack the envelope or the handler, and the former the exception. A skipped message has no
/// handler, attempt or exception.
/// </summary>
internal sealed record AttemptEntry(
    AttemptKind Kind,
    HarnessEvent Event,
    object? Message,
    MessageEnvelope? Envelope,
    Type? Handler,
    int? Attempt,
    Exception? Exception)
{
    /// <summary>
    /// The saga step of the attempt, or null when it moved no saga to another state.
    /// </summary>
    public RecordedTransition? Transition { get; init; }
}
