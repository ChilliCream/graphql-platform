namespace Foam.Resilience;

/// <summary>
/// Creates steps with a deadline.
/// </summary>
public static partial class Steps
{
    /// <summary>
    /// Runs the child within the specified deadline.
    /// </summary>
    [StepFactory]
    [ForwardsPrimaryConstructorInputs]
    public static Timeout<T> Timeout<T>(IStep<T> next, TimeSpan duration) => new(next, duration);
}
