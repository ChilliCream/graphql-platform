namespace Mocha.Testing;

// The wait for a set of hosts, of which a single host is a set of one. The state of several
// recorders is read under all their locks, which are taken in the order the recorders were
// created in.
internal sealed partial class HarnessRecorder
{
    private static int s_created;

    // The place of the lock of this recorder among the locks of all recorders.
    private readonly int _lockOrder = Interlocked.Increment(ref s_created);

    /// <summary>
    /// Completes when the host has no pending work. Fails for a request that nothing can answer,
    /// and for an outbox row or a scheduled message with an unknown outcome, and with the list of
    /// the pending work when the token is cancelled first. An idle host fails once for each failed
    /// redelivery.
    /// </summary>
    public Task WaitUntilIdleAsync(CancellationToken cancellationToken)
        => WaitUntilIdleAsync([this], [], cancellationToken);

    /// <summary>
    /// Completes when the hosts have no pending work at the same moment, and fails as the wait for
    /// one host does. A message in a queue that any of them consumes is pending work.
    /// </summary>
    /// <param name="hosts">The recorders of the hosts, each once.</param>
    /// <param name="names">
    /// The names of the hosts in the same order, which texts use when there are several hosts.
    /// </param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    public static async Task WaitUntilIdleAsync(
        HarnessRecorder[] hosts,
        string[] names,
        CancellationToken cancellationToken)
    {
        var waiter = new Waiter(hosts, names);

        await WaitForNoPendingWorkAsync(waiter, cancellationToken).ConfigureAwait(false);

        using (waiter.Lock())
        {
            foreach (var host in hosts)
            {
                // The wait that throws it has read it.
                if (host._failedRedeliveries.TryDequeue(out var failed))
                {
                    throw host.RedeliveryFailure(failed);
                }
            }
        }
    }

    private static async Task WaitForNoPendingWorkAsync(
        Waiter waiter,
        CancellationToken cancellationToken)
    {
        using (waiter.Lock())
        {
            if (WaitFailure(waiter.Hosts, waiter.Names) is { } failure)
            {
                throw failure;
            }

            if (Pending(waiter.Hosts).Count == 0)
            {
                Settle(waiter.Hosts);
                return;
            }

            foreach (var host in waiter.Hosts)
            {
                host._waiters.Add(waiter);
            }
        }

        try
        {
            await waiter.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            string busy;

            using (waiter.Lock())
            {
                if (WaitFailure(waiter.Hosts, waiter.Names) is { } failure)
                {
                    throw failure;
                }

                var pending = Pending(waiter.Hosts);

                // The last work can finish between the cancellation and this lock.
                if (pending.Count == 0)
                {
                    Settle(waiter.Hosts);
                    return;
                }

                busy = RenderBusy(waiter.Hosts, waiter.Names);
            }

            throw ThrowHelper.WaitCancelled(busy, cancellationToken);
        }
        finally
        {
            using (waiter.Lock())
            {
                Remove(waiter);
            }
        }
    }

    // Called under the lock of this recorder, after a change. A wait for this host alone ends at
    // once. A wait for several hosts needs their locks too, so it is returned, to be checked
    // after this lock is released.
    private Waiter[] CheckWaits()
    {
        if (_waiters.Count == 0)
        {
            return [];
        }

        var joint = new List<Waiter>();

        foreach (var waiter in _waiters.ToArray())
        {
            if (waiter.Hosts.Length == 1)
            {
                TryEnd(waiter);
            }
            else
            {
                joint.Add(waiter);
            }
        }

        return [.. joint];
    }

    private static void Check(Waiter[] waiters)
    {
        foreach (var waiter in waiters)
        {
            using (waiter.Lock())
            {
                TryEnd(waiter);
            }
        }
    }

    // Called under the locks of all hosts of the wait.
    private static void TryEnd(Waiter waiter)
    {
        // Another event can have ended the wait, or its caller has given up.
        if (!waiter.Hosts[0]._waiters.Contains(waiter))
        {
            return;
        }

        var failure = WaitFailure(waiter.Hosts, waiter.Names);

        if (failure is null && Pending(waiter.Hosts).Count > 0)
        {
            return;
        }

        Remove(waiter);

        // The continuations run on the thread pool, so no code of the caller runs under a lock.
        if (failure is null)
        {
            Settle(waiter.Hosts);
            waiter.Completion.SetResult();
        }
        else
        {
            waiter.Completion.SetException(failure);
        }
    }

    // Called under the locks of the hosts, which are idle and have no request that nothing can
    // answer. Both harnesses are reset one after the other, so what one host knows about the work
    // of another must not be needed after its reset.
    private static void Settle(HarnessRecorder[] hosts)
    {
        var ledgers = Ledgers(hosts);
        WorkLedger.Settle(ledgers);

        foreach (var host in hosts)
        {
            // A scheduled request that is not due yet is judged later.
            host._candidates.RemoveAll(
                c => !host.IsForLater(c.Request) || IsCancelled(ledgers, c.Request));
        }
    }

    // A scheduled request can still be answered until it is due.
    private bool IsForLater(UnansweredRequest request)
        => request.Event.Envelope?.ScheduledTime is { } due && due > _clock.GetUtcNow();

    // A cancelled request is never sent, so nothing has to answer it.
    private static bool IsCancelled(WorkLedger[] ledgers, UnansweredRequest request)
        => request.Event.Token is { } token && ledgers.Any(l => l.IsCancelled(token));

    private static void Remove(Waiter waiter)
    {
        foreach (var host in waiter.Hosts)
        {
            host._waiters.Remove(waiter);
        }
    }

    private static IReadOnlyList<PendingWork> Pending(HarnessRecorder[] hosts)
        => WorkLedger.Pending(Ledgers(hosts));

    private static WorkLedger[] Ledgers(HarnessRecorder[] hosts)
        => Array.ConvertAll(hosts, h => h._ledger);

    private static MessageBusTestHarnessException? WaitFailure(
        HarnessRecorder[] hosts,
        string[] names)
        => Verdict(hosts) is { } unanswered
            ? NothingAnswers(unanswered, hosts, names)
            : UnknownOutcome(hosts, "harness.WaitUntilIdleAsync");

    private static MessageBusTestHarnessException NothingAnswers(
        UnansweredRequest request,
        HarnessRecorder[] hosts,
        string[] names)
    {
        // A host that only received the request does not know who sent it.
        var message = request.Message.IsReceived
            ? HarnessTree
                .Describe(Array.ConvertAll(hosts, h => h._tree), request.Event)
                .Message
            : request.Message;

        return ThrowHelper.NothingAnswers(
            message.Type,
            message.Sender,
            hosts.Length > 1 ? names : [request.Host]);
    }

    // A parked message can hold back pending work: a queued message waits for a place of its
    // endpoint, and an outbox row can wait for a parked relay with its ordering key. So the text
    // of a busy host names those parked messages too.
    private static string RenderBusy(HarnessRecorder[] hosts, string[] names)
    {
        var ledgers = Ledgers(hosts);
        var pending = WorkLedger.PendingByLedger(ledgers);
        var parked = WorkLedger.ParkedByLedger(ledgers);
        var queued = pending
            .SelectMany(p => p)
            .Where(p => p.Kind == PendingWorkKind.QueuedCopy)
            .Select(p => (p.Event.Broker, Address: p.Event.Address!))
            .ToHashSet();
        var hasRow = pending.Any(p => p.Any(w => w.Kind == PendingWorkKind.Outbox));

        // A queued message is work of the host that consumes its queue, whoever sent it.
        var listed = pending
            .SelectMany(
                (work, sender) => work.Select(
                    p => (
                        Host: p.Kind == PendingWorkKind.QueuedCopy
                            ? Array.FindIndex(ledgers, l => l.Consumes(p.Event))
                            : sender,
                        Work: p)))
            .ToLookup(p => p.Host, p => p.Work);

        var work = hosts
            .Select(
                (host, i) => new HarnessTree.HostWork(
                    host._tree,
                    hosts.Length > 1 ? names[i] : null,
                    [.. listed[i]],
                    [
                        .. parked[i].Where(
                            p => (hasRow && p.Kind == ParkedDeliveryKind.OutboxRelay)
                                || queued.Any(
                                    q => q.Address == p.Queue
                                        && ledgers[i].Consumes(q.Broker, q.Address)))
                    ]))
            .ToArray();

        return HarnessTree.Render(work, hosts[0]._clock.GetUtcNow());
    }

    // A candidate becomes the verdict only when a wait fails for it, and the verdict stays.
    private static UnansweredRequest? Verdict(HarnessRecorder[] hosts)
    {
        foreach (var host in hosts)
        {
            if (host._unanswered is { } verdict)
            {
                return verdict;
            }
        }

        var ledgers = Ledgers(hosts);

        foreach (var host in hosts)
        {
            // Another of the hosts can consume the queue of the request, and can skip it there.
            foreach (var (messageId, request) in host._candidates)
            {
                if (!host.IsForLater(request)
                    && !IsCancelled(ledgers, request)
                    && (!WorkLedger.HasConsumedCopy(ledgers, messageId)
                        || hosts.Any(h => h._skipped.Contains(messageId))))
                {
                    return host._unanswered = request;
                }
            }
        }

        return null;
    }

    private static MessageBusTestHarnessException? UnknownOutcome(
        HarnessRecorder[] hosts,
        string call)
    {
        var unknown = WorkLedger.Unknown(Ledgers(hosts));

        if (unknown.Count == 0)
        {
            return null;
        }

        var trees = Array.ConvertAll(hosts, h => h._tree);

        return ThrowHelper.OutcomeUnknown(
            call,
            unknown
                .Select(e => (Described: HarnessTree.Describe(trees, e), Event: e))
                .OrderBy(row => row.Described.Tree)
                .ThenBy(row => row.Described.Message.Order)
                // A message with a token is a scheduled one, which its transaction scheduled or
                // only cancelled, whatever the call was.
                .Select(
                    row => (
                        row.Event switch
                        {
                            { Token: null } => row.Described.Message,
                            { Delivery: MessageDeliveryKind.ScheduleCancelled } =>
                                row.Described.Message with { Verb = HarnessTree.CancelledVerb },
                            _ => row.Described.Message with { Verb = HarnessTree.ScheduledVerb }
                        },
                        row.Event.Exception)),
            unknown.Count == 1 ? unknown[0].Exception : null);
    }

    /// <summary>
    /// One running wait, which each of its hosts holds.
    /// </summary>
    private sealed class Waiter(HarnessRecorder[] hosts, string[] names)
    {
        private readonly HarnessRecorder[] _inLockOrder = [.. hosts.OrderBy(h => h._lockOrder)];

        /// <summary>
        /// The recorders of the hosts, in the order the caller gave them.
        /// </summary>
        public HarnessRecorder[] Hosts => hosts;

        public string[] Names => names;

        public TaskCompletionSource Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Locks Lock() => new(_inLockOrder);
    }

    /// <summary>
    /// Holds the locks of several recorders until it is disposed.
    /// </summary>
    private readonly struct Locks : IDisposable
    {
        private readonly HarnessRecorder[] _locked;

        public Locks(HarnessRecorder[] inLockOrder)
        {
            _locked = inLockOrder;

            foreach (var recorder in _locked)
            {
                Monitor.Enter(recorder._sync);
            }
        }

        public void Dispose()
        {
            for (var i = _locked.Length - 1; i >= 0; i--)
            {
                Monitor.Exit(_locked[i]._sync);
            }
        }
    }
}
