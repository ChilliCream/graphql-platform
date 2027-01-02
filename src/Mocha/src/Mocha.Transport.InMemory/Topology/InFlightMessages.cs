namespace Mocha.Transport.InMemory;

/// <summary>
/// Counts the messages that are in flight, so that a caller can wait for exactly those that were in
/// flight when it asked, while new ones keep coming.
/// </summary>
internal sealed class InFlightMessages
{
    private readonly Lock _lock = new();
    private Generation _current;

    public InFlightMessages()
    {
        _current = new Generation(_lock, Task.CompletedTask);
    }

    /// <summary>
    /// Counts a message. It is in flight until <see cref="Generation.Release"/> is called once.
    /// </summary>
    public Generation Add()
    {
        lock (_lock)
        {
            _current.Count++;
            return _current;
        }
    }

    /// <summary>
    /// Returns a task that completes when every message counted before this call is released.
    /// </summary>
    public Task WaitForCurrentAsync()
    {
        lock (_lock)
        {
            var released = _current.WhenReleasedAsync();
            _current = new Generation(_lock, released);
            return released;
        }
    }

    /// <summary>
    /// The messages counted between two calls of <see cref="WaitForCurrentAsync"/>.
    /// </summary>
    public sealed class Generation(Lock sync, Task earlier)
    {
        private TaskCompletionSource? _empty;

        public int Count { get; set; }

        public void Release()
        {
            lock (sync)
            {
                if (--Count == 0)
                {
                    _empty?.TrySetResult();
                }
            }
        }

        /// <summary>
        /// Must be called under the lock, and no message may be added to this generation
        /// afterwards.
        /// </summary>
        public Task WhenReleasedAsync()
        {
            if (Count == 0)
            {
                return earlier;
            }

            _empty = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return Task.WhenAll(earlier, _empty.Task);
        }
    }
}
