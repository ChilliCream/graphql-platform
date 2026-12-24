namespace Foam.Resilience;

internal static class ThrowHelper
{
    public static ArgumentNullException MissingRetryChild(string parameter)
        => new(parameter, "The retry must specify a child step.");

    public static ArgumentNullException MissingRetrySchedule(string parameter)
        => new(parameter, "The retry policy must specify a schedule.");

    public static ArgumentOutOfRangeException UnsupportedTimeoutDuration(TimeSpan duration)
        => new(nameof(duration), duration, "The timeout duration must be less than 4,294,967,295 milliseconds.");
}
