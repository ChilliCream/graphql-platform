namespace Mocha.Transport.Kafka;

/// <summary>
/// Counts the calls into a native client, so that the client is freed only when no thread is inside a
/// call to it, and no call starts afterwards.
/// </summary>
internal sealed class NativeCallGuard
{
    private readonly TaskCompletionSource _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // The number of calls in progress. Closing adds 'int.MinValue', which turns every later call away.
    private int _calls;

    /// <summary>
    /// Enters a call. A call that was entered must be left with <see cref="Exit"/>.
    /// </summary>
    /// <returns><c>false</c> when the guard is closed.</returns>
    public bool TryEnter()
    {
        if (Interlocked.Increment(ref _calls) > 0)
        {
            return true;
        }

        Exit();
        return false;
    }

    public void Exit()
    {
        if (Interlocked.Decrement(ref _calls) == int.MinValue)
        {
            _idle.TrySetResult();
        }
    }

    /// <summary>
    /// Turns later calls away and completes when no call is in progress. Must be called once.
    /// </summary>
    public Task CloseAsync()
    {
        if (Interlocked.Add(ref _calls, int.MinValue) == int.MinValue)
        {
            _idle.TrySetResult();
        }

        return _idle.Task;
    }
}
