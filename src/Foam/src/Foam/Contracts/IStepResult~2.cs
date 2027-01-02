using System.ComponentModel;

namespace Foam;

/// <summary>
/// Converts an execution result to the result type of a specific step.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IStepResult<TSelf, T> : IStepResult where TSelf : IStepResult<TSelf, T>
{
    /// <summary>
    /// Creates the step-specific result from the execution result.
    /// </summary>
    static abstract TSelf From(Result<T> result);
}
