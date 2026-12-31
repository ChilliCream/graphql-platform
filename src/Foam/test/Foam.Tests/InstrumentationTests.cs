using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Foam.Resilience;
using Foam.Tests.GroupedStepNames;
using Microsoft.Extensions.DependencyInjection;
using static Foam.Flow;
using static Foam.Resilience.Schedule;
namespace Foam.Tests.Instrumentation;

// Every activity and meter listener of the process sees what Foam records, so only this class runs traced steps.
public sealed partial class InstrumentationTests
{
    [Fact]
    public async Task AddInstrumentation_Should_NameSpansByGroup_When_StepsShareAShortName()
    {
        // arrange
        using var spans = new Spans();
        await using var provider = BuildProvider(foam =>
            foam.AddInstrumentation(step => step.Type != typeof(DeleteBoth))
        );

        // act
        await ExecuteAsync(provider, new DeleteBoth());

        // assert
        Assert.Equal(["Clients.Write.Delete", "Apis.Write.Delete"], spans.Stopped.Select(span => span.DisplayName));
        Assert.Equal(
            ["Foam.Tests.GroupedStepNames.Clients.Write.Delete", "Foam.Tests.GroupedStepNames.Apis.Write.Delete"],
            spans.Stopped.Select(span => (string?)span.GetTagItem("foam.step.type")));
    }

    [Fact]
    public async Task AddInstrumentation_Should_NestTheSpans_When_TheStepsSuspend()
    {
        // arrange
        using var spans = new Spans();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());
        using var caller = new Activity("caller").Start();
        var first = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        // act
        var pending = ExecuteAsync(provider, new TracedOrder(first.Task, second.Task));
        var current = Activity.Current;
        first.SetResult(1);
        second.SetResult(2);
        var result = await pending;

        // assert
        Assert.Equal(3, result.Value);
        Assert.Same(caller, current);
        Assert.Equal(
            [
                "TracedWait in TracedPair",
                "TracedWait in TracedPair",
                "TracedPair in TracedOrder",
                "TracedOrder in caller"
            ],
            spans.Names);
        Assert.All(spans.Stopped, span => Assert.Equal(ActivityStatusCode.Unset, span.Status));
        Assert.All(spans.Stopped, span => Assert.Null(span.GetTagItem("error.type")));
    }

    [Fact]
    public async Task AddInstrumentation_Should_TagTheCall_When_ACompositionWritesIt()
    {
        // arrange
        using var spans = new Spans();
        var asked = new ConcurrentQueue<StepInfo>();
        await using var provider = BuildProvider(foam =>
            foam.AddInstrumentation(step =>
            {
                asked.Enqueue(step);
                return !step.IsSynchronous;
            })
        );

        // act
        await ExecuteAsync(provider, new TracedPair(Task.FromResult(1), Task.FromResult(2)));

        // assert
        var calls = asked.Where(step => step.Type == typeof(TracedWait)).Select(step => step.Location!.Value);
        var leaves = spans.Stopped[..2];
        Assert.Equal(
            calls.Select(call => ((object?)call.Path, (object?)call.Line)),
            leaves.Select(leaf => (leaf.GetTagItem("code.file.path"), leaf.GetTagItem("code.line.number"))));
        Assert.EndsWith("InstrumentationTests.cs", (string?)leaves[0].GetTagItem("code.file.path"));
        Assert.All(
            leaves,
            leaf => Assert.Equal("Foam.Tests.Instrumentation.TracedWait", leaf.GetTagItem("foam.step.type")));
        Assert.Equal(["foam.step.type"], spans.Stopped[^1].TagObjects.Select(tag => tag.Key));
    }

    [Fact]
    public async Task AddInstrumentation_Should_NestEachAttempt_When_AStepIsRetried()
    {
        // arrange
        using var spans = new Spans();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());

        // act
        var result = await ExecuteAsync(provider, new TracedRetry(new StrongBox<int>()));

        // assert
        Assert.Equal(1, result.Value);
        Assert.Equal(
            ["TracedFlaky in Retry", "TracedFlaky in Retry", "Retry in TracedRetry", "TracedRetry in no span"],
            spans.Names);
        Assert.Equal(
            ["Foam.Tests.Instrumentation.TracedDecline", null, null, null],
            spans.Stopped.Select(span => span.GetTagItem("error.type")));
        Assert.All(spans.Stopped, span => Assert.Equal(ActivityStatusCode.Unset, span.Status));
    }

    [Fact]
    public async Task AddInstrumentation_Should_OnlySetTheErrorType_When_TheStepReturnsADeclaredError()
    {
        // arrange
        using var spans = new Spans();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());

        // act
        var result = await ExecuteAsync(provider, new TracedFail(false));

        // assert
        Assert.False(result.IsOk);
        var span = Assert.Single(spans.Stopped);
        Assert.Equal("Foam.Tests.Instrumentation.TracedDecline", span.GetTagItem("error.type"));
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        Assert.Empty(span.Events);
    }

    [Fact]
    public async Task AddInstrumentation_Should_MarkTheSpanAsFailed_When_TheStepThrows()
    {
        // arrange
        using var spans = new Spans();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());

        // act
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ExecuteAsync(provider, new TracedFail(true)).AsTask()
        );

        // assert
        var span = Assert.Single(spans.Stopped);
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        var recorded = Assert.Single(span.Events);
        Assert.Equal("exception", recorded.Name);
        Assert.Contains(
            new KeyValuePair<string, object?>("exception.type", typeof(InvalidOperationException).FullName),
            recorded.Tags);
    }

    [Theory]
    [InlineData(false, ActivityStatusCode.Unset, "Foam.Tests.Instrumentation.TracedDecline", 0)]
    [InlineData(true, ActivityStatusCode.Error, null, 1)]
    public async Task AddInstrumentation_Should_KeepTheOutcome_When_AHandWrittenStepStartsItsOwnActivities(
        bool throws,
        ActivityStatusCode status,
        string? errorType,
        int events)
    {
        // arrange
        using var spans = new Spans();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());

        // act
        await Record.ExceptionAsync(() => ExecuteAsync(provider, new TracedByHand(throws)).AsTask());

        // assert
        var span = Assert.Single(spans.Stopped);
        Assert.Equal(status, span.Status);
        Assert.Equal(errorType, span.GetTagItem("error.type"));
        Assert.Equal(events, span.Events.Count());
    }

    [Fact]
    public async Task AddInstrumentation_Should_LeaveTheStatusUnset_When_TheStepIsCanceled()
    {
        // arrange
        using var spans = new Spans();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());
        using var cancellation = new CancellationTokenSource();
        var never = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        // act
        var pending = ExecuteAsync(provider, new TracedWait(never.Task), cancellation.Token).AsTask();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);

        // assert
        var span = Assert.Single(spans.Stopped);
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        Assert.Null(span.GetTagItem("error.type"));
        Assert.Empty(span.Events);
    }

    [Fact]
    public async Task AddInstrumentation_Should_GiveOneSpanPerRun_When_ALoopCallsTheStep()
    {
        // arrange
        using var spans = new Spans();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());

        // act
        await ExecuteAsync(provider, new TracedEach([1, 2, 3]));

        // assert
        Assert.Equal(3, spans.Stopped.Count(span => span.DisplayName == "TracedWait"));
    }

    [Fact]
    public async Task AddInstrumentation_Should_TraceTheSelectedSteps_When_CanHandleIsGiven()
    {
        // arrange
        using var spans = new Spans();
        await using var provider = BuildProvider(foam =>
            foam.AddInstrumentation(step => step.Type == typeof(TracedSum))
        );

        // act
        await ExecuteAsync(provider, new TracedOrder(Task.FromResult(1), Task.FromResult(2)));

        // assert
        Assert.Equal(["TracedSum in no span"], spans.Names);
    }

    [Fact]
    public async Task AddInstrumentation_Should_TraceOnce_When_ItIsCalledTwice()
    {
        // arrange
        using var spans = new Spans();
        await using var provider = BuildProvider(foam => foam.AddInstrumentation().AddInstrumentation());

        // act
        await ExecuteAsync(provider, new TracedWait(Task.FromResult(1)));

        // assert
        Assert.Equal(["TracedWait in no span"], spans.Names);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddInstrumentation_Should_LeaveTheCallersSpan_When_NobodyListens(bool throws)
    {
        // arrange
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());
        using var caller = new Activity("caller").Start();

        // act
        var exception = await Record.ExceptionAsync(() => ExecuteAsync(provider, new TracedFail(throws)).AsTask());

        // assert
        Assert.Equal(throws, exception is InvalidOperationException);
        Assert.Equal(ActivityStatusCode.Unset, caller.Status);
        Assert.Empty(caller.TagObjects);
        Assert.Empty(caller.Events);
    }

    [Fact]
    public async Task AddInstrumentation_Should_LeaveTheSpanAbove_When_AStepIsNotSampled()
    {
        // arrange
        using var spans = new Spans(dropped: "TracedFlaky");
        await using var provider = BuildProvider(foam => foam.AddInstrumentation());

        // act
        await ExecuteAsync(provider, new TracedRetry(new StrongBox<int>()));

        // assert
        Assert.Equal(["Retry in TracedRetry", "TracedRetry in no span"], spans.Names);
        Assert.All(spans.Stopped, span => Assert.Null(span.GetTagItem("error.type")));
    }

    [Fact]
    public async Task AddInstrumentation_Should_AllocateNoActivity_When_NobodyListens()
    {
        // arrange
        await using var traced = BuildProvider(foam => foam.AddInstrumentation());
        await using var silent = BuildProvider(foam => foam.AddDiagnosticEventListener(new SilentListener()));
        const int iterations = 1_000;

        long Measure(ServiceProvider provider)
        {
            var runtime = provider.GetRequiredService<StepRuntime>();
            var step = new TracedCompleted(1);
            return Allocations.MeasureSmallestRound(
                () => runtime.ExecuteAsync<int>(step, default) is { IsCompletedSuccessfully: true, Result.IsOk: true },
                iterations);
        }

        // act
        var expected = Measure(silent);
        var actual = Measure(traced);

        // assert
        Assert.Equal(expected, actual);
    }

    private static ServiceProvider BuildProvider(Action<IFoamBuilder> configure)
    {
        var services = new ServiceCollection();
        configure(services.AddFoam());
        return services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private static ValueTask<Result<T>> ExecuteAsync<T>(ServiceProvider provider, IStep<T> step)
        => ExecuteAsync(provider, step, TestContext.Current.CancellationToken);

    private static ValueTask<Result<T>> ExecuteAsync<T>(
        ServiceProvider provider,
        IStep<T> step,
        CancellationToken cancellationToken)
        => new StepExecutor(provider.GetRequiredService<StepRuntime>()).ExecuteAsync(step, cancellationToken);

    // Selects what AddInstrumentation selects and observes it without doing anything.
    private sealed class SilentListener : StepListener
    {
        public override bool CanHandle(StepInfo step) => !step.IsSynchronous;
    }

    private sealed class Spans : IDisposable
    {
        private readonly ConcurrentQueue<Activity> _stopped = new();
        private readonly ActivityListener _listener;

        public Spans(string? dropped = null)
        {
            _listener = new ActivityListener
            {
                ShouldListenTo = static source => source.Name == "ChilliCream.Foam",
                Sample = (ref options) =>
                    options.Name == dropped ? ActivitySamplingResult.None : ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = _stopped.Enqueue
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public Activity[] Stopped => [.. _stopped];

        public string[] Names
            => [.. _stopped.Select(span => $"{span.DisplayName} in {span.Parent?.DisplayName ?? "no span"}")];

        public void Dispose() => _listener.Dispose();
    }
}

internal sealed record TracedDecline;

[Step]
internal sealed partial record TracedWait(Task<int> Value)
{
    private async Task<int> Execute(CancellationToken cancellationToken) => await Value.WaitAsync(cancellationToken);
}

[Step]
internal sealed partial record TracedCompleted(int Value)
{
    private ValueTask<int> Execute() => ValueTask.FromResult(Value);
}

[Step]
internal readonly partial record struct TracedSum(int First, int Second)
{
    private Result<int> Execute() => Ok(First + Second);
}

[Step]
internal sealed partial record TracedPair(Task<int> First, Task<int> Second)
{
    private IStep<int> Execute()
        => from first in new TracedWait(First)
           from second in new TracedWait(Second)
           from sum in new TracedSum(first, second)
           select sum;
}

[Step]
internal sealed partial record TracedOrder(Task<int> First, Task<int> Second)
{
    private IStep<int> Execute() => new TracedPair(First, Second);
}

[Step]
internal sealed partial record TracedFlaky(StrongBox<int> Attempts)
{
    private async Task<Result<int>> Execute()
    {
        await Task.Yield();
        return Attempts.Value++ == 0 ? Error(new TracedDecline()) : Ok(1);
    }
}

[Step]
internal sealed partial record TracedRetry(StrongBox<int> Attempts)
{
    private IStep<int> Execute() => new TracedFlaky(Attempts).Retry(On<TracedDecline>(Recurs(2)));
}

[Step]
internal sealed partial record TracedFail(bool Throws)
{
    private async Task<Result<int>> Execute()
    {
        await Task.Yield();
        return Throws ? throw new InvalidOperationException("The call broke.") : Error(new TracedDecline());
    }
}

// A RunAsync that is not async leaves the activities it starts current for its caller.
internal sealed class TracedByHand(bool throws) : IStep<int>
{
    private static readonly Plan<TracedByHand, int> s_plan = new(
        PlanNode.LeafAsync<TracedByHand, int>(static (ref step, context) => step.RunAsync(), CallContract.Empty, []))
    {
        IsRunByStepEntry = true
    };

    IPlan<int> IStep<int>.Plan => s_plan;

    ValueTask<Result<int>> IStep<int>.RunAsync(StepContext context) => RunAsync();

    private ValueTask<Result<int>> RunAsync()
        => FinishAsync(new Activity("send").Start(), new Activity("write").Start());

    private async ValueTask<Result<int>> FinishAsync(Activity send, Activity write)
    {
        using (send)
        using (write)
        {
            await Task.Yield();
            return throws ? throw new InvalidOperationException("The call broke.") : Error(new TracedDecline());
        }
    }
}

[Step]
internal sealed partial record TracedEach(IReadOnlyList<int> Values)
{
    private IStep<ImmutableArray<int>> Execute() => ForEach(Values, value => new TracedWait(Task.FromResult(value)));
}
