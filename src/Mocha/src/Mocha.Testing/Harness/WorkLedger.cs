namespace Mocha.Testing;

/// <summary>
/// Counts the work of one host. A message can be opened in one ledger and closed in another.
/// </summary>
internal sealed class WorkLedger(TimeProvider clock)
{
    private readonly Dictionary<object, HarnessEvent> _scopes = [];
    private readonly Dictionary<object, HarnessEvent> _sends = [];
    private readonly Dictionary<CopyKey, HarnessEvent> _opened = [];
    private readonly HashSet<CopyKey> _closed = [];
    private readonly Dictionary<QueueKey, int> _receivers = [];

    // The scheduled messages by token, each with the event of its scheduling.
    private readonly Dictionary<string, HarnessEvent> _scheduled = [];

    // What a transaction scheduled or cancelled without having reported its outcome.
    private readonly Dictionary<string, HarnessEvent> _uncommitted = [];
    private readonly HashSet<(string Token, Guid TransactionId)> _cancelling = [];

    // The messages that a scheduler released and has not relayed, by token, each with the newest
    // report of the scheduler and the last failure.
    private readonly Dictionary<string, HarnessEvent> _released = [];

    // The lost outcomes of what was scheduled or cancelled, by the token and the transaction.
    private readonly Dictionary<(string Token, Guid TransactionId), HarnessEvent> _lostOutcomes =
        [];
    private readonly HashSet<string> _endedTokens = [];
    private readonly HashSet<string> _cancelledTokens = [];
    private readonly HashSet<DeliveryKey> _startedDeliveries = [];
    // The deliveries that wait in their pipeline, each with the report that says until when.
    private readonly Dictionary<DeliveryKey, HarnessEvent> _waiting = [];

    // The outbox rows that bus calls staged, each with the event that describes its message.
    private readonly Dictionary<Guid, HarnessEvent> _staged = [];

    // The committed rows, each with the last failure of its relay.
    private readonly Dictionary<Guid, HarnessEvent> _committed = [];

    private readonly Dictionary<Guid, HarnessEvent> _unknown = [];
    private readonly HashSet<Guid> _relayed = [];

    // The redeliveries of the harness that have not ended, by their delivery id.
    private readonly Dictionary<string, HarnessEvent> _redeliveries = [];

    // The deliveries whose handler sent a request, by the message id of that request.
    private readonly Dictionary<string, (DeliveryKey Delivery, Func<bool> IsAwaited)>
        _requesters = [];

    // The requests that get no answer, each with the time at which its caller gives up.
    private readonly Dictionary<string, DateTimeOffset> _unanswered = [];

    /// <summary>
    /// Counts a redelivery as work until <see cref="EndRedelivery"/>.
    /// </summary>
    public void StartRedelivery(HarnessEvent item) => _redeliveries[item.DeliveryId!] = item;

    public void EndRedelivery(string deliveryId) => _redeliveries.Remove(deliveryId);

    /// <summary>
    /// Does not count a handler that waits for this request as work before the request is due.
    /// On the system clock the time out comes by itself, so the handler stays work.
    /// </summary>
    public void LeaveUnanswered(string requestId, DateTimeOffset due)
    {
        if (clock != TimeProvider.System)
        {
            _unanswered[requestId] = due;
        }
    }

    public void Account(HarnessEvent item)
    {
        switch (item.Stage)
        {
            case HarnessStage.DispatchStarted:
                _scopes[item.Work!] = item;
                if (item is
                    {
                        MessageId: { } requestId,
                        Requester: var (source, deliveryId, isAwaited)
                    })
                {
                    _requesters[requestId] = (new(source, deliveryId), isAwaited);
                }

                break;

            case HarnessStage.ReceiveStarted:
                _scopes[item.Work!] = item;
                Start(item);
                CompleteStarted(item.DeliveryId);
                break;

            case HarnessStage.DispatchEnded:
                _scopes.Remove(item.Work!);
                break;

            case HarnessStage.ReceiveEnded:
                _scopes.Remove(item.Work!);
                Resume(item);
                break;

            case HarnessStage.Delivery:
                AccountOutbox(item);
                AccountDelivery(item);
                break;
        }
    }

    // A redelivery has started once its receive scope opens.
    private void CompleteStarted(string? deliveryId)
    {
        if (deliveryId is not null && _redeliveries.TryGetValue(deliveryId, out var redelivery))
        {
            redelivery.Started?.TrySetResult();
        }
    }

    /// <summary>
    /// Forgets all work. The consumed queues stay, because the bus keeps running.
    /// </summary>
    public void Clear()
    {
        _scopes.Clear();
        _sends.Clear();
        _opened.Clear();
        _closed.Clear();
        _scheduled.Clear();
        _uncommitted.Clear();
        _cancelling.Clear();
        _released.Clear();
        _lostOutcomes.Clear();
        _endedTokens.Clear();
        _cancelledTokens.Clear();
        _startedDeliveries.Clear();
        _waiting.Clear();
        _staged.Clear();
        _committed.Clear();
        _unknown.Clear();
        _relayed.Clear();
        _redeliveries.Clear();
        _requesters.Clear();
        _unanswered.Clear();
    }

    /// <summary>
    /// Whether a copy of the message went to a queue. A message without an id has no copy.
    /// </summary>
    public bool HasCopy(string? messageId)
        => messageId is not null && _opened.Any(c => c.Value.MessageId == messageId);

    /// <summary>
    /// Whether a copy of the message went to a queue that the host consumes.
    /// </summary>
    public bool HasConsumedCopy(string? messageId) => HasConsumedCopy([this], messageId);

    /// <summary>
    /// Whether a copy of the message went to a queue that one of the hosts of the ledgers
    /// consumes.
    /// </summary>
    public static bool HasConsumedCopy(IReadOnlyList<WorkLedger> ledgers, string? messageId)
        => messageId is not null
            && ledgers
                .SelectMany(l => l._opened)
                .Any(
                    c => c.Value.MessageId == messageId
                        && ledgers.Any(l => l.Consumes(c.Key.Broker, c.Key.Address)));

    /// <summary>
    /// Whether the scheduled message of the token was cancelled.
    /// </summary>
    public bool IsCancelled(string token) => _cancelledTokens.Contains(token);

    /// <summary>
    /// Whether the host of the ledger consumes the queue that the copy went to.
    /// </summary>
    public bool Consumes(HarnessEvent copy) => Consumes(copy.Broker, copy.Address!);

    public bool Consumes(string? broker, string address)
        => _receivers.ContainsKey(new(broker, address));

    /// <summary>
    /// The work that has not finished in the hosts of the ledgers. The hosts are idle when the list
    /// is empty.
    /// </summary>
    public static IReadOnlyList<PendingWork> Pending(IReadOnlyList<WorkLedger> ledgers)
        => [.. PendingByLedger(ledgers).SelectMany(p => p)];

    /// <summary>
    /// The entries of <see cref="Pending"/>, as one list for each ledger that holds them.
    /// </summary>
    public static IReadOnlyList<PendingWork>[] PendingByLedger(IReadOnlyList<WorkLedger> ledgers)
    {
        var closed = ledgers.SelectMany(l => l._closed).ToHashSet();
        var endedTokens = ledgers.SelectMany(l => l._endedTokens).ToHashSet();
        var cancelledTokens = ledgers.SelectMany(l => l._cancelledTokens).ToHashSet();
        var started = ledgers.SelectMany(l => l._startedDeliveries).ToHashSet();
        var queuedTokens = ledgers
            .SelectMany(l => l._opened.Values)
            .Select(c => c.Token)
            .ToHashSet();
        var consumed = ledgers.SelectMany(l => l._receivers.Keys).ToHashSet();
        var unanswered = Unanswered(ledgers);
        var parked = ledgers
            .SelectMany(l => l.Waits(unanswered))
            .Select(w => w.Delivery)
            .ToHashSet();
        var relayed = ledgers.SelectMany(l => l._relayed).ToHashSet();
        var released = ledgers.SelectMany(l => l._released.Keys).ToHashSet();
        var scheduleEvents = ScheduleEvents(ledgers);
        var byLedger = new IReadOnlyList<PendingWork>[ledgers.Count];

        for (var i = 0; i < ledgers.Count; i++)
        {
            var ledger = ledgers[i];
            var pending = new List<PendingWork>();

            foreach (var scope in ledger._scopes.Values)
            {
                if (scope.Stage == HarnessStage.DispatchStarted)
                {
                    pending.Add(new(PendingWorkKind.Dispatch, scope));
                }
                else if (scope is not { Source: { } source, DeliveryId: { } id }
                    || !parked.Contains(new(source, id)))
                {
                    pending.Add(new(PendingWorkKind.Receive, scope));
                }
            }

            foreach (var send in ledger._sends.Values)
            {
                pending.Add(new(PendingWorkKind.Send, send));
            }

            foreach (var (key, copy) in ledger._opened)
            {
                if (!closed.Contains(key)
                    && consumed.Contains(new(key.Broker, key.Address))
                    && !parked.Contains(new(key.Address, key.DeliveryId))
                    && (copy.Token is not { } token
                        || (!endedTokens.Contains(token)
                            // A cancel cannot take back a copy whose delivery has started.
                            && (!cancelledTokens.Contains(token)
                                || started.Contains(new(key.Address, key.DeliveryId)))))
                    && ledger.IsDue(copy))
                {
                    pending.Add(new(PendingWorkKind.QueuedCopy, copy));
                }
            }

            foreach (var (token, scheduled) in ledger._scheduled)
            {
                if (!endedTokens.Contains(token)
                    && !cancelledTokens.Contains(token)
                    && !queuedTokens.Contains(token)
                    && !released.Contains(token)
                    && ledger.IsDue(scheduled))
                {
                    pending.Add(new(PendingWorkKind.Scheduled, scheduled));
                }
            }

            // A released message is due, whatever is known about its scheduling.
            foreach (var (token, report) in ledger._released)
            {
                if (!endedTokens.Contains(token) && !cancelledTokens.Contains(token))
                {
                    pending.Add(
                        new(PendingWorkKind.Scheduled, Described(scheduleEvents, token, report)));
                }
            }

            var held = ledger.HeldTransactions(relayed);

            foreach (var (row, committed) in ledger._committed)
            {
                if (!relayed.Contains(row) && ledger.RelayDue(committed, held) is null)
                {
                    pending.Add(new(PendingWorkKind.Outbox, committed));
                }
            }

            foreach (var (deliveryId, redelivery) in ledger._redeliveries)
            {
                // While its receive scope is open, the scope stands for the redelivery. Before
                // that and after it, an exception can still leave the pipeline.
                if (!ledger._scopes.Values.Any(s => s.DeliveryId == deliveryId))
                {
                    pending.Add(new(PendingWorkKind.Redelivery, redelivery));
                }
            }

            byLedger[i] = pending;
        }

        return byLedger;
    }

    /// <summary>
    /// The messages in the hosts of the ledgers that wait for a time that the clock of their host
    /// has not reached. None of them is pending work.
    /// </summary>
    public static IReadOnlyList<ParkedWork> Parked(IReadOnlyList<WorkLedger> ledgers)
        => [.. ParkedByLedger(ledgers).SelectMany(p => p)];

    /// <summary>
    /// The entries of <see cref="Parked(IReadOnlyList{WorkLedger})"/>, as one list for each ledger
    /// that holds them.
    /// </summary>
    public static IReadOnlyList<ParkedWork>[] ParkedByLedger(IReadOnlyList<WorkLedger> ledgers)
    {
        var endedTokens = ledgers.SelectMany(l => l._endedTokens).ToHashSet();
        var cancelledTokens = ledgers.SelectMany(l => l._cancelledTokens).ToHashSet();
        var relayed = ledgers.SelectMany(l => l._relayed).ToHashSet();
        var released = ledgers.SelectMany(l => l._released.Keys).ToHashSet();
        var unanswered = Unanswered(ledgers);
        var byLedger = new IReadOnlyList<ParkedWork>[ledgers.Count];

        for (var i = 0; i < ledgers.Count; i++)
        {
            var ledger = ledgers[i];
            var parked = new List<ParkedWork>();

            foreach (var wait in ledger.Waits(unanswered))
            {
                // A request that outlives its delivery holds back nothing.
                if (EventOf(ledgers, wait) is { } item)
                {
                    parked.Add(new(wait.Kind, item, wait.Due, wait.Delivery.Address));
                }
            }

            foreach (var (token, scheduled) in ledger._scheduled)
            {
                if (!endedTokens.Contains(token)
                    && !cancelledTokens.Contains(token)
                    && !released.Contains(token)
                    && !ledger.IsDue(scheduled))
                {
                    parked.Add(new(scheduled.Parked, scheduled, scheduled.DueTime!.Value, null));
                }
            }

            var held = ledger.HeldTransactions(relayed);

            foreach (var (row, committed) in ledger._committed)
            {
                if (!relayed.Contains(row) && ledger.RelayDue(committed, held) is { } due)
                {
                    parked.Add(new(ParkedDeliveryKind.OutboxRelay, committed, due, null));
                }
            }

            byLedger[i] = parked;
        }

        return byLedger;
    }

    /// <summary>
    /// For hosts that are idle together: forgets the copies, schedules and outbox rows that have
    /// finished, and tells each ledger which of its requests get no answer. A later
    /// <see cref="Clear"/> of one ledger then brings back no work of another.
    /// </summary>
    public static void Settle(IReadOnlyList<WorkLedger> ledgers)
    {
        var closed = ledgers.SelectMany(l => l._closed).ToHashSet();
        var endedTokens = ledgers.SelectMany(l => l._endedTokens).ToHashSet();
        var cancelledTokens = ledgers.SelectMany(l => l._cancelledTokens).ToHashSet();
        var started = ledgers.SelectMany(l => l._startedDeliveries).ToHashSet();
        var relayed = ledgers.SelectMany(l => l._relayed).ToHashSet();
        var unanswered = Unanswered(ledgers);

        var finished = ledgers
            .SelectMany(l => l._opened)
            .Where(
                c => closed.Contains(c.Key)
                    || (c.Value.Token is { } token
                        && (endedTokens.Contains(token)
                            || (cancelledTokens.Contains(token)
                                && !started.Contains(new(c.Key.Address, c.Key.DeliveryId))))))
            .ToList();

        foreach (var ledger in ledgers)
        {
            foreach (var (key, _) in finished)
            {
                ledger._opened.Remove(key);
            }
        }

        // One schedule can have a copy in more than one queue.
        var queuedTokens = ledgers
            .SelectMany(l => l._opened.Values)
            .Select(c => c.Token)
            .ToHashSet();
        var finishedTokens = finished
            .Select(c => c.Value.Token)
            .OfType<string>()
            .Where(t => !queuedTokens.Contains(t))
            .Concat(endedTokens)
            .Concat(cancelledTokens)
            .ToList();

        foreach (var ledger in ledgers)
        {
            foreach (var token in finishedTokens)
            {
                ledger._scheduled.Remove(token);
                ledger._uncommitted.Remove(token);
                ledger._released.Remove(token);

                foreach (var key in ledger._lostOutcomes.Keys.Where(k => k.Token == token))
                {
                    ledger._lostOutcomes.Remove(key);
                }
            }

            foreach (var row in relayed)
            {
                ledger._committed.Remove(row);
                ledger._unknown.Remove(row);
            }

            foreach (var requestId in ledger._requesters.Keys)
            {
                foreach (var due in unanswered[requestId])
                {
                    ledger._unanswered[requestId] = due;
                }
            }
        }
    }

    /// <summary>
    /// The outbox rows and scheduled messages of which nobody can tell whether they will be sent,
    /// each with an event that describes its message and the failure that said so. The event of a
    /// lost cancellation has the kind of a cancellation.
    /// </summary>
    public static IReadOnlyList<HarnessEvent> Unknown(IReadOnlyList<WorkLedger> ledgers)
    {
        var relayed = ledgers.SelectMany(l => l._relayed).ToHashSet();
        var endedTokens = ledgers.SelectMany(l => l._endedTokens).ToHashSet();
        var cancelledTokens = ledgers.SelectMany(l => l._cancelledTokens).ToHashSet();
        var scheduleEvents = ScheduleEvents(ledgers);

        return
        [
            .. ledgers
                .SelectMany(l => l._unknown)
                .Where(u => !relayed.Contains(u.Key))
                .Select(u => u.Value),
            .. ledgers
                .SelectMany(
                    l => l._lostOutcomes.Select(
                        o => (
                            o.Key.Token,
                            IsCancellation: l._cancelling.Contains(o.Key) && !l.Schedules(o.Key),
                            Report: o.Value)))
                .Where(
                    o => !endedTokens.Contains(o.Token) && !cancelledTokens.Contains(o.Token))
                // A token is listed once, and a lost scheduling comes before a lost cancellation.
                .OrderBy(o => o.IsCancellation)
                .DistinctBy(o => o.Token)
                .Select(
                    o =>
                    {
                        var described = Described(scheduleEvents, o.Token, o.Report);
                        return o.IsCancellation
                            ? described with { Delivery = MessageDeliveryKind.ScheduleCancelled }
                            : described;
                    })
        ];
    }

    private static ILookup<string, HarnessEvent> ScheduleEvents(IReadOnlyList<WorkLedger> ledgers)
        => ledgers
            .SelectMany(l => l._scheduled.Concat(l._uncommitted))
            .ToLookup(s => s.Key, s => s.Value);

    // A report about a token says nothing about its message, which the scheduling does. A message
    // that was scheduled before the last reset, or elsewhere, has only the report.
    private static HarnessEvent Described(
        ILookup<string, HarnessEvent> scheduleEvents,
        string token,
        HarnessEvent report)
        => scheduleEvents[token].FirstOrDefault() is { } scheduling
            ? scheduling with { Exception = report.Exception }
            : report;

    private static ILookup<string, DateTimeOffset> Unanswered(IReadOnlyList<WorkLedger> ledgers)
        => ledgers.SelectMany(l => l._unanswered).ToLookup(u => u.Key, u => u.Value);

    // The report of a wait says which message waits, unless it has no envelope. A copy in a queue
    // or the receive scope of the delivery says it then.
    private static HarnessEvent? EventOf(IReadOnlyList<WorkLedger> ledgers, Wait wait)
    {
        if (wait.Report is { Envelope: not null } report)
        {
            return report;
        }

        var (address, deliveryId) = wait.Delivery;

        return ledgers
            .SelectMany(l => l._opened)
            .Where(c => c.Key.Address == address && c.Key.DeliveryId == deliveryId)
            .Select(c => c.Value)
            .Concat(
                ledgers
                    .SelectMany(l => l._scopes.Values)
                    .Where(s => s.Source == address && s.DeliveryId == deliveryId))
            .FirstOrDefault()
            ?? wait.Report;
    }

    // The deliveries that only a later time on the clock lets go on: those that wait in their
    // pipeline, and those whose handler waits for a request that gets no answer.
    private IEnumerable<Wait> Waits(ILookup<string, DateTimeOffset> unanswered)
    {
        foreach (var (delivery, report) in _waiting)
        {
            if (!IsDue(report))
            {
                yield return new(delivery, report.Parked, report.DueTime!.Value, report);
            }
        }

        foreach (var (requestId, requester) in _requesters)
        {
            foreach (var due in unanswered[requestId])
            {
                if (due > clock.GetUtcNow() && requester.IsAwaited())
                {
                    yield return new(requester.Delivery, Kind: null, due, Report: null);
                }
            }
        }
    }

    // The transactions with a row that the relay tries again later, each with that time.
    private ILookup<Guid, DateTimeOffset> HeldTransactions(HashSet<Guid> relayed)
        => _committed
            .Where(c => !relayed.Contains(c.Key) && !IsDue(c.Value))
            .Where(c => c.Value.TransactionId is not null)
            .ToLookup(c => c.Value.TransactionId!.Value, c => c.Value.DueTime!.Value);

    // When the relay tries the row, or null when that can happen now. The relay sends the rows of
    // a transaction in order, so the rows behind one that failed wait with it.
    private DateTimeOffset? RelayDue(
        HarnessEvent committed,
        ILookup<Guid, DateTimeOffset> held)
    {
        if (!IsDue(committed))
        {
            return committed.DueTime;
        }

        return committed.TransactionId is { } transaction && held.Contains(transaction)
            ? held[transaction].Max()
            : null;
    }

    private void AccountOutbox(HarnessEvent item)
    {
        if (item.OutboxRowId is not { } row)
        {
            return;
        }

        switch (item.Delivery)
        {
            case MessageDeliveryKind.OutboxStaged:
                _staged[row] = item;
                break;

            case MessageDeliveryKind.OutboxCommitted:
                _unknown.Remove(row);
                if (_staged.TryGetValue(row, out var staged))
                {
                    // A relay can report a failure before the commit is reported.
                    _committed.TryAdd(row, staged);
                }

                break;

            case MessageDeliveryKind.OutboxRolledBack:
                _unknown.Remove(row);
                _committed.Remove(row);
                break;

            case MessageDeliveryKind.OutboxOutcomeUnknown:
                _committed.Remove(row);
                _unknown[row] = item;
                break;

            case MessageDeliveryKind.OutboxRelayed:
                _relayed.Add(row);
                break;

            // The relay read the row, so it is committed.
            case MessageDeliveryKind.OutboxRelayFailed:
                // The newest report of the relay counts. It can fail a row that it sent before,
                // when it could not remove the row. That send already showed the row as committed.
                if (_relayed.Remove(row))
                {
                    _unknown.Remove(row);
                }

                var failed = _committed.GetValueOrDefault(row)
                    ?? _staged.GetValueOrDefault(row)
                    ?? item;
                _committed[row] = failed with
                {
                    Exception = item.Exception,
                    // On the system clock the retry comes by itself, so the row stays pending.
                    DueTime = item.Parked is not null && clock != TimeProvider.System
                        ? item.DueTime
                        : null
                };
                break;
        }
    }

    private void AccountDelivery(HarnessEvent item)
    {
        switch (item.Delivery)
        {
            case MessageDeliveryKind.ReceiverStarted when item.Address is { } address:
                var started = new QueueKey(item.Broker, address);
                _receivers[started] = _receivers.GetValueOrDefault(started) + 1;
                break;

            case MessageDeliveryKind.ReceiverStopped when item.Address is { } address:
                var stopped = new QueueKey(item.Broker, address);
                if (_receivers.Remove(stopped, out var count) && count > 1)
                {
                    _receivers[stopped] = count - 1;
                }

                break;

            case MessageDeliveryKind.TransportSending when item.Work is { } sending:
                _sends[sending] = item;
                break;

            case MessageDeliveryKind.ScheduleReleased:
                KeepReleased(item);
                if (item.Work is { } releasing)
                {
                    _sends[releasing] = item;
                }

                break;

            case MessageDeliveryKind.ScheduleRelayFailed:
                KeepReleased(item);
                break;

            case MessageDeliveryKind.ScheduleRelayed:
                EndToken(item);
                break;

            case MessageDeliveryKind.TransportSent or MessageDeliveryKind.TransportFailed
                when item.Work is { } sent:
                _sends.Remove(sent);
                break;

            case MessageDeliveryKind.Enqueued
                when item is { Address: { } address, DeliveryId: { } id }:
                _opened[new(item.Broker, address, id)] = item;
                break;

            // A copy at its delivery limit stays in its queue and is not delivered again.
            case MessageDeliveryKind.Acknowledged
                or MessageDeliveryKind.SettlementSkipped
                or MessageDeliveryKind.DeliveryLimitReached
                when item is { Address: { } address, DeliveryId: { } id }:
                _closed.Add(new(item.Broker, address, id));
                break;

            case MessageDeliveryKind.Released or MessageDeliveryKind.SettlementFailed:
                Start(item);
                break;

            case MessageDeliveryKind.Discarded:
                EndToken(item);
                if (item is { Address: { } discardedAt, DeliveryId: { } discarded })
                {
                    _closed.Add(new(item.Broker, discardedAt, discarded));
                }

                break;

            case MessageDeliveryKind.Scheduled when item.Token is { Length: > 0 } token:
                (item.TransactionId is null ? _scheduled : _uncommitted)[token] = item;
                break;

            case MessageDeliveryKind.ScheduleCancelled when item.Token is { Length: > 0 } token:
                if (item.TransactionId is { } cancelling)
                {
                    _cancelling.Add((token, cancelling));
                }
                else
                {
                    _cancelledTokens.Add(token);
                }

                break;

            case MessageDeliveryKind.ScheduleCommitted
                or MessageDeliveryKind.ScheduleRolledBack
                or MessageDeliveryKind.ScheduleOutcomeUnknown
                when item is { Token: { } token, TransactionId: { } transaction }:
                AccountScheduleOutcome(item, token, transaction);
                break;

            case MessageDeliveryKind.Retrying
                or MessageDeliveryKind.CircuitOpen
                or MessageDeliveryKind.BatchWaiting
                when item is { Parked: not null, Source: { } source, DeliveryId: { } id }
                // On the system clock the wait ends by itself, so the delivery stays pending.
                && clock != TimeProvider.System:
                _waiting[new(source, id)] = item;
                break;

            case MessageDeliveryKind.AttemptStarted:
                Resume(item);
                break;
        }
    }

    // The outcome is that of the scheduling when the transaction scheduled the message, also when
    // it cancelled it too, and else that of the cancellation.
    private void AccountScheduleOutcome(HarnessEvent item, string token, Guid transaction)
    {
        var key = (token, transaction);

        if (item.Delivery == MessageDeliveryKind.ScheduleOutcomeUnknown)
        {
            // A newer outcome of the transaction can follow, so what it did is kept.
            _lostOutcomes[key] = item;
            return;
        }

        _lostOutcomes.Remove(key);
        var isCancellation = _cancelling.Remove(key);
        var isCommitted = item.Delivery == MessageDeliveryKind.ScheduleCommitted;

        if (Schedules(key))
        {
            if (isCommitted)
            {
                _scheduled[token] = _uncommitted[token];
            }

            _uncommitted.Remove(token);
        }
        else if (isCancellation && isCommitted)
        {
            _cancelledTokens.Add(token);
        }
    }

    private bool Schedules((string Token, Guid TransactionId) key)
        => _uncommitted.TryGetValue(key.Token, out var scheduling)
            && scheduling.TransactionId == key.TransactionId;

    private void KeepReleased(HarnessEvent item)
    {
        if (item.Token is { Length: > 0 } token)
        {
            // The last failure stays while the scheduler tries again.
            _released[token] = item with
            {
                Exception = item.Exception ?? _released.GetValueOrDefault(token)?.Exception
            };
        }
    }

    private void EndToken(HarnessEvent item)
    {
        if (item.Token is { Length: > 0 } token)
        {
            _endedTokens.Add(token);
        }
    }

    private void Start(HarnessEvent item)
    {
        // A receive context names its queue as the source, a transport settlement as the address.
        if (item.DeliveryId is { } id && (item.Source ?? item.Address) is { } queue)
        {
            _startedDeliveries.Add(new(queue, id));
        }
    }

    private void Resume(HarnessEvent item)
    {
        if (item is { Source: { } source, DeliveryId: { } id })
        {
            var delivery = new DeliveryKey(source, id);
            _waiting.Remove(delivery);

            // The handler has ended or starts again, so it does not wait for a request any more.
            foreach (var (requestId, requester) in _requesters)
            {
                if (requester.Delivery == delivery)
                {
                    _requesters.Remove(requestId);
                }
            }
        }
    }

    private bool IsDue(HarnessEvent item)
        => item.DueTime is not { } due || due <= clock.GetUtcNow();

    private readonly record struct CopyKey(string? Broker, string Address, string DeliveryId);

    private readonly record struct QueueKey(string? Broker, string Address);

    private readonly record struct DeliveryKey(string Address, string DeliveryId);

    private readonly record struct Wait(
        DeliveryKey Delivery,
        ParkedDeliveryKind? Kind,
        DateTimeOffset Due,
        HarnessEvent? Report);
}
