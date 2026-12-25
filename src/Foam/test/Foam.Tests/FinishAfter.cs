namespace Foam.Tests;

[Step]
internal readonly partial record struct FinishAfter(Task Gate)
{
    /// <summary>
    /// Waits for the caller to release the gate.
    /// </summary>
    private ValueTask Execute() => new(Gate);
}
