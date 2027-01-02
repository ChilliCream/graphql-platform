namespace Foam.Resilience;

internal static class ThrowHelper
{
    public static ArgumentNullException MissingRetryChild(string parameter)
        => new(parameter, FoamResilienceResources.ThrowHelper_MissingRetryChild);

    public static ArgumentNullException MissingRetrySchedule(string parameter)
        => new(parameter, FoamResilienceResources.ThrowHelper_MissingRetrySchedule);

    public static ArgumentOutOfRangeException UnsupportedTimeoutDuration(TimeSpan duration)
        => new(nameof(duration), duration, FoamResilienceResources.ThrowHelper_UnsupportedTimeoutDuration);
}
