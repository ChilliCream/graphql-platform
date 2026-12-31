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
    private readonly List<TaskCompletionSource> _waiters = [];
    private UnansweredRequest? _unanswered;

    public void Record(HarnessEvent item)
    {
        TaskCompletionSource[] waiters;
        UnansweredRequest? unanswered;

        lock (_sync)
        {
            _ledger.Account(item);
            _tree.Observe(item);

            if (_unanswered is null && IsUnanswerable(item))
            {
                _unanswered = Unanswered(item);
            }

            if (_waiters.Count == 0 || (_unanswered is null && PendingCore().Count > 0))
            {
                return;
            }

            waiters = [.. _waiters];
            unanswered = _unanswered;
            _waiters.Clear();
        }

        foreach (var waiter in waiters)
        {
            if (unanswered is null)
            {
                waiter.SetResult();
            }
            else
            {
                waiter.SetException(ThrowHelper.NothingAnswers(unanswered));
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
    /// Completes when the host has no pending work. Fails for a request that nothing can answer,
    /// and with the list of the pending work when the token is cancelled first.
    /// </summary>
    public async Task WaitUntilIdleAsync(CancellationToken cancellationToken)
    {
        var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_sync)
        {
            ThrowIfUnanswered();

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
                ThrowIfUnanswered();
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

    private void ThrowIfUnanswered()
    {
        if (_unanswered is not null)
        {
            throw ThrowHelper.NothingAnswers(_unanswered);
        }
    }

    // Every copy is reported as enqueued before its send is reported as sent.
    private bool IsUnanswerable(HarnessEvent item)
        => item.Envelope?.Headers?.GetMessageKind() == MessageKind.Request
            && item.Delivery switch
            {
                MessageDeliveryKind.TransportSent => !_ledger.HasConsumedCopy(item.MessageId),
                MessageDeliveryKind.Skipped => true,
                _ => false
            };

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
