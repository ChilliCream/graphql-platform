namespace Foam;

/// <summary>
/// The outcome of a step, without its value type.
/// </summary>
public interface IStepResult
{
    /// <summary>
    /// True for a successful outcome.
    /// </summary>
    bool IsOk { get; }
}
