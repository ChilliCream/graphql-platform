namespace Foam.Testing;

/// <summary>
/// Holds selected calls before execution until released. A release opens the gate for all current and future visits.
/// </summary>
public sealed class StepGate
{
    private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal StepGate() { }

    /// <summary>
    /// Gets a task that completes when the first selected call reaches the gate.
    /// </summary>
    public Task Entered => _entered.Task;

    /// <summary>
    /// Opens the gate. It is safe to call this method more than once.
    /// </summary>
    public void Release() => _released.TrySetResult();

    internal Task WaitAsync(CancellationToken cancellationToken)
    {
        _entered.TrySetResult();
        return _released.Task.WaitAsync(cancellationToken);
    }
}
