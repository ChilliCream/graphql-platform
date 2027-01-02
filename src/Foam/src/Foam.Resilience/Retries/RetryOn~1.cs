namespace Foam.Resilience;

/// <summary>
/// Pairs a failure type with a schedule for additional attempts.
/// </summary>
/// <param name="Schedule">Limits the additional attempts and sets the delay before each.</param>
/// <param name="When">Decides whether a failure is retried, or null to retry every one.</param>
/// <param name="Delay">
/// Provides the delay that a failure asks for, or null to always use the delay of the schedule.
/// </param>
public readonly record struct RetryOn<TError>(
    Schedule Schedule,
    Func<TError, bool>? When = null,
    Func<TError, TimeSpan?>? Delay = null)
{
    internal bool Matches(Failure failure)
        => failure.Type == typeof(TError) && (When is null || When((TError)failure.Value));

    // No schedule asks for a negative delay, so one from the error counts as zero.
    internal TimeSpan? GetDelay(Failure failure)
    {
        if (Delay?.Invoke((TError)failure.Value) is not { } delay)
        {
            return null;
        }

        return delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
    }
}
