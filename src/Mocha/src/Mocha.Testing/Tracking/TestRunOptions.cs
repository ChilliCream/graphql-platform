namespace Mocha.Testing;

public enum RunAttribution
{
    Exclusive,
    Causal
}

public sealed record TestRunOptions
{
    public static TestRunOptions Default { get; } = new();

    public RunAttribution Attribution { get; init; }

    public TimeSpan? Timeout { get; init; }

    public TimeSpan StopTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public bool AllowFailures { get; init; }

    public bool WaitForOutboxRelay { get; init; } = true;

    public IReadOnlyCollection<string> ExternalQueues { get; init; } = [];

    public Func<TestRun, bool>? Until { get; init; }

    public Func<TrackedMessage, bool>? Include { get; init; }

    public TimeProvider? TimeProvider { get; init; }

    internal TimeSpan EffectiveTimeout
        => Timeout ?? (System.Diagnostics.Debugger.IsAttached
            ? System.Threading.Timeout.InfiniteTimeSpan
            : TimeSpan.FromSeconds(30));
}
