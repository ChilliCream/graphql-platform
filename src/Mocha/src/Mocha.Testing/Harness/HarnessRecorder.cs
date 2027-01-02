using Mocha.Middlewares;

namespace Mocha.Testing;

/// <summary>
/// The shared state of the harness of one host.
/// </summary>
// The runtime resolves its listeners while it is built, so neither the listener nor the recorder
// can depend on it.
internal sealed partial class HarnessRecorder(TimeProvider? clock = null)
{
    private readonly object _sync = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly WorkLedger _ledger = new(clock ?? TimeProvider.System);
    private readonly HarnessTree _tree = new();
    private readonly OutgoingLog _outgoing = new();
    private readonly AttemptLog _attempts = new();
    private readonly List<Waiter> _waiters = [];
    private readonly List<(string? MessageId, UnansweredRequest Request)> _candidates = [];

    // The messages that the host had no handler for, by their id.
    private readonly HashSet<string?> _skipped = [];
    private UnansweredRequest? _unanswered;

    // The redeliveries that failed with an exception that no wait has thrown yet.
    private readonly Queue<(HarnessEvent Redelivery, Exception Exception)> _failedRedeliveries = [];

    // Raised when the redeliveries that are running can no longer fail the test.
    private int _generation;

    /// <summary>
    /// The number of waits that have not been completed yet.
    /// </summary>
    public int WaiterCount
    {
        get
        {
            lock (_sync)
            {
                return _waiters.Count;
            }
        }
    }

    public void Record(HarnessEvent item)
    {
        Waiter[] joint;

        lock (_sync)
        {
            _ledger.Account(item);
            _tree.Observe(item);
            _outgoing.Observe(item);
            _attempts.Observe(item);
            // A receiver that started since the send makes the copy count as pending.
            _candidates.RemoveAll(c => _ledger.HasConsumedCopy(c.MessageId));
            JudgeRequest(item);
            joint = CheckWaits();
        }

        Check(joint);
    }

    /// <summary>
    /// Does not count a handler that waits for this request as work before the request is due.
    /// </summary>
    public void LeaveUnanswered(string requestId, DateTimeOffset due)
    {
        lock (_sync)
        {
            _ledger.LeaveUnanswered(requestId, due);
        }
    }

    /// <summary>
    /// Counts a redelivery as work until it is ended. Returns what
    /// <see cref="EndRedelivery"/> needs.
    /// </summary>
    public int StartRedelivery(HarnessEvent redelivery)
    {
        lock (_sync)
        {
            _ledger.StartRedelivery(redelivery);
            _tree.Observe(redelivery);
            return _generation;
        }
    }

    /// <summary>
    /// Ends a redelivery. Its exception is kept, unless <see cref="DiscardRedeliveries"/> or
    /// <see cref="Clear"/> was called since it started.
    /// </summary>
    public void EndRedelivery(HarnessEvent redelivery, int generation, Exception? exception)
    {
        Waiter[] joint;

        lock (_sync)
        {
            _ledger.EndRedelivery(redelivery.DeliveryId!);

            if (exception is not null && generation == _generation)
            {
                _failedRedeliveries.Enqueue((redelivery, exception));
            }

            joint = CheckWaits();
        }

        Check(joint);
    }

    /// <summary>
    /// Forgets the exceptions of the redeliveries, also of those that are still running.
    /// </summary>
    public void DiscardRedeliveries()
    {
        lock (_sync)
        {
            _generation++;
            _failedRedeliveries.Clear();
        }
    }

    public IReadOnlyList<PendingWork> Pending()
    {
        lock (_sync)
        {
            return PendingCore();
        }
    }

    /// <summary>
    /// The messages that wait for a time that the clock of the host has not reached.
    /// </summary>
    public IReadOnlyList<ParkedWork> Parked()
    {
        lock (_sync)
        {
            return WorkLedger.Parked([_ledger]);
        }
    }

    /// <summary>
    /// The parked messages as a text with their due times from the given time on, or a text that
    /// says that nothing is parked.
    /// </summary>
    public string RenderParked(DateTimeOffset now)
    {
        lock (_sync)
        {
            return _tree.Render(WorkLedger.Parked([_ledger]), now);
        }
    }

    /// <summary>
    /// The pending work as a text, which is empty when the host has none.
    /// </summary>
    public string RenderPending()
    {
        lock (_sync)
        {
            return RenderBusy([this], []);
        }
    }

    /// <summary>
    /// Forgets everything recorded and checks the running waits again. A wait for this host alone
    /// completes. The consumed queues stay.
    /// </summary>
    public void Clear()
    {
        Waiter[] joint;

        lock (_sync)
        {
            _ledger.Clear();
            _tree.Clear();
            _outgoing.Clear();
            _attempts.Clear();
            _candidates.Clear();
            _skipped.Clear();
            _unanswered = null;
            DiscardRedeliveries();
            joint = CheckWaits();
        }

        Check(joint);
    }

    /// <summary>
    /// The messages of one outgoing list. Fails while the outcome of an outbox row or a scheduled
    /// message is unknown, and with the list of the pending work while the host has some.
    /// </summary>
    public OutgoingMessage[] Outgoing(OutgoingKind kind, string call)
    {
        // One lock for the check and the read, so that no event is recorded between them.
        lock (_sync)
        {
            ThrowIfBusy(call);
            return _outgoing.Of(kind);
        }
    }

    /// <summary>
    /// The entries of one list of attempts, dead letters or skipped messages. Fails while the
    /// outcome of an outbox row or a scheduled message is unknown, and with the list of the
    /// pending work while the host has some.
    /// </summary>
    public AttemptEntry[] Attempts(AttemptKind kind, string call)
    {
        lock (_sync)
        {
            ThrowIfBusy(call);
            return _attempts.Of(kind);
        }
    }

    /// <summary>
    /// The saga steps to another state. Fails while the outcome of an outbox row or a scheduled
    /// message is unknown, and with the list of the pending work while the host has some.
    /// </summary>
    public RecordedTransition[] Transitions(string call)
    {
        lock (_sync)
        {
            ThrowIfBusy(call);
            return _attempts.Transitions();
        }
    }

    /// <summary>
    /// The entries of a list of failures, dead letters or skipped messages. The call reads what
    /// was recorded so far and whose message it covers: a list of skipped messages reads those,
    /// and the other lists read failures. A call that fails reads nothing.
    /// </summary>
    public AttemptEntry[] ReadAndMark(AttemptKind kind, string call, Predicate<object?> covers)
    {
        // One lock, so that nothing is recorded between the list and the marks.
        lock (_sync)
        {
            var entries = Attempts(kind, call);
            _attempts.MarkRead(kind, covers);
            return entries;
        }
    }

    /// <summary>
    /// Fails while the outcome of an outbox row or a scheduled message is unknown or the host has
    /// pending work, then for a failed redelivery, and then, unless unread failures are allowed,
    /// for the failures and the skipped messages that were not read. Changes nothing.
    /// </summary>
    public void Verify(bool unreadFailuresAllowed)
    {
        lock (_sync)
        {
            ThrowIfOutcomeUnknown("harness.Verify");

            var pending = PendingCore();
            if (pending.Count > 0)
            {
                throw ThrowHelper.EndedWhileBusy(RenderBusy([this], []));
            }

            ThrowIfRedeliveryFailed();

            if (!unreadFailuresAllowed)
            {
                ThrowIfNotRead();
            }
        }
    }

    /// <summary>
    /// Everything recorded so far as a text. It does not wait and reads no failure.
    /// </summary>
    public string Render()
    {
        lock (_sync)
        {
            return HarnessText.Render(_outgoing.All(), _attempts.All(), _tree);
        }
    }

    private IReadOnlyList<PendingWork> PendingCore() => WorkLedger.Pending([_ledger]);

    // The failures come first, and each of the two has its own text.
    private void ThrowIfNotRead()
    {
        var blocks = new List<string>();

        if (_attempts.Unread() is { Length: > 0 } failed)
        {
            var failures = _tree.Render(failed);
            blocks.Add(
                Array.Exists(failed, e => e.Kind == AttemptKind.Failed)
                    ? ThrowHelper.FailuresNotRead(failures)
                    : ThrowHelper.LostWithoutFailure(failures));
        }

        if (_attempts.UnreadSkipped() is { Length: > 0 } skipped)
        {
            blocks.Add(ThrowHelper.SkippedNotRead(_tree.Render(skipped)));
        }

        if (blocks.Count > 0)
        {
            throw ThrowHelper.NotRead(blocks);
        }
    }

    private void ThrowIfRedeliveryFailed()
    {
        if (_failedRedeliveries.TryPeek(out var failed))
        {
            throw RedeliveryFailure(failed);
        }
    }

    private MessageBusTestHarnessException RedeliveryFailure(
        (HarnessEvent Redelivery, Exception Exception) failed)
        => ThrowHelper.RedeliveryFailed(
            _tree.MessageOf(failed.Redelivery).Type,
            failed.Redelivery.Consumer!.Name,
            failed.Exception);

    private void ThrowIfBusy(string call)
    {
        ThrowIfOutcomeUnknown($"{call}()");

        var pending = PendingCore();
        if (pending.Count > 0)
        {
            throw ThrowHelper.ReadWhileBusy(call, RenderBusy([this], []));
        }

        ThrowIfRedeliveryFailed();
    }

    private void ThrowIfOutcomeUnknown(string call)
    {
        if (UnknownOutcome([this], call) is { } failure)
        {
            throw failure;
        }
    }

    private void JudgeRequest(HarnessEvent item)
    {
        // A copy that was moved to an error or skipped queue waits for no reply there.
        var isUnmatched = item.Delivery == MessageDeliveryKind.NoConsumerMatched
            && item.Endpoint?.Kind
                is not (ReceiveEndpointKind.Error or ReceiveEndpointKind.Skipped);

        // A host does not know that every message it skips is a request, but the sender does.
        if (isUnmatched)
        {
            _skipped.Add(item.MessageId);
        }

        // A sent request has the kind of a send in its envelope, which the tree knows better.
        if (item.Envelope?.Headers?.GetMessageKind() != MessageKind.Request
            && !_tree.MessageOf(item).IsRequest)
        {
            return;
        }

        switch (item.Delivery)
        {
            // A transport that holds a scheduled message itself reports no send for it. It reports
            // the copies first, and gives an empty token when it made none.
            case MessageDeliveryKind.Scheduled
                when (item.Token is { Length: 0 } || _ledger.HasCopy(item.MessageId))
                    && !_ledger.HasConsumedCopy(item.MessageId):
                _candidates.Add((item.MessageId, Unanswered(item)));
                break;

            case MessageDeliveryKind.NoConsumerMatched when isUnmatched:
                _unanswered ??= Unanswered(item);
                break;

            // Every copy is reported as enqueued before its send is reported as sent.
            case MessageDeliveryKind.TransportSent
                when !_ledger.HasConsumedCopy(item.MessageId):
                // The queue of a copy can still get a receiver.
                if (_ledger.HasCopy(item.MessageId))
                {
                    _candidates.Add((item.MessageId, Unanswered(item)));
                }
                else
                {
                    _unanswered ??= Unanswered(item);
                }

                break;
        }
    }

    private UnansweredRequest Unanswered(HarnessEvent item)
        => new(item, _tree.MessageOf(item), NameOf(item.Host!));

    /// <summary>
    /// The name of the host in a text.
    /// </summary>
    public static string NameOf(IHostInfo host)
        => host.ServiceName ?? host.AssemblyName ?? host.InstanceId.ToString();
}

/// <summary>
/// A request that nothing in its host can answer, with the event that showed it, the message as
/// that host knows it, and the name of that host.
/// </summary>
internal sealed record UnansweredRequest(
    HarnessEvent Event,
    HarnessTree.Message Message,
    string Host);
