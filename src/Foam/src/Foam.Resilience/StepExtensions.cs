namespace Foam.Resilience;

/// <summary>
/// Applies retry schedules and deadlines to steps.
/// </summary>
public static partial class StepExtensions
{
    /// <summary>
    /// Runs the child again when the scheduled error occurs.
    /// </summary>
    [StepFactory]
    [ForwardsPrimaryConstructorInputs]
    public static Retry<T, TError> Retry<T, TError>(this IStep<T> next, RetryOn<TError> when) => new(next, when);

    /// <summary>
    /// Runs the child within the specified deadline.
    /// </summary>
    [StepFactory]
    [ForwardsPrimaryConstructorInputs]
    public static Timeout<T> Timeout<T>(this IStep<T> next, TimeSpan duration) => new(next, duration);
}
