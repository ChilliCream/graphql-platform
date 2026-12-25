using System.Collections.Immutable;
using static Foam.Flow;

namespace Foam.Testing.Tests;

public sealed class PlanParityTests
{
    [Theory]
    [InlineData("foam.code", "walked", true)]
    [InlineData("foam.docs", "walked", true)]
    [InlineData("foam.step", "walked", true)]
    [InlineData("foam.location", "walked", true)]
    [InlineData("foam.location", null, true)]
    [InlineData("foam.location", 42, true)]
    [InlineData("foam.custom", "walked", false)]
    public async Task CompareAsync_Should_ReportOnlySupportedMetadata_When_ExceptionDataDiffers(
        string key, object? walkedValue, bool compared)
    {
        // arrange
        var compiled = new InvalidOperationException("same message");
        compiled.Data[key] = "compiled";
        var walked = new InvalidOperationException(compiled.Message);
        if (walkedValue is not null)
        {
            walked.Data[key] = walkedValue;
        }
        var plan = new Plan<Request, int>(PlanNode.CallAsync<Request, Leaf, int>(
                (ref request, _) => new Leaf(request, walked, Drift.ExceptionInstance))
            .WithCompiledAsync((ref _, _) => ValueTask.FromException<Result<int>>(compiled)));

        // act
        var report = await PlanParity.CompareAsync(plan, () => new(new Request(), default)
        {
            ExceptionIdentity = error => ReferenceEquals(error, compiled) || ReferenceEquals(error, walked)
                ? "test fault"
                : null
        });

        // assert
        if (compared)
        {
            Assert.Equal(new($"Exception.Data[{key}]", "compiled", walkedValue as string), Assert.Single(report.Differences));
        }
        else
        {
            report.EnsureEquivalent();
        }
    }

    [Fact]
    public async Task CompareAsync_Should_ReturnNoDifferences_When_TheMethodMatchesTheNodes()
    {
        // arrange
        var plan = CreatePlan(Drift.None);

        // act
        var report = await PlanParity.CompareAsync(plan, CreateProbe);

        // assert
        Assert.True(report.HasCompiledRoot);
        Assert.Empty(report.Differences);
    }

    [Theory]
    [InlineData(Drift.Value, "Success value")]
    [InlineData(Drift.Outcome, "Outcome")]
    [InlineData(Drift.FailureTag, "Failure tag")]
    [InlineData(Drift.FailurePayload, "Failure payload")]
    [InlineData(Drift.ExceptionType, "Exception.Type")]
    [InlineData(Drift.ExceptionInstance, "Exception.Instance")]
    [InlineData(Drift.Construction, "Events")]
    [InlineData(Drift.Call, "Events")]
    [InlineData(Drift.Cleanup, "Events")]
    [InlineData(Drift.StepAmbient, "Events")]
    public async Task CompareAsync_Should_ReportTheDifference_When_TheMethodDrifts(Drift drift, string aspect)
    {
        // arrange
        var plan = CreatePlan(drift);

        // act
        var report = await PlanParity.CompareAsync(plan, CreateProbe);

        // assert
        Assert.Equal(aspect, Assert.Single(report.Differences).Path);
    }

    [Fact]
    public async Task CompareAsync_Should_DistinguishDelivery_When_OnlyOneRunReturnsATask()
    {
        // arrange
        // An execution fault does not escape RunAsync directly. Use its argument guard
        // for the direct throw, and an equivalent execution fault for the returned task.
        var node = PlanNode.CallAsync<Request, FaultedLeaf, int>(static (ref _, _) =>
            new(ValueTask.FromException<Result<int>>(new ArgumentNullException("request"))));
        var plan = new Plan<Request, int>(node.WithCompiledAsync(static (ref _, _) => new(Ok(1))));
        var inputs = new Queue<Request?>([null, new Request()]);

        // act
        var report = await PlanParity.CompareAsync(plan, () => new(inputs.Dequeue()!, default)
        {
            ExceptionIdentity = error => error is ArgumentNullException { ParamName: "request" } ? "request" : null
        });

        // assert
        Assert.Equal(new("Delivery", "Direct throw", "Task"), Assert.Single(report.Differences));
    }

    [Fact]
    public async Task CompareAsync_Should_ReportCompletionAtReturn_When_TheMethodSkipsASuspension()
    {
        // arrange
        var node = PlanNode.CallAsync<Request, FaultedLeaf, int>(static (ref request, _) =>
            new(new ValueTask<Result<int>>(request.Pending!.Task)));
        var plan = new Plan<Request, int>(node.WithCompiledAsync(static (ref _, _) => new(Ok(1))));

        // act
        var report = await PlanParity.CompareAsync(plan, () =>
        {
            var pending = new TaskCompletionSource<Result<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
            return new(new Request { Pending = pending }, default) { CompareCompletionAtReturn = true, TaskDriver = _ => pending.SetResult(Ok(1)) };
        });

        // assert
        Assert.Equal(new("Task completed at return", "True", "False"), Assert.Single(report.Differences));
    }

    [Fact]
    public async Task CompareAsync_Should_IgnoreCompletionAtReturn_When_TaskTimingIsNotDeclaredDeterministic()
    {
        // arrange
        var node = PlanNode.CallAsync<Request, FaultedLeaf, int>(static (ref request, _) =>
            new(new ValueTask<Result<int>>(request.Pending!.Task)));
        var plan = new Plan<Request, int>(node.WithCompiledAsync(static (ref _, _) => new(Ok(1))));

        // act
        var report = await PlanParity.CompareAsync(plan, () =>
        {
            var pending = new TaskCompletionSource<Result<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
            return new(new Request { Pending = pending }, default) { TaskDriver = _ => pending.SetResult(Ok(1)) };
        });

        // assert
        Assert.Empty(report.Differences);
    }

    [Theory]
    [InlineData("Inline")]
    [InlineData("Suspended")]
    public async Task CompareAsync_Should_ReportKnownStatusDifference_When_AFaultedLeafThrowsCancellation(string timing)
    {
        // arrange
        var fault = new OperationCanceledException("fault, not cancellation");
        var node = PlanNode.CallAsync<Request, FaultedLeaf, int>(
            (ref request, _) => new(request.Pending is { } pending
                ? new(pending.Task)
                : ValueTask.FromException<Result<int>>(fault)));
        var plan = new Plan<Request, int>(node.WithCompiledAsync((ref request, _) => AwaitLeaf(request)));

        // act
        var report = await PlanParity.CompareAsync(plan, () =>
        {
            var request = new Request
            {
                Pending = timing == "Suspended" ? new(TaskCreationOptions.RunContinuationsAsynchronously) : null
            };
            return new(request, new StepContext()) { TaskDriver = _ => request.Pending?.SetException(fault) };
        });

        // assert
        // Known difference: the compiled method awaits the leaf, so a task that faulted with an
        // OperationCanceledException ends canceled, while the walk hands the faulted task on. Remove this expectation
        // when the runtime treats both the same.
        Assert.Equal([new("Task status", "Canceled", "Faulted")], report.Differences);

        async ValueTask<Result<int>> AwaitLeaf(Request request)
            => await (request.Pending is { } pending ? new ValueTask<Result<int>>(pending.Task)
                : ValueTask.FromException<Result<int>>(fault)).ConfigureAwait(false);
    }

    [Fact]
    public async Task CompareAsync_Should_EndBothRunsCanceled_When_AnUnmarkedLeafReturnsAFaultedCancellation()
    {
        // arrange
        var plan = CallUnmarkedCancellation.Plan;
        var step = new CallUnmarkedCancellation(new OperationCanceledException("already faulted"));
        var tasks = new List<Task>();

        // act
        var report = await PlanParity.CompareAsync(plan, () => new(step, default) { TaskDriver = tasks.Add });

        // assert
        Assert.True(report.HasCompiledRoot);
        Assert.Empty(report.Differences);
        Assert.Equal([TaskStatus.Canceled, TaskStatus.Canceled], tasks.Select(task => task.Status));
    }

    [Fact]
    public async Task CompareAsync_Should_ReportNoDifference_When_BothRunsReturnEqualImmutableArrays()
    {
        // arrange
        var plan = CollectParityItems.Plan;

        // act
        var report = await PlanParity.CompareAsync(plan, static () => new(new CollectParityItems([3, 1, 2]), default));

        // assert
        Assert.True(report.HasCompiledRoot);
        Assert.Empty(report.Differences);
    }

    [Theory]
    [InlineData(new[] { 1, 2 }, new[] { 1 }, "[1, 2]", "[1]")]
    [InlineData(new[] { 1, 2 }, new[] { 1, 3 }, "[1, 2]", "[1, 3]")]
    [InlineData(new[] { 1, 2 }, new[] { 2, 1 }, "[1, 2]", "[2, 1]")]
    [InlineData(null, new int[0], "<default>", "[]")]
    [InlineData(new int[0], null, "[]", "<default>")]
    public async Task CompareAsync_Should_PrintTheContents_When_ImmutableArraysDiffer(
        int[]? compiled,
        int[]? walked,
        string expectedCompiled,
        string expectedWalked)
    {
        // arrange
        var first = compiled is null ? default : ImmutableArray.CreateRange(compiled);
        var second = walked is null ? default : ImmutableArray.CreateRange(walked);

        // act
        var report = await CompareValuesAsync(first, second);

        // assert
        Assert.Equal(new("Success value", expectedCompiled, expectedWalked), Assert.Single(report.Differences));
    }

    [Fact]
    public async Task CompareAsync_Should_CompareNestedImmutableArraysByContents()
    {
        var report = await CompareValuesAsync<ImmutableArray<ImmutableArray<int>>>(
            [
                [1, 2],
                default,
                []
            ],
            [
                [1, 2],
                default,
                []
            ]);

        Assert.Empty(report.Differences);
    }

    [Fact]
    public async Task CompareAsync_Should_PrintDifferingNestedImmutableArrays()
    {
        var report = await CompareValuesAsync<ImmutableArray<ImmutableArray<int>>>(
            [
                [1],
                default
            ],
            [
                [2],
                []
            ]);

        Assert.Equal(new("Success value", "[[1], <default>]", "[[2], []]"), Assert.Single(report.Differences));
    }

    // Guard: two uninitialized arrays compare equal without enumerating either one.
    [Fact]
    public async Task CompareAsync_Should_ReportNoDifference_When_BothImmutableArraysAreDefault()
    {
        var report = await CompareValuesAsync<ImmutableArray<int>>(default, default);

        Assert.Empty(report.Differences);
    }

    // Guard: record equality, not parity, compares the immutable array inside the record.
    [Fact]
    public async Task CompareAsync_Should_UseRecordEquality_When_AnImmutableArrayIsNested()
    {
        var report = await CompareValuesAsync(new ArrayRecord([1, 2]), new ArrayRecord([1, 2]));

        Assert.Equal("Success value", Assert.Single(report.Differences).Path);
    }

    // Guard: other structural collections still use their own equality.
    [Fact]
    public async Task CompareAsync_Should_UseReferenceEquality_When_TheValuesAreOrdinaryArrays()
    {
        var report = await CompareValuesAsync<int[]>([1, 2], [1, 2]);

        Assert.Equal("Success value", Assert.Single(report.Differences).Path);
    }

    // Guard: a supplied non-null identity overrides array content.
    [Theory]
    [InlineData(2, "id", "id")]
    [InlineData(1, "compiled", "walked")]
    [InlineData(1, "compiled", null)]
    public async Task CompareAsync_Should_UseTheProbeIdentity_When_OneOrBothArraysHaveAnId(
        int walkedItem,
        string compiledId,
        string? walkedId)
    {
        // arrange
        var ids = new Queue<string?>([compiledId, walkedId]);

        // act
        var report = await CompareValuesAsync<ImmutableArray<int>>([1], [walkedItem], _ => ids.Dequeue());

        // assert
        if (compiledId == walkedId)
        {
            Assert.Empty(report.Differences);
        }
        else
        {
            Assert.Equal(new("Success value instance", compiledId, walkedId), Assert.Single(report.Differences));
        }
    }

    private sealed record ArrayRecord(ImmutableArray<int> Items);

    private sealed class ValueRequest<T> : IStep<T>
    {
        private static readonly Plan<ValueRequest<T>, T> s_plan = new(
            PlanNode.LeafAsync<ValueRequest<T>, T>(
                static (ref _, context) => Execute(context),
                CallContract.Empty,
                []));

        IPlan<T> IStep<T>.Plan => s_plan;

        private static ValueTask<Result<T>> Execute(StepContext context) => throw new NotSupportedException();
    }

    private sealed class FaultedLeaf(ValueTask<Result<int>> pending) : IStep<int>
    {
        // Runs through its own entry, as a generated leaf does: walking the leaf would turn an already faulted
        // cancellation into a canceled task.
        private static readonly Plan<FaultedLeaf, int> s_plan = new(
            PlanNode.LeafAsync<FaultedLeaf, int>(
                static (ref step, context) => step.RunAsync(context),
                CallContract.Empty,
                []))
        {
            IsRunByStepEntry = true
        };

        IPlan<int> IStep<int>.Plan => s_plan;

        public ValueTask<Result<int>> RunAsync(StepContext context) => pending;
    }

    private static PlanExecutionProbe<Request> CreateProbe()
    {
        var request = new Request();
        return new(request, new StepContext())
        {
            EventSnapshot = () => request.Events,
            CallerAmbientSnapshot = () => request.Ambient.Value
        };
    }

    private static Plan<Request, int> CreatePlan(Drift drift)
    {
        var fault = new InvalidOperationException("fault");
        var root = PlanNode.CallAsync<Request, Leaf, int>((ref request, _) => new(request, fault, drift));
        return new(root.WithCompiledAsync(Run));

        ValueTask<Result<int>> Run(ref Request request, StepContext context)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var events = request.Events;
            events.Add(drift == Drift.Construction ? "build B" : "build A");
            events.Add(drift == Drift.Construction ? "build A" : "build B");
            events.Add(drift == Drift.Call ? "call B" : "call A");
            events.Add(drift == Drift.Call ? "call A" : "call B");
            events.Add($"read ambient: {(drift == Drift.StepAmbient ? 7 : request.Ambient.Value)}");
            events.Add(drift == Drift.Cleanup ? "wrong cleanup" : "cleanup");
            return drift switch
            {
                Drift.Value => new(Ok(2)),
                Drift.Outcome => new(Error(new Error("failed"))),
                Drift.FailureTag => new(Error<object>(new Error("failed"))),
                Drift.FailurePayload => new(Error(new Error("wrong"))),
                Drift.ExceptionType => ValueTask.FromException<Result<int>>(new ArgumentException("fault")),
                Drift.ExceptionInstance => ValueTask.FromException<Result<int>>(new InvalidOperationException("fault")),
                _ => new(Ok(1))
            };
        }
    }

    public enum Drift
    {
        None, Value, Outcome, FailureTag, FailurePayload, ExceptionType, ExceptionInstance,
        Construction, Call, Cleanup, StepAmbient
    }

    private sealed record Error(string Message);

    private sealed class Request : IStep<int>
    {
        private static readonly Plan<Request, int> s_plan = new(
            PlanNode.LeafAsync<Request, int>(static (ref _, context) => Execute(context), CallContract.Empty, []));

        IPlan<int> IStep<int>.Plan => s_plan;

        public AsyncLocal<int> Ambient { get; } = new();

        public List<string> Events { get; } = [];

        public TaskCompletionSource<Result<int>>? Pending { get; init; }

        private static ValueTask<Result<int>> Execute(StepContext context) => throw new NotSupportedException();
    }

    private sealed class Leaf : IStep<int>
    {
        private static readonly Plan<Leaf, int> s_plan = new(
            PlanNode.LeafAsync<Leaf, int>(static (ref step, context) => step.Execute(context), CallContract.Empty, []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private readonly Request _request;
        private readonly Exception _fault;
        private readonly Drift _drift;

        public Leaf(Request request, Exception fault, Drift drift)
        {
            _request = request;
            _fault = fault;
            _drift = drift;
            request.Events.Add("build A");
            request.Events.Add("build B");
        }

        private ValueTask<Result<int>> Execute(StepContext context)
        {
            _request.Events.Add("call A");
            _request.Events.Add("call B");
            _request.Events.Add($"read ambient: {_request.Ambient.Value}");
            try
            {
                return _drift switch
                {
                    Drift.FailureTag or Drift.FailurePayload => new(Error(new Error("failed"))),
                    Drift.ExceptionType or Drift.ExceptionInstance =>
                        ValueTask.FromException<Result<int>>(_fault),
                    _ => new(Ok(1))
                };
            }
            finally
            {
                _request.Events.Add("cleanup");
            }
        }
    }

    private static ValueTask<PlanParityReport> CompareValuesAsync<T>(
        T compiled,
        T walked,
        Func<object, string?>? valueIdentity = null)
    {
        var plan = new Plan<ValueRequest<T>, T>(
            PlanNode.Ok<ValueRequest<T>, T>(walked).WithCompiledAsync((ref _, _) => new(Ok(compiled))));
        return PlanParity.CompareAsync(
            plan,
            () => new(new ValueRequest<T>(), default) { ValueIdentity = valueIdentity });
    }
}

[Step]
internal sealed partial record CollectParityItems(int[] Items)
{
    private IStep<ImmutableArray<int>> Execute() => ForEach(Items, item => Ok(item * 2));
}

// The plan is not marked IsRunByStepEntry, so a walk invokes the leaf operation itself instead of RunAsync.
internal sealed class UnmarkedCancellation(OperationCanceledException fault) : IStep<int>
{
    private static readonly Plan<UnmarkedCancellation, int> s_plan = new(
        PlanNode.LeafAsync<UnmarkedCancellation, int>(static (ref step, _) => step.Execute(), CallContract.Empty, []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute() => ValueTask.FromException<Result<int>>(fault);
}

[Step]
internal sealed partial record CallUnmarkedCancellation(OperationCanceledException Fault)
{
    private IStep<int> Execute() => new UnmarkedCancellation(Fault);
}
