namespace Foam.Testing;

/// <summary>
/// Records the input instance constructed for a call.
/// </summary>
public sealed class CallEntry
{
    internal CallEntry(Type stepType, object? inputs)
    {
        StepType = stepType;
        Inputs = inputs;
    }

    /// <summary>
    /// Gets the constructed step's runtime type, or the call's static step type if the instance is null.
    /// </summary>
    public Type StepType { get; }

    /// <summary>
    /// Gets the constructed step, whose fields and properties hold its inputs.
    /// Reference inputs are retained by reference, not cloned.
    /// </summary>
    public object? Inputs { get; }
}
