namespace Mocha.Threading;

/// <summary>
/// Runs N concurrent <see cref="ContinuousTask"/> workers that consume items from
/// an async source and invoke a handler for each item.
/// </summary>
/// <remarks>
/// The source is a factory that returns an <see cref="IAsyncEnumerable{T}"/> given a
/// cancellation token. Each worker calls the factory independently, so the source must
/// support concurrent readers (e.g. <c>ChannelReader.ReadAllAsync</c> or
/// <c>InMemoryQueue.ConsumeAsync</c>). Disposing the processor disposes all workers.
/// </remarks>
/// <typeparam name="T">The type of item to process.</typeparam>
public sealed class ChannelProcessor<T> : IAsyncDisposable
{
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly ContinuousTask[] _workers;
    private Task? _disposal;

    /// <summary>
    /// Creates a new channel processor and immediately starts the worker tasks.
    /// </summary>
    /// <param name="source">
    /// A factory that returns an async enumerable of items to process. Called once per worker.
    /// </param>
    /// <param name="handler">The asynchronous delegate invoked for each item.</param>
    /// <param name="concurrency">The number of concurrent worker tasks.</param>
    public ChannelProcessor(
        Func<CancellationToken, IAsyncEnumerable<T>> source,
        Func<T, CancellationToken, Task> handler,
        int concurrency)
    {
        var token = _cts.Token;

        _workers = new ContinuousTask[concurrency];
        for (var i = 0; i < concurrency; i++)
        {
            _workers[i] = new ContinuousTask(async ct =>
            {
                await foreach (var item in source(ct).ConfigureAwait(false))
                {
                    await handler(item, token).ConfigureAwait(false);
                }
            });
        }
    }

    /// <summary>
    /// Disposes all worker tasks.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        lock (_lock)
        {
            return new ValueTask(_disposal ??= DisposeCoreAsync());
        }
    }

    private async Task DisposeCoreAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);

        foreach (var worker in _workers)
        {
            try
            {
                await worker.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // Best-effort - worker may have faulted.
            }
        }

        _cts.Dispose();
    }
}
