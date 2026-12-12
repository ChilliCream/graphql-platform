namespace HotChocolate.Subscriptions.Postgres;

internal sealed class AsyncTaskDispatcher : IAsyncDisposable
{
    private readonly TaskCompletionSource<bool> _initialize = new();
    private readonly AsyncAutoResetEvent _event = new();
    private readonly SemaphoreSlim _sync = new(1, 1);
    private readonly Func<CancellationToken, Task> _handler;
    private readonly ContinuousTask _eventProcessorTask;

    private bool _disposed;
    private bool _initialized;

    public AsyncTaskDispatcher(Func<CancellationToken, Task> handler)
    {
        _handler = handler;
        _eventProcessorTask = new ContinuousTask(EventHandler, TimeProvider.System);
    }

    public async Task Initialize(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_initialized)
        {
            return;
        }

        await _sync.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_initialized)
            {
                return;
            }

            _event.Set();
            await _initialize.Task
                .WaitAsync(cancellationToken) // in case the caller cancels the operation
                .WaitAsync(_eventProcessorTask.Completion) // in case we dispose this instance
                .ConfigureAwait(false);

            _initialized = true;
        }
        finally
        {
            _sync.Release();
        }
    }

    public void Dispatch()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _event.Set();
    }

    private async Task EventHandler(CancellationToken cancellationToken)
    {
        await _event.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        // we cannot be sure if the handler await the cancellation token and therefore we
        // chain a WaitAsync to sure we cancel on dispose
        await _handler(cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
        _initialize.TrySetResult(true);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await _eventProcessorTask.DisposeAsync().ConfigureAwait(false);
        _event.Dispose();

        _disposed = true;
    }
}
