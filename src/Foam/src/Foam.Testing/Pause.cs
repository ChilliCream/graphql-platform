namespace Foam.Testing;

/// <summary>
/// Holds a run at a point chosen by a test until the test releases it. Use a new pause for each point and each test.
/// </summary>
public sealed class Pause
{
    private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Gets a task that completes on the first call to <see cref="WaitAsync"/>, not when the pause is released.
    /// </summary>
    public Task Reached => _reached.Task;

    /// <summary>
    /// Signals that the run has reached the pause and waits until it is released or this call is canceled.
    /// </summary>
    /// <param name="cancellationToken">The token that cancels this wait without releasing any other call.</param>
    /// <returns>
    /// A task that completes immediately if the pause has already been released, even if the token is canceled.
    /// </returns>
    public Task WaitAsync(CancellationToken cancellationToken)
    {
        _reached.TrySetResult();
        return _released.Task.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Frees every current and future wait. This method can be called before the first wait or more than once.
    /// </summary>
    public void Release() => _released.TrySetResult();
}
