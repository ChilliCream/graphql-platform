namespace Mocha;

/// <summary>
/// Buffers incoming messages and emits them as batches based on size or time thresholds.
/// </summary>
internal sealed class BatchCollector<TEvent> : IAsyncDisposable
{
    private readonly Func<MessageBatch<TEvent>, ValueTask> _onBatchReady;
    private readonly int _maxBatchSize;

#if NET9_0_OR_GREATER
    private readonly Lock _sync = new();
#else
    private readonly object _sync = new();
#endif
    private readonly DelayedAction _delay;
    private List<BufferedEntry<TEvent>> _buffer = [];
    private bool _disposed;

    public BatchCollector(
        BatchOptions options,
        Func<MessageBatch<TEvent>, ValueTask> onBatchReady,
        TimeProvider timeProvider)
    {
        _onBatchReady = onBatchReady;
        _maxBatchSize = options.MaxBatchSize;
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
        List<BufferedEntry<TEvent>>? cancelled = null;

        lock (_sync)
        {
            var wasEmpty = _buffer.Count == 0;
            _buffer.Add(entry);

            if (_buffer.Count >= _maxBatchSize)
            {
                cancelled = PruneCancelledLocked();
            }

            if (_buffer.Count >= _maxBatchSize)
            {
                _delay.Cancel();
                batch = FlushBufferLocked(BatchCompletionMode.Size);
            }
            else if (_buffer.Count == 0)
            {
                _delay.Cancel();
            }
            else if (wasEmpty)
            {
                _delay.Start();
            }
        }

        CancelEntries(cancelled);
        if (batch is not null)
        {
            await _onBatchReady(batch).ConfigureAwait(false);
        }

        return entry;
    }

    /// <summary>
    /// Removes an entry that has not been emitted in a batch yet.
    /// </summary>
    /// <returns><c>true</c> if the entry was removed; <c>false</c> if it was already emitted.</returns>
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

    private async ValueTask OnDelayElapsed(CancellationToken timerToken)
    {
        MessageBatch<TEvent>? batch = null;
        List<BufferedEntry<TEvent>>? cancelled;

        lock (_sync)
        {
            if (_disposed || timerToken.IsCancellationRequested || _buffer.Count == 0)
            {
                return;
            }

            _delay.Cancel();
            cancelled = PruneCancelledLocked();
            if (_buffer.Count > 0)
            {
                batch = FlushBufferLocked(BatchCompletionMode.Time);
            }
        }

        CancelEntries(cancelled);
        if (batch is not null)
        {
            await _onBatchReady(batch).ConfigureAwait(false);
        }
    }

    private List<BufferedEntry<TEvent>>? PruneCancelledLocked()
    {
        List<BufferedEntry<TEvent>>? cancelled = null;
        for (var i = _buffer.Count - 1; i >= 0; i--)
        {
            var entry = _buffer[i];
            if (entry.Context.CancellationToken.IsCancellationRequested)
            {
                (cancelled ??= []).Add(entry);
                _buffer.RemoveAt(i);
            }
        }

        return cancelled;
    }

    private static void CancelEntries(List<BufferedEntry<TEvent>>? cancelled)
    {
        if (cancelled is not null)
        {
            foreach (var entry in cancelled)
            {
                entry.Cancel();
            }
        }
    }

    private MessageBatch<TEvent> FlushBufferLocked(BatchCompletionMode mode)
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
