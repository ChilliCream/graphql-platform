namespace Mocha;

/// <summary>
/// Buffers incoming messages and emits them as batches based on size or time thresholds.
/// A buffered message whose receive context is cancelled is left out of the next batch, and its
/// entry is cancelled.
/// </summary>
internal sealed class BatchCollector<TEvent> : IAsyncDisposable
{
    private readonly Func<MessageBatch<TEvent>, ValueTask> _onBatchReady;
    private readonly int _maxBatchSize;
    private readonly TimeSpan _batchTimeout;
    private readonly TimeProvider _timeProvider;
    private readonly MessageDeliveryObservers? _observers;
    private readonly Lock _sync = new();
    private readonly DelayedAction _delay;
    private List<BufferedEntry<TEvent>> _buffer = [];
    private DateTimeOffset _dueTime;
    private bool _disposed;

    public BatchCollector(
        BatchOptions options,
        Func<MessageBatch<TEvent>, ValueTask> onBatchReady,
        TimeProvider timeProvider,
        MessageDeliveryObservers? observers)
    {
        _onBatchReady = onBatchReady;
        _maxBatchSize = options.MaxBatchSize;
        _batchTimeout = options.BatchTimeout;
        _timeProvider = timeProvider;
        _observers = observers;
        _delay = new DelayedAction(options.BatchTimeout, timeProvider, OnDelayElapsed);
    }

    /// <summary>
    /// Adds a context to the buffer. If the buffer reaches <see cref="_maxBatchSize"/>,
    /// the batch is emitted via the callback with back-pressure.
    /// </summary>
    public async ValueTask<BufferedEntry<TEvent>> Add(IConsumeContext<TEvent> context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var entry = new BufferedEntry<TEvent>(context);
        MessageBatch<TEvent>? batch = null;

        lock (_sync)
        {
            _buffer.Add(entry);

            if (_buffer.Count >= _maxBatchSize)
            {
                RemoveCancelledEntriesUnsafe();
            }

            if (_buffer.Count >= _maxBatchSize)
            {
                _delay.Cancel();
                batch = FlushBufferUnsafe(BatchCompletionMode.Size);
            }
            else if (_buffer.Count == 1 && _buffer[0].Task == entry.Task)
            {
                _delay.Start();

                // Read after the timer is armed, so a clock that reaches the due time fires it.
                if (_observers is not null)
                {
                    _dueTime = _timeProvider.GetUtcNow() + _batchTimeout;
                }
            }

            // Reported under the lock, so the batch cannot run before the report.
            if (_observers is not null && _buffer.Count > 0 && _buffer[^1].Task == entry.Task)
            {
                ReportWaiting(_observers, context);
            }
        }

        if (batch is not null)
        {
            await _onBatchReady(batch).ConfigureAwait(false);
        }

        return entry;
    }

    private void ReportWaiting(MessageDeliveryObservers observers, IConsumeContext context)
    {
        // Observers get the context of the delivery and not the view that a handler gets of it.
        var message = context is IConsumeContextWrapper wrapper ? wrapper.Inner : context;

        observers.Report(
            new MessageDeliveryEvent(MessageDeliveryKind.BatchWaiting, message, message.Envelope)
            {
                Parked = ParkedDeliveryKind.Batch,
                DueTime = _dueTime
            });
    }

    /// <summary>
    /// Removes an entry that has not been emitted in a batch yet.
    /// </summary>
    /// <returns>
    /// <c>true</c> if the entry was removed; <c>false</c> if it was already emitted or cancelled.
    /// </returns>
    public bool TryRemove(BufferedEntry<TEvent> entry)
    {
        lock (_sync)
        {
            for (var i = 0; i < _buffer.Count; i++)
            {
                if (_buffer[i].Task == entry.Task)
                {
                    _buffer.RemoveAt(i);

                    if (_buffer.Count == 0)
                    {
                        _delay.Cancel();
                    }

                    return true;
                }
            }
        }

        return false;
    }

    private async ValueTask OnDelayElapsed()
    {
        MessageBatch<TEvent>? batch;

        lock (_sync)
        {
            RemoveCancelledEntriesUnsafe();

            if (_disposed || _buffer.Count == 0)
            {
                return;
            }

            batch = FlushBufferUnsafe(BatchCompletionMode.Time);
        }

        await _onBatchReady(batch).ConfigureAwait(false);
    }

    /// <summary>
    /// Removes the buffered entries whose receive context is cancelled, and cancels them.
    /// </summary>
    private void RemoveCancelledEntriesUnsafe()
    {
        for (var i = _buffer.Count - 1; i >= 0; i--)
        {
            var entry = _buffer[i];

            if (entry.Context.CancellationToken.IsCancellationRequested)
            {
                _buffer.RemoveAt(i);
                entry.Cancel();
            }
        }

        if (_buffer.Count == 0)
        {
            _delay.Cancel();
        }
    }

    private MessageBatch<TEvent> FlushBufferUnsafe(BatchCompletionMode mode)
    {
        var batch = new MessageBatch<TEvent>(_buffer, mode);
        _buffer = [];
        return batch;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        MessageBatch<TEvent>? remaining = null;

        lock (_sync)
        {
            _disposed = true;
            _delay.Cancel();
            RemoveCancelledEntriesUnsafe();

            if (_buffer.Count > 0)
            {
                remaining = new MessageBatch<TEvent>(_buffer, BatchCompletionMode.Forced);
                _buffer = [];
            }
        }

        await _delay.DisposeAsync().ConfigureAwait(false);

        if (remaining is not null)
        {
            await _onBatchReady(remaining).ConfigureAwait(false);
        }
    }
}
