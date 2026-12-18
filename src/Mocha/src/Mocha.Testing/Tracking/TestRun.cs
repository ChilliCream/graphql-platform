using System.Collections.Immutable;

namespace Mocha.Testing;

public sealed class TestRun : ITrackedMessages, ITimelineFacts
{
    private readonly MessageTracker _tracker;
    private readonly CausalScope? _causal;
    private readonly int _end;
    private readonly TestRunOptions _options;
    private readonly ImmutableArray<TrackedMessage> _timeline;
    private readonly TimelineFacts _facts;

    internal TestRun(RunScope scope, int from, int end, TestRunOptions options)
    {
        _tracker = scope.Tracker;
        _causal = scope as CausalScope;
        _end = end;
        _options = options;
        _timeline = scope.Slice(from, end);
        _facts = TimelineIndex.Facts(_timeline);
        Dispatched = TimelineIndex.Dispatched(_timeline, _facts);
        Consumed = TimelineIndex.Consumed(_timeline, _timeline);
        Failed = TimelineIndex.Failed(_timeline);
        Unrouted = scope.Unrouted(from, end);
        Scheduled = scope.Parked();
    }

    public IReadOnlyList<TrackedMessage> Timeline => _timeline;

    TimelineFacts ITimelineFacts.Facts => _facts;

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
        return ContinueAsync(_ => action(), options, cancellationToken);
    }

    public Task<TestRun> ContinueAsync(
        Func<CancellationToken, ValueTask> action,
        CancellationToken cancellationToken = default)
        => ContinueAsync(action, _options, cancellationToken);

    public Task<TestRun> ContinueAsync(
        Func<CancellationToken, ValueTask> action,
        TestRunOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(options);
        if (options.Attribution != _options.Attribution)
        {
            throw ThrowHelper.AttributionChanged(_options.Attribution);
        }

        return _tracker.RunAsync(
            _causal,
            _causal is null ? 0 : _end,
            action,
            options.TimeProvider is null
                ? options with { TimeProvider = _options.TimeProvider }
                : options,
            cancellationToken);
    }

    public string ToDiagnosticString() => TrackingDiagnostics.Format(_timeline);
}
