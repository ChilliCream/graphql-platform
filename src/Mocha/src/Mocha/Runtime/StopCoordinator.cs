namespace Mocha;

/// <summary>Lets overlapping stop calls share one stop operation and its outcome.</summary>
internal sealed class StopCoordinator
{
    private readonly Lock _lock = new();
    private StopOperation? _current;

    /// <summary>Runs the stop, or joins the running one. Canceling any caller cancels the shared stop.</summary>
    public async Task StopAsync(
        Func<CancellationToken, ValueTask> stopAsync,
        CancellationToken cancellationToken)
    {
        StopOperation operation;
        bool isOwner;

        lock (_lock)
        {
            isOwner = _current is null;
            operation = _current ??= new StopOperation();
        }

        await using var registration = cancellationToken
            .UnsafeRegister(static state => ((StopOperation)state!).Cancel(), operation)
            .ConfigureAwait(false);

        if (isOwner)
        {
            await RunAsync(operation, stopAsync).ConfigureAwait(false);
        }

        await operation.Completion.ConfigureAwait(false);
    }

    private async Task RunAsync(
        StopOperation operation,
        Func<CancellationToken, ValueTask> stopAsync)
    {
        Exception? failure = null;

        try
        {
            await stopAsync(operation.CancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        lock (_lock)
        {
            _current = null;
        }

        operation.Complete(failure);
    }

    private sealed class StopOperation
    {
        private readonly CancellationTokenSource _cancellation = new();
        private readonly TaskCompletionSource _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationToken CancellationToken => _cancellation.Token;

        public Task Completion => _completion.Task;

        public void Cancel() => _cancellation.Cancel();

        public void Complete(Exception? failure)
        {
            if (failure is null)
            {
                _completion.SetResult();
            }
            else
            {
                _completion.SetException(failure);
            }
        }
    }
}
