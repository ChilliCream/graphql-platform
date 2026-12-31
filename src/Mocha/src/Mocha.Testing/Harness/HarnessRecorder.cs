namespace Mocha.Testing;

/// <summary>
/// The shared state of the harness of one host.
/// </summary>
// The runtime resolves its listeners while it is built, so neither the listener nor the recorder
// can depend on it.
internal sealed class HarnessRecorder(TimeProvider? clock = null)
{
    private readonly object _sync = new();
    private readonly WorkLedger _ledger = new(clock ?? TimeProvider.System);
    private readonly HarnessTree _tree = new();
    private readonly OutgoingLog _outgoing = new();
    private readonly AttemptLog _attempts = new();
    private readonly List<TaskCompletionSource> _waiters = [];
    private readonly List<(string? MessageId, UnansweredRequest Request)> _candidates = [];
    private UnansweredRequest? _unanswered;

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
        (TaskCompletionSource Waiter, MessageBusTestHarnessException? Failure)[] ended;

        lock (_sync)
        {
            _ledger.Account(item);
            _tree.Observe(item);
            _outgoing.Observe(item);
            _attempts.Observe(item);
            // A receiver that started since the send makes the copy count as pending.
            _candidates.RemoveAll(c => _ledger.HasConsumedCopy(c.MessageId));
            JudgeRequest(item);

            if (_waiters.Count == 0)
            {
                return;
            }

            if (WaitFailure() is null && PendingCore().Count > 0)
            {
                return;
            }

            // Each waiter gets an exception of its own.
            ended = [.. _waiters.Select(w => (w, WaitFailure()))];
            _waiters.Clear();
        }

        foreach (var (waiter, failure) in ended)
        {
            if (failure is null)
            {
                waiter.SetResult();
            }
            else
            {
                waiter.SetException(failure);
            }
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
    /// The pending work as a text, which is empty when the host has none.
    /// </summary>
    public string RenderPending()
    {
        lock (_sync)
        {
            return _tree.Render(PendingCore());
        }
    }

    /// <summary>
    /// Forgets everything recorded and completes the running waits. The consumed queues stay.
    /// </summary>
    public void Clear()
    {
        TaskCompletionSource[] ended;

        lock (_sync)
        {
            _ledger.Clear();
            _tree.Clear();
            _outgoing.Clear();
            _attempts.Clear();
            _candidates.Clear();
            _unanswered = null;
            ended = [.. _waiters];
            _waiters.Clear();
        }

        foreach (var waiter in ended)
        {
            waiter.SetResult();
        }
    }

    /// <summary>
    /// The messages of one outgoing list. Fails while the outcome of an outbox row is unknown, and
    /// with the list of the pending work while the host has some.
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
    /// The entries of one list of attempts or dead letters. Fails while the outcome of an outbox
    /// row is unknown, and with the list of the pending work while the host has some.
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
    /// The entries of a list of failures or dead letters. The call reads the failures recorded so
    /// far whose message it covers. A call that fails reads nothing.
    /// </summary>
    public AttemptEntry[] ReadFailures(AttemptKind kind, string call, Predicate<object?> covers)
    {
        // One lock, so that no failure is recorded between the list and the marks.
        lock (_sync)
        {
            var entries = Attempts(kind, call);
            _attempts.MarkRead(covers);
            return entries;
        }
    }

    /// <summary>
    /// Fails while the outcome of an outbox row is unknown or the host has pending work, and then,
    /// unless unread failures are allowed, for the failures that were not read. Changes nothing.
    /// </summary>
    public void Verify(bool unreadFailuresAllowed)
    {
        lock (_sync)
        {
            ThrowIfOutcomeUnknown("harness.Verify");

            var pending = PendingCore();
            if (pending.Count > 0)
            {
                throw ThrowHelper.EndedWhileBusy(_tree.Render(pending));
            }

            if (!unreadFailuresAllowed && _attempts.Unread() is { Length: > 0 } unread)
            {
                var failures = _tree.Render(unread);
                throw Array.Exists(unread, e => e.Kind == AttemptKind.Failed)
                    ? ThrowHelper.FailuresNotRead(failures)
                    : ThrowHelper.LostWithoutFailure(failures);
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

    /// <summary>
    /// Completes when the host has no pending work. Fails for a request that nothing can answer
    /// and for an outbox row with an unknown outcome, and with the list of the pending work when
    /// the token is cancelled first.
    /// </summary>
    public async Task WaitUntilIdleAsync(CancellationToken cancellationToken)
    {
        var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_sync)
        {
            ThrowIfWaitCannotSucceed();

            if (PendingCore().Count == 0)
            {
                return;
            }

            _waiters.Add(waiter);
        }

        try
        {
            await waiter.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            string busy;

            lock (_sync)
            {
                ThrowIfWaitCannotSucceed();
                var pending = PendingCore();

                // The last work can finish between the cancellation and this lock.
                if (pending.Count == 0)
                {
                    return;
                }

                busy = _tree.Render(pending);
            }

            throw ThrowHelper.WaitCancelled(busy, cancellationToken);
        }
        finally
        {
            lock (_sync)
            {
                _waiters.Remove(waiter);
            }
        }
    }

    private IReadOnlyList<PendingWork> PendingCore() => WorkLedger.Pending([_ledger]);

    private void ThrowIfBusy(string call)
    {
        ThrowIfOutcomeUnknown($"{call}()");

        var pending = PendingCore();
        if (pending.Count > 0)
        {
            throw ThrowHelper.ReadWhileBusy(call, _tree.Render(pending));
        }
    }

    private void ThrowIfWaitCannotSucceed()
    {
        if (WaitFailure() is { } failure)
        {
            throw failure;
        }
    }

    private MessageBusTestHarnessException? WaitFailure()
        => Verdict() is { } unanswered
            ? ThrowHelper.NothingAnswers(unanswered)
            : UnknownOutcome("harness.WaitUntilIdleAsync");

    private void ThrowIfOutcomeUnknown(string call)
    {
        if (UnknownOutcome(call) is { } failure)
        {
            throw failure;
        }
    }

    private MessageBusTestHarnessException? UnknownOutcome(string call)
    {
        var unknown = WorkLedger.Unknown([_ledger]);

        if (unknown.Count == 0)
        {
            return null;
        }

        return ThrowHelper.OutcomeUnknown(
            call,
            unknown
                .Select(e => (Message: _tree.MessageOf(e), Cause: e.Exception))
                .OrderBy(row => row.Message.Order),
            unknown.Count == 1 ? unknown[0].Exception : null);
    }

    // A candidate becomes the verdict only when a wait fails for it, and the verdict stays.
    private UnansweredRequest? Verdict()
        => _unanswered ??= _candidates.Count > 0 ? _candidates[0].Request : null;

    private void JudgeRequest(HarnessEvent item)
    {
        if (item.Envelope?.Headers?.GetMessageKind() != MessageKind.Request)
        {
            return;
        }

        switch (item.Delivery)
        {
            case MessageDeliveryKind.Skipped:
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
    {
        var message = _tree.MessageOf(item);
        var host = item.Host!;

        return new UnansweredRequest(
            message.Type,
            message.Sender,
            host.ServiceName ?? host.AssemblyName ?? host.InstanceId.ToString());
    }
}

/// <summary>
/// A request that nothing in the host can answer.
/// </summary>
internal sealed record UnansweredRequest(string Type, string? Sender, string Host);
