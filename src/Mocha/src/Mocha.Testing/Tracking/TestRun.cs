using System.Collections.Immutable;

namespace Mocha.Testing;

public sealed class TestRun : ITrackedMessages
{
    private readonly CausalScope _scope;
    private readonly int _end;
    private readonly TestRunOptions _options;
    private readonly ImmutableArray<TrackedMessage> _timeline;

    internal TestRun(CausalScope scope, int from, int end, TestRunOptions options)
    {
        _scope = scope;
        _end = end;
        _options = options;
        _timeline = scope.Slice(from, end);
        Dispatched = TimelineIndex.Dispatched(_timeline);
        Consumed = TimelineIndex.Consumed(_timeline, _timeline);
        Failed = TimelineIndex.Failed(_timeline);
        Unrouted = scope.Unrouted(from, end);
        Scheduled = scope.Parked();
    }

    public IReadOnlyList<TrackedMessage> Timeline => _timeline;

    public IReadOnlyList<TrackedMessage> Dispatched { get; }

    public IReadOnlyList<TrackedMessage> Consumed { get; }

    public IReadOnlyList<TrackedMessage> Failed { get; }

    public IReadOnlyList<TrackedMessage> Scheduled { get; }

    public IReadOnlyList<TrackedMessage> Unrouted { get; }

    public Task<TestRun> ContinueAsync(
        Func<ValueTask> action,
        CancellationToken cancellationToken = default)
        => ContinueAsync(action, _options, cancellationToken);

    public Task<TestRun> ContinueAsync(
        Func<ValueTask> action,
        TestRunOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(options);
        return _scope.Tracker.RunAsync(
            _scope,
            _end,
            action,
            options.TimeProvider is null
                ? options with { TimeProvider = _options.TimeProvider }
                : options,
            cancellationToken);
    }

    public string ToDiagnosticString() => TrackingDiagnostics.Format(_timeline);
}
