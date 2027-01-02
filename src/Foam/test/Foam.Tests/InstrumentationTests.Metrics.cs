using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using Foam.Tests.StepListeners;
using Microsoft.Extensions.DependencyInjection;
using static Foam.Flow;
namespace Foam.Tests.Instrumentation;

public sealed partial class InstrumentationTests
{
    private const string RunTag = "foam.step.type=Foam.Tests.Instrumentation.MeasuredRun";
    private const string DeclineTag = "error.type=Foam.Tests.Instrumentation.TracedDecline";
    private const string RefusalTag = "error.type=Foam.Tests.Instrumentation.MeasuredRefusal";
    private const string ExceptionTag = "error.type=System.InvalidOperationException";

    [Fact]
    public async Task AddInstrumentation_Should_DescribeTheHistogram_When_AMeterListenerSeesIt()
    {
        // arrange
        using var measurements = new Measurements();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());

        // act
        await ExecuteAsync(provider, new MeasuredRun(Task.CompletedTask, "success"));

        // assert
        var histogram = Assert.IsType<Histogram<double>>(Assert.Single(measurements.Instruments));
        Assert.Equal("ChilliCream.Foam", histogram.Meter.Name);
        Assert.Equal(typeof(StepRuntime).Assembly.GetName().Version!.ToString(), histogram.Meter.Version);
        Assert.Equal("foam.step.duration", histogram.Name);
        Assert.Equal("s", histogram.Unit);
        Assert.Equal("Duration of the runs of a step.", histogram.Description);
        Assert.Equal(
            [0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10],
            histogram.Advice!.HistogramBucketBoundaries);
    }

    [Fact]
    public async Task AddInstrumentation_Should_MeasureTheWholeRun_When_TheStepWaits()
    {
        // arrange
        using var measurements = new Measurements();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // act
        var longest = Stopwatch.StartNew();
        var pending = ExecuteAsync(provider, new MeasuredRun(gate.Task, "success"));
        var shortest = Stopwatch.StartNew();
        await Task.Delay(20, TestContext.Current.CancellationToken);
        shortest.Stop();
        gate.SetResult();
        await pending;
        longest.Stop();

        // assert
        var measurement = Assert.Single(measurements.Recorded);
        Assert.InRange(measurement.Seconds, shortest.Elapsed.TotalSeconds, longest.Elapsed.TotalSeconds);
    }

    [Theory]
    [InlineData("success", true, RunTag)]
    [InlineData("success", false, RunTag)]
    [InlineData("error", true, $"{RunTag} {DeclineTag}")]
    [InlineData("error", false, $"{RunTag} {DeclineTag}")]
    [InlineData("exception", true, $"{RunTag} {ExceptionTag}")]
    [InlineData("exception", false, $"{RunTag} {ExceptionTag}")]
    [InlineData("own cancellation", true, $"{RunTag} error.type=System.OperationCanceledException")]
    [InlineData("own cancellation", false, $"{RunTag} error.type=System.OperationCanceledException")]
    public async Task AddInstrumentation_Should_RecordTheOutcome_When_NobodyListensForSpans(
        string outcome,
        bool waits,
        string expected)
    {
        // arrange
        using var measurements = new Measurements();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!waits)
        {
            gate.SetResult();
        }

        // act
        var pending = ExecuteAsync(provider, new MeasuredRun(gate.Task, outcome));
        var completedAtOnce = pending.IsCompleted;
        gate.TrySetResult();
        await Record.ExceptionAsync(() => pending.AsTask());

        // assert
        Assert.Equal(!waits, completedAtOnce);
        var measurement = Assert.Single(measurements.Recorded);
        Assert.Equal(expected, measurement.Tags);
        Assert.Null(measurement.Current);
    }

    [Fact]
    public async Task AddInstrumentation_Should_RecordNoErrorType_When_AWaitingStepIsCanceled()
    {
        // arrange
        using var measurements = new Measurements();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());
        using var cancellation = new CancellationTokenSource();
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // act
        var pending = ExecuteAsync(provider, new MeasuredRun(never.Task, "success"), cancellation.Token).AsTask();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);

        // assert
        Assert.Equal([RunTag], measurements.Tags);
    }

    [Fact]
    public async Task AddInstrumentation_Should_RecordNoErrorType_When_AStepIsCanceledBeforeItWaits()
    {
        // arrange
        using var measurements = new Measurements();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation(static _ => true));
        using var cancellation = new CancellationTokenSource();

        // act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ExecuteAsync(provider, new CancelObserved(cancellation, true), cancellation.Token).AsTask()
        );

        // assert
        Assert.Equal(["foam.step.type=Foam.Tests.StepListeners.CancelObserved"], measurements.Tags);
    }

    [Fact]
    public async Task AddInstrumentation_Should_RecordTheErrorOnTheInnerStep_When_OrElseHandlesIt()
    {
        // arrange
        using var measurements = new Measurements();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());

        // act
        var result = await ExecuteAsync(provider, new MeasuredFallback());

        // assert
        Assert.Equal(1, result.Value);
        Assert.Equal(
            [$"{RunTag} {DeclineTag}", RunTag, "foam.step.type=Foam.Tests.Instrumentation.MeasuredFallback"],
            measurements.Tags);
    }

    [Fact]
    public async Task AddInstrumentation_Should_RecordTheErrorOnEachStep_When_ItLeavesTheComposition()
    {
        // arrange
        using var measurements = new Measurements();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());

        // act
        var result = await ExecuteAsync(provider, new MeasuredCaller("error"));

        // assert
        Assert.False(result.IsOk);
        Assert.Equal(
            [$"{RunTag} {DeclineTag}", $"foam.step.type=Foam.Tests.Instrumentation.MeasuredCaller {DeclineTag}"],
            measurements.Tags);
    }

    [Fact]
    public async Task AddInstrumentation_Should_KeepTheErrorOnTheInnerRun_When_AStepCallsItself()
    {
        // arrange
        using var measurements = new Measurements();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());
        const string level = "foam.step.type=Foam.Tests.Instrumentation.MeasuredLevel";

        // act
        var result = await ExecuteAsync(provider, new MeasuredLevel(2));

        // assert
        Assert.Equal(1, result.Value);
        Assert.Equal([$"{RunTag} {DeclineTag}", $"{level} {DeclineTag}", RunTag, level, level], measurements.Tags);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("TracedFlaky")]
    public async Task AddInstrumentation_Should_MeasureEachAttempt_When_AStepIsRetried(string? dropped)
    {
        // arrange
        using var spans = new Spans(dropped);
        using var measurements = new Measurements();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());

        // act
        await ExecuteAsync(provider, new TracedRetry(new StrongBox<int>()));

        // assert
        const string flaky = "foam.step.type=Foam.Tests.Instrumentation.TracedFlaky";
        Assert.Equal(dropped is null ? 4 : 2, spans.Stopped.Length);
        Assert.Equal(
            [
                $"{flaky} {DeclineTag}",
                flaky,
                "foam.step.type=Foam.Resilience.Retry<int, Foam.Tests.Instrumentation.TracedDecline>",
                "foam.step.type=Foam.Tests.Instrumentation.TracedRetry"
            ],
            measurements.Tags);
    }

    [Fact]
    public async Task AddInstrumentation_Should_KeepTheErrorOfEachRun_When_RunsOfOneCallOverlap()
    {
        // arrange
        using var measurements = new Measurements();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());
        string[] outcomes = ["error", "success", "exception", "refusal"];
        var runs = outcomes
            .Select(outcome =>
            {
                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                return (Gate: gate, Pending: ExecuteAsync(provider, new MeasuredRun(gate.Task, outcome)).AsTask());
            })
            .ToArray();

        // act
        foreach (var (gate, pending) in runs.Reverse())
        {
            gate.SetResult();
            await Record.ExceptionAsync(() => pending);
        }

        // assert
        Assert.Equal(
            [$"{RunTag} {RefusalTag}", $"{RunTag} {ExceptionTag}", RunTag, $"{RunTag} {DeclineTag}"],
            measurements.Tags);
    }

    [Fact]
    public async Task AddInstrumentation_Should_KeepTheErrorOfEachBranch_When_WhenAllRunsThem()
    {
        // arrange
        using var measurements = new Measurements();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());

        // act
        var result = await ExecuteAsync(provider, new MeasuredBranches(new Rendezvous(2)));

        // assert
        Assert.Equal((1, 1), result.Value);
        Assert.Equal(
            ["foam.step.type=Foam.Tests.Instrumentation.MeasuredBranches", RunTag, RunTag, $"{RunTag} {DeclineTag}"],
            measurements.Tags.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AddInstrumentation_Should_KeepTheErrorOfEachItem_When_ParallelForEachRunsThem()
    {
        // arrange
        using var measurements = new Measurements();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());

        // act
        var result = await ExecuteAsync(
            provider,
            new MeasuredItems(["error", "success", "refusal"], new Rendezvous(3)));

        // assert
        Assert.Equal([1, 1, 1], result.Value);
        Assert.Equal(
            [
                "foam.step.type=Foam.Tests.Instrumentation.MeasuredItems",
                RunTag,
                RunTag,
                RunTag,
                $"{RunTag} {RefusalTag}",
                $"{RunTag} {DeclineTag}"
            ],
            measurements.Tags.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(false, DeclineTag)]
    [InlineData(true, ExceptionTag)]
    public async Task AddInstrumentation_Should_RecordTheErrorType_When_AHandWrittenStepStartsItsOwnActivities(
        bool throws,
        string expected)
    {
        // arrange
        using var measurements = new Measurements();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());

        // act
        await Record.ExceptionAsync(() => ExecuteAsync(provider, new TracedByHand(throws)).AsTask());

        // assert
        Assert.Equal([$"foam.step.type=Foam.Tests.Instrumentation.TracedByHand {expected}"], measurements.Tags);
    }

    [Theory]
    [InlineData("error", DeclineTag)]
    [InlineData("exception", ExceptionTag)]
    public async Task AddInstrumentation_Should_RecordTheErrorType_When_TheFlowIsSuppressed(
        string outcome,
        string expected)
    {
        // arrange
        using var measurements = new Measurements();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());

        // act
        await Record.ExceptionAsync(() => ExecuteWithoutFlowAsync(provider, outcome));

        // assert
        Assert.Equal([$"{RunTag} {expected}"], measurements.Tags);
    }

    [Theory]
    [InlineData("composition")]
    [InlineData("exception")]
    [InlineData("own activities")]
    [InlineData("suppressed flow")]
    public async Task AddInstrumentation_Should_RecordInsideTheSpanOfTheRun_When_SomebodyListensForBoth(string scenario)
    {
        // arrange
        using var spans = new Spans();
        using var measurements = new Measurements();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());
        using var caller = new Activity("caller").Start();

        // act
        await Record.ExceptionAsync(() =>
            scenario switch
            {
                "composition" => ExecuteAsync(provider, new MeasuredFallback()).AsTask(),
                "exception" => ExecuteAsync(provider, new MeasuredCaller("exception")).AsTask(),
                "own activities" => ExecuteAsync(provider, new TracedByHand(false)).AsTask(),
                _ => ExecuteWithoutFlowAsync(provider, "error")
            }
        );

        // assert
        Assert.NotEmpty(spans.Stopped);
        Assert.Equal(spans.Stopped, measurements.Recorded.Select(measurement => measurement.Current));
        Assert.Same(caller, Activity.Current);
    }

    [Fact]
    public async Task AddInstrumentation_Should_MeasureTheSelectedSteps_When_CanHandleIsGiven()
    {
        // arrange
        using var measurements = new Measurements();
        await using var provider = BuildProvider(foam =>
            foam.AddInstrumentation(step => step.Type == typeof(TracedSum))
        );

        // act
        await ExecuteAsync(provider, new TracedOrder(Task.FromResult(1), Task.FromResult(2)));

        // assert
        Assert.Equal(["foam.step.type=Foam.Tests.Instrumentation.TracedSum"], measurements.Tags);
    }

    [Fact]
    public async Task AddInstrumentation_Should_MeasureOnce_When_ItIsCalledTwice()
    {
        // arrange
        using var measurements = new Measurements();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation().AddInstrumentation());

        // act
        await ExecuteAsync(provider, new MeasuredRun(Task.CompletedTask, "success"));

        // assert
        Assert.Equal([RunTag], measurements.Tags);
    }

    [Theory]
    [InlineData(true, "Execute", 1, "Foam.Tests.StepListeners.ListenerException")]
    [InlineData(true, "StepFailure", -1, "Foam.Tests.StepListeners.ListenerException")]
    [InlineData(true, "Dispose", 1, "Foam.Tests.StepListeners.ListenerException")]
    [InlineData(false, "StepFailure", -1, "Foam.Tests.StepListeners.ObservedDecline")]
    [InlineData(false, "Dispose", 1, null)]
    public async Task AddInstrumentation_Should_EndTheRunOnce_When_AnotherListenerThrows(
        bool isInner,
        string member,
        int amount,
        string? errorType)
    {
        // arrange
        using var spans = new Spans();
        using var measurements = new Measurements();
        var listener = new ThrowingListener(member);
        await using var provider = BuildProvider(foam =>
        {
            if (isInner)
            {
                foam.AddInstrumentation(static _ => true).AddDiagnosticEventListener(listener);
            }
            else
            {
                foam.AddDiagnosticEventListener(listener).AddInstrumentation(static _ => true);
            }
        });

        // act
        await Assert.ThrowsAsync<ListenerException>(() => ExecuteAsync(provider, new ChargeObserved(amount)).AsTask());

        // assert
        var error = errorType is null ? "" : $" error.type={errorType}";
        Assert.Equal([$"foam.step.type=Foam.Tests.StepListeners.ChargeObserved{error}"], measurements.Tags);
        Assert.Single(spans.Stopped);
        Assert.Equal(member == "Execute" ? 0 : 1, listener.Disposed);
        Assert.Null(Activity.Current);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddInstrumentation_Should_EndTheSpan_When_AMeterListenerThrows(bool waits)
    {
        // arrange
        using var spans = new Spans();
        using var measurements = new Measurements(static () => throw new ListenerException("Record"));
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!waits)
        {
            gate.SetResult();
        }

        // act
        var pending = ExecuteAsync(provider, new MeasuredRun(gate.Task, "success"));
        gate.TrySetResult();
        await Assert.ThrowsAsync<ListenerException>(() => pending.AsTask());

        // assert
        Assert.Single(spans.Stopped);
        Assert.Single(measurements.Recorded);
        Assert.Null(Activity.Current);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddInstrumentation_Should_AllocateOneObjectForEachRun_When_AMeterListenerIsAdded(bool traced)
    {
        // arrange
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());
        var runtime = provider.GetRequiredService<StepRuntime>();
        var step = new TracedCompleted(1);
        const int iterations = 1_000;
        using var activities = new ActivityListener
        {
            ShouldListenTo = static source => source.Name == "ChilliCream.Foam",
            Sample = static (ref _) => ActivitySamplingResult.AllDataAndRecorded
        };
        if (traced)
        {
            ActivitySource.AddActivityListener(activities);
        }

        long Measure()
            => Allocations.MeasureSmallestRound(
                () => runtime.ExecuteAsync<int>(step, default) is { IsCompletedSuccessfully: true, Result.IsOk: true },
                iterations);

        // act
        var withoutMetrics = Measure();
        using var metrics = new MeterListener
        {
            InstrumentPublished = static (instrument, listener) =>
            {
                if (instrument.Meter.Name == "ChilliCream.Foam")
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            }
        };
        metrics.Start();
        var withMetrics = Measure();

        // assert: a header of 16 bytes, the start time, the error type, the histogram, the step and the activity.
        Assert.Equal(56 * iterations, withMetrics - withoutMetrics);
    }

    // The run suspends while the flow is suppressed, so its end does not see the activities of its start.
    private static Task<Result<int>> ExecuteWithoutFlowAsync(ServiceProvider provider, string outcome)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (ExecutionContext.SuppressFlow())
        {
            var pending = ExecuteAsync(provider, new MeasuredRun(gate.Task, outcome)).AsTask();
            gate.SetResult();
            return pending;
        }
    }

    private sealed record Measurement(double Seconds, string Tags, Activity? Current);

    private sealed class Measurements : IDisposable
    {
        private readonly ConcurrentQueue<Instrument> _instruments = new();
        private readonly ConcurrentQueue<Measurement> _recorded = new();
        private readonly MeterListener _listener = new();

        public Measurements(Action? onRecorded = null)
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == "ChilliCream.Foam")
                {
                    _instruments.Enqueue(instrument);
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<double>(
                (_, seconds, tags, _) =>
                {
                    var names = new List<string>();
                    foreach (var tag in tags)
                    {
                        names.Add($"{tag.Key}={tag.Value}");
                    }

                    _recorded.Enqueue(new(seconds, string.Join(' ', names), Activity.Current));
                    onRecorded?.Invoke();
                });
            _listener.Start();
        }

        public Instrument[] Instruments => [.. _instruments];

        public Measurement[] Recorded => [.. _recorded];

        public string[] Tags => [.. _recorded.Select(measurement => measurement.Tags)];

        public void Dispose() => _listener.Dispose();
    }
}

internal sealed record MeasuredRefusal;

// Completes at once when the gate is already open.
[Step]
internal sealed partial record MeasuredRun(Task Gate, string Outcome)
{
    private async Task<Result<int>> Execute(CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken);
        return Outcome switch
        {
            "error" => Error(new TracedDecline()),
            "refusal" => Error(new MeasuredRefusal()),
            "exception" => throw new InvalidOperationException("The call broke."),
            "own cancellation" => throw new OperationCanceledException("Nobody asked for this."),
            _ => Ok(1)
        };
    }
}

[Step]
internal sealed partial record MeasuredCaller(string Outcome)
{
    private IStep<int> Execute() => new MeasuredRun(Task.CompletedTask, Outcome);
}

[Step]
internal sealed partial record MeasuredFallback
{
    private IStep<int> Execute()
        => new MeasuredRun(Task.CompletedTask, "error").OrElse(_ => new MeasuredRun(Task.CompletedTask, "success"));
}

[Step]
internal sealed partial record MeasuredLevel(int Level)
{
    private IStep<int> Execute()
        => Level == 0
            ? new MeasuredRun(Task.CompletedTask, "error")
            : new MeasuredLevel(Level - 1).OrElse(_ => new MeasuredRun(Task.CompletedTask, "success"));
}

[Step]
internal sealed partial record MeasuredBranches(Rendezvous Rendezvous)
{
    private IStep<(int, int)> Execute()
        => WhenAll(
            new MeasuredRun(Rendezvous.ArriveAsync(), "error").OrElse(_ => new MeasuredRun(
                Task.CompletedTask,
                "success")),
            new MeasuredRun(Rendezvous.ArriveAsync(), "success"));
}

[Step]
internal sealed partial record MeasuredItems(IReadOnlyList<string> Outcomes, Rendezvous Rendezvous)
{
    private IStep<ImmutableArray<int>> Execute()
        => ParallelForEach(
            Outcomes,
            outcome =>
                new MeasuredRun(Rendezvous.ArriveAsync(), outcome).OrElse(_ => new MeasuredRun(
                    Task.CompletedTask,
                    "success")),
            3);
}
