using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Foam.Tests;

public sealed class ForEachTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ForEach_Should_AllocateNoResultArray_When_TheSourceIsEmpty(bool async)
    {
        // arrange
        var root = new AllocationRoot([]);
        var plan = CreateAllocationPlan(async);

        // act
        var allocated = MeasureAllocation(() => RunAllocationPlan(plan, root).IsEmpty);

        // assert
        // Only the root holder of the walk.
        Assert.Equal(32, allocated);
    }

    [Theory]
    [InlineData(false, 1000, 4024)]
    [InlineData(true, 1000, 4024)]
    [InlineData(false, 1024, 0)]
    [InlineData(true, 1024, 0)]
    public void ForEach_Should_AvoidCopyingTheResultArray_When_TheBuilderIsFull(bool async, int count, int copyBytes)
    {
        // arrange
        var root = new AllocationRoot(Enumerable.Range(1, count).ToArray());
        var plan = CreateAllocationPlan(async);
        // Scope links, array enumerator, builder with its buffers up through capacity 1024, and root holder.
        var budget = 40 * count + 32 + 8384 + copyBytes + 32;

        // act
        var allocated = MeasureAllocation(() => RunAllocationPlan(plan, root).Length == count);

        // assert
        Assert.True(allocated <= budget, $"Expected at most {budget} B/run, measured {allocated:F2} B/run.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ForEach_Should_CollectNothing_When_TheBodyReturnsUnit(bool async)
    {
        // arrange
        const int count = 1000;
        IStep<Unit> body = async ? Flow.Ok() : new UnitItemStep(Flow.Ok());
        var step = Flow.ForEach(new int[count], _ => body);
        var run = async ? () => step.RunAsync(default).Result.IsOk : CreateSyncUnitRunner(step);
        // Scope links (including the final projection), array enumerator, and root holder.
        var budget = 40 * (count + 1) + 32 + 32;

        // act
        var allocated = MeasureAllocation(run);

        // assert
        Assert.True(allocated <= budget, $"Expected at most {budget} B/run, measured {allocated:F2} B/run.");
    }

    [Fact]
    public async Task ForEach_Should_CollectUnitValues_When_TheCollectingOverloadIsExplicit()
    {
        // arrange
        var step = Flow.ForEach<int, Unit>([1, 2, 3], static _ => Flow.Ok());

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(3, result.Value.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_CollectInSourceOrder_When_TheBodyReadsTheItemAndAnOuterValue(bool async)
    {
        // arrange
        var source = new TrackedSource([3, 1, 2]);
        var resume = new TaskCompletionSource();
        var request = new Request(source, static (value, _) => Flow.Ok(value)) { Resume = resume.Task };
        var plan = CreatePlan(async);

        // act
        var pending = Run(plan, request);
        Assert.Equal(!async, pending.IsCompleted);
        resume.SetResult();
        var result = await pending;

        // assert
        Assert.Equal(!async, plan.Root.IsSynchronous);
        Assert.Equal([13, 11, 12], result.Value);
        Assert.Equal([3, 1, 2], request.Created);
        Assert.Equal(1, source.Enumerators);
        Assert.Equal(4, source.Advances);
        Assert.Equal(1, source.Disposals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_PropagateTheFailureWithoutCreatingABody_When_TheSourceNodeFails(bool async)
    {
        // arrange
        var failure = new InvalidOperationException("Source failed.");
        var source = PlanNode.Fail<Request, IEnumerable<int>>((ref _, _) => Flow.Error<Exception>(failure));
        var item = PlanNode.Parameter<int>("item");
        StepFactory<Request, ItemStep> create = (ref request, scope) => request.Create(scope.Get(item), 0);
        var body = CallItem(async, create, [item]);
        var plan = new Plan<Request, ImmutableArray<int>>(PlanNode.ForEach(source, PlanNode.Lambda(item, body)));
        var request = new Request([], static (value, _) => Flow.Ok(value));

        // act
        var result = await Run(plan, request);

        // assert
        Assert.Equal(!async, plan.Root.IsSynchronous);
        Assert.False(result.IsOk);
        Assert.Same(failure, result.Error.Value);
        Assert.Equal(typeof(Exception), result.Error.Type);
        Assert.Empty(request.Created);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_StopAndDispose_When_TheSecondItemFails(bool async)
    {
        // arrange
        var source = new TrackedSource([1, 2, 3]);
        var failure = new object();
        var request = new Request(source, (value, _) => value == 12 ? Flow.Error(failure) : Flow.Ok(value));
        var plan = CreatePlan(async);

        // act
        var result = await Run(plan, request);

        // assert
        Assert.Same(failure, result.Error.Value);
        Assert.Equal([1, 2], request.Created);
        Assert.Equal(2, source.Advances);
        Assert.Equal(1, source.Disposals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_ReturnAnInitializedEmptyArray_When_TheSourceIsEmpty(bool async)
    {
        // arrange
        var source = new TrackedSource([]);
        var request = new Request(source, static (value, _) => Flow.Ok(value));
        var plan = CreatePlan(async);

        // act
        var result = await Run(plan, request);

        // assert
        Assert.False(result.Value.IsDefault);
        Assert.Empty(result.Value);
        Assert.Empty(request.Created);
        Assert.Equal(1, source.Enumerators);
        Assert.Equal(1, source.Advances);
        Assert.Equal(1, source.Disposals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_StopBeforeCreatingTheNextBody_When_CanceledBetweenItems(bool async)
    {
        // arrange
        using var cancellation = new CancellationTokenSource();
        var source = new TrackedSource([1, 2]);
        var request = new Request(
            source,
            (value, _) =>
            {
                cancellation.Cancel();
                return Flow.Ok(value);
            });
        var plan = CreatePlan(async);
        var context = StepRuntime.Default.CreateContext(cancellationToken: cancellation.Token);

        // act
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(plan, request, context).AsTask());

        // assert
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal([1], request.Created);
        Assert.Equal(2, source.Advances);
        Assert.Equal(1, source.Disposals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_ReturnAllResults_When_TheLastItemCancelsAndSucceeds(bool async)
    {
        // arrange
        using var cancellation = new CancellationTokenSource();
        var source = new TrackedSource([1, 2]);
        var request = new Request(
            source,
            (value, _) =>
            {
                if (value == 12)
                {
                    cancellation.Cancel();
                }

                return Flow.Ok(value);
            });
        var plan = CreatePlan(async);
        var context = StepRuntime.Default.CreateContext(cancellationToken: cancellation.Token);

        // act
        var result = await Run(plan, request, context);

        // assert
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal([11, 12], result.Value);
        Assert.Equal([1, 2], request.Created);
        Assert.Equal(3, source.Advances);
        Assert.Equal(1, source.Disposals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_PropagateAndDispose_When_TheBodyThrows(bool async)
    {
        // arrange
        var source = new TrackedSource([1, 2]);
        var failure = new InvalidOperationException();
        var request = new Request(source, (_, _) => throw failure);
        var plan = CreatePlan(async);

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Run(plan, request).AsTask());

        // assert
        Assert.Same(failure, error);
        Assert.Equal([1], request.Created);
        Assert.Equal(1, source.Advances);
        Assert.Equal(1, source.Disposals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_RejectTheSource_When_ItReturnsNull(bool async)
    {
        // arrange
        var request = new Request(null!, static (value, _) => Flow.Ok(value));
        var plan = CreatePlan(async);

        // act
        var error = await Assert.ThrowsAsync<ArgumentNullException>(() => Run(plan, request).AsTask());

        // assert
        Assert.Equal("source", error.ParamName);
        Assert.Empty(request.Created);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_ReturnEveryResult_When_ThereAreOneHundredThousandItems(bool async)
    {
        // arrange
        var source = new TrackedSource(Enumerable.Range(0, 100_000));
        var request = new Request(source, static (value, _) => Flow.Ok(value));
        var plan = CreatePlan(async);

        // act
        var result = await Run(plan, request);

        // assert
        Assert.Equal(Enumerable.Range(10, 100_000), result.Value);
        Assert.Equal(1, source.Disposals);
    }

    [Fact]
    public void ForEach_Should_RejectNullArguments_When_CalledOutsideAPlan()
    {
        // arrange
        int[] source = [1];

        // act
        var arraySource = Assert.Throws<ArgumentNullException>(() => Flow.ForEach<int, int>(null!, x => Flow.Ok(x)));
        var arrayBody = Assert.Throws<ArgumentNullException>(() => Flow.ForEach<int, int>(source, null!));
        var unitSource = Assert.Throws<ArgumentNullException>(() => Flow.ForEach<int>(null!, _ => Flow.Ok()));
        var unitBody = Assert.Throws<ArgumentNullException>(() => Flow.ForEach<int>(source, null!));

        // assert
        Assert.Equal("source", arraySource.ParamName);
        Assert.Equal("body", arrayBody.ParamName);
        Assert.Equal("source", unitSource.ParamName);
        Assert.Equal("body", unitBody.ParamName);
    }

    [Fact]
    public async Task ForEach_Should_RunUnitStepsInOrder_When_TheSameStepRunsTwice()
    {
        // arrange
        var items = new List<int> { 2, 1 };
        var source = new TrackedSource(items);
        var visits = new List<int>();
        var step = Flow.ForEach(
            source,
            item =>
                Flow.Ok(item)
                    .Map(value =>
                    {
                        visits.Add(value);
                        return default(Unit);
                    }));

        // act
        var first = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);
        items.Add(3);
        var second = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.True(first.IsOk);
        Assert.True(second.IsOk);
        Assert.Equal([2, 1, 2, 1, 3], visits);
        Assert.Equal(2, source.Enumerators);
        Assert.Equal(2, source.Disposals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ForEach_Should_PreserveTheUnitFailure_When_TheSecondItemFails(bool async)
    {
        // arrange
        var source = new TrackedSource([1, 2, 3]);
        var failure = new object();
        var created = new List<int>();
        var resume = new TaskCompletionSource();
        var step = Flow.ForEach(
            source,
            item =>
            {
                created.Add(item);
                Result<Unit> outcome = item == 2 ? Flow.Error(failure) : Flow.Ok();
                return async
                    ? new SuspendingUnitItemStep(outcome, resume.Task)
                    : (IStep<Unit>)new UnitItemStep(outcome);
            });

        // act
        var pending = async
            ? TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken)
            : RunUnitPlan(step);
        Assert.Equal(!async, pending.IsCompleted);
        resume.SetResult();
        var result = await pending;

        // assert
        Assert.False(result.IsOk);
        Assert.Same(failure, result.Error.Value);
        Assert.Equal(typeof(object), result.Error.Type);
        Assert.Equal([1, 2], created);
        Assert.Equal(2, source.Advances);
        Assert.Equal(1, source.Disposals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_ReleasePreviousItemBindings_When_TheLoopAdvances(bool async)
    {
        // arrange
        var item = PlanNode.Parameter<ScopeItem>("item");
        var offset = PlanNode.Parameter<int>("offset");
        WeakReference<ScopeItem>? first = null;
        bool? retained = null;
        StepFactory<Request, ItemStep> create = (ref _, scope) =>
        {
            var current = scope.Get(item);
            if (current.Value == 1)
            {
                first = new(current);
            }
            else if (current.Value == 3)
            {
                retained = IsRetained(first!);
                GC.KeepAlive(scope);
            }

            return new(static (value, _) => Flow.Ok(value), current.Value + scope.Get(offset));
        };
        var body = CallItem(async, create, [item, offset]);
        var loop = PlanNode.ForEach(
            PlanNode.Ok<Request, IEnumerable<ScopeItem>>(CreateScopeItems()),
            PlanNode.Lambda(item, body));
        var plan = new Plan<Request, ImmutableArray<int>>(
            PlanNode.Then(PlanNode.Ok<Request, int>(10), PlanNode.Lambda(offset, loop)));
        var request = new Request([], static (value, _) => Flow.Ok(value));

        // act
        var result = await Run(plan, request);

        // assert
        Assert.Equal([11, 12, 13], result.Value);
        Assert.Equal(false, retained);
    }

    private static ValueTask<Result<Unit>> RunUnitPlan(IStep<Unit> step)
    {
        // Replace only the body call, leaving the actual Unit plan's ForEach and Map intact.
        var stepType = step.GetType();
        var plan = stepType.GetProperty("Plan", BindingFlags.Public | BindingFlags.Static)!.GetValue(null);
        var run = typeof(ForEachTests).GetMethod(
            nameof(RunReplacedPlan),
            BindingFlags.NonPublic | BindingFlags.Static)!;
        return (ValueTask<Result<Unit>>)run.MakeGenericMethod(stepType).Invoke(null, [step, plan])!;
    }

    private static ValueTask<Result<Unit>> RunReplacedPlan<TRoot>(TRoot step, Plan<TRoot, Unit> plan)
        where TRoot : IStep<Unit>
        => StepRuntime.Default.RunAsync(
            plan.ReplaceAsync<IStep<Unit>, UnitItemStep, Unit>(static item => (UnitItemStep)item),
            step,
            default);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsRetained(WeakReference<ScopeItem> item)
    {
        GC.Collect();
        return item.TryGetTarget(out _);
    }

    private sealed record ScopeItem(int Value);

    private readonly record struct UnitItemStep(Result<Unit> Result) : IStep<Unit>
    {
        private static readonly Plan<UnitItemStep, Unit> s_plan = new(
            PlanNode.LeafAsync<UnitItemStep, Unit>(
                static (ref step, context) => new(step.Execute(context)),
                CallContract.Empty,
                [],
                isSynchronous: true));

        IPlan<Unit> IStep<Unit>.Plan => s_plan;

        public Result<Unit> Execute(StepContext context) => Result;
    }

    private sealed class SuspendingUnitItemStep(Result<Unit> result, Task resume) : IStep<Unit>
    {
        private static readonly Plan<SuspendingUnitItemStep, Unit> s_plan = new(
            PlanNode.LeafAsync<SuspendingUnitItemStep, Unit>(
                static (ref step, _) => step.ExecuteAsync(),
                CallContract.Empty,
                []));

        IPlan<Unit> IStep<Unit>.Plan => s_plan;

        private async ValueTask<Result<Unit>> ExecuteAsync()
        {
            await resume;
            return result;
        }
    }

    private static PlanNode<Request, int> CallItem(
        bool async,
        StepFactory<Request, ItemStep> create,
        ImmutableArray<ParameterNode> parametersRead)
        => async
            ? PlanNode.CallAsync<Request, SuspendingItemStep, int>(
                (ref request, scope) => new(create(ref request, scope), request.Resume),
                parametersRead)
            : PlanNode.CallAsync<Request, ItemStep, int>(create, parametersRead, isSynchronous: true);

    private static ValueTask<Result<ImmutableArray<int>>> Run(
        Plan<Request, ImmutableArray<int>> plan,
        Request request,
        StepContext context = default)
        => context.Runtime.RunAsync(plan, request, context);

    private sealed record Request(IEnumerable<int> Source, Func<int, StepContext, Result<int>> Execute)
        : IStep<ImmutableArray<int>>
    {
        private static readonly Plan<Request, ImmutableArray<int>> s_plan = new(
            PlanNode.LeafAsync<Request, ImmutableArray<int>>(
                static (ref step, context) => step.Reject(context),
                CallContract.Empty,
                []));

        IPlan<ImmutableArray<int>> IStep<ImmutableArray<int>>.Plan => s_plan;

        public List<int> Created { get; } = [];

        public Task? Resume { get; init; }

        private ValueTask<Result<ImmutableArray<int>>> Reject(StepContext context) => throw new NotSupportedException();

        public ItemStep Create(int item, int offset)
        {
            Created.Add(item);
            return new(Execute, item + offset);
        }
    }

    private sealed record ItemStep(Func<int, StepContext, Result<int>> Execute, int Value) : IStep<int>
    {
        private static readonly Plan<ItemStep, int> s_plan = new(
            PlanNode.LeafAsync<ItemStep, int>(
                static (ref step, context) => new(step.Run(context)),
                CallContract.Empty,
                [],
                isSynchronous: true));

        IPlan<int> IStep<int>.Plan => s_plan;

        public Result<int> Run(StepContext context) => Execute(Value, context);
    }

    // Some items suspend, on the supplied task when there is one.
    private sealed class SuspendingItemStep(ItemStep item, Task? resume) : IStep<int>
    {
        private static readonly Plan<SuspendingItemStep, int> s_plan = new(
            PlanNode.LeafAsync<SuspendingItemStep, int>(
                static (ref step, context) => step.ExecuteAsync(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private async ValueTask<Result<int>> ExecuteAsync(StepContext context)
        {
            if (item.Value is 11 or 12 || item.Value % 1_000 == 0)
            {
                if (resume is null)
                {
                    await Task.Yield();
                }
                else
                {
                    await resume;
                }
            }

            return item.Run(context);
        }
    }

    private sealed class TrackedSource(IEnumerable<int> values) : IEnumerable<int>
    {
        public int Enumerators { get; private set; }

        public int Advances { get; private set; }

        public int Disposals { get; private set; }

        public IEnumerator<int> GetEnumerator()
        {
            Enumerators++;
            return new Enumerator(this, values.GetEnumerator());
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private sealed class Enumerator(TrackedSource owner, IEnumerator<int> inner) : IEnumerator<int>
        {
            public int Current => inner.Current;

            object IEnumerator.Current => Current;

            public bool MoveNext()
            {
                owner.Advances++;
                return inner.MoveNext();
            }

            public void Dispose()
            {
                owner.Disposals++;
                inner.Dispose();
            }

            public void Reset() => throw new NotSupportedException();
        }
    }

    private static IEnumerable<ScopeItem> CreateScopeItems()
    {
        for (var value = 1; value <= 3; value++)
        {
            yield return new(value);
        }
    }

    private double MeasureAllocation(Func<bool> run)
    {
        const int iterations = 512;
        var allocated = Allocations.MeasureSmallestRound(run, iterations) / (double)iterations;
        output.WriteLine($"{allocated:F2} B/run.");
        return allocated;
    }

    private static ImmutableArray<int> RunAllocationPlan(
        Plan<AllocationRoot, ImmutableArray<int>> plan,
        AllocationRoot root)
        => StepRuntime.Default.RunAsync(plan, root, default).Result.Value;

    private sealed record AllocationRoot(int[] Source) : IStep<ImmutableArray<int>>
    {
        private static readonly Plan<AllocationRoot, ImmutableArray<int>> s_plan = new(
            PlanNode.LeafAsync<AllocationRoot, ImmutableArray<int>>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<ImmutableArray<int>> IStep<ImmutableArray<int>>.Plan => s_plan;

        private ValueTask<Result<ImmutableArray<int>>> Execute(StepContext context)
            => throw new NotSupportedException();
    }

    private readonly record struct AllocationBody(int Item) : IStep<int>
    {
        private static readonly Plan<AllocationBody, int> s_plan = new(
            PlanNode.LeafAsync<AllocationBody, int>(
                static (ref step, context) => new(step.Execute(context)),
                CallContract.Empty,
                [],
                isSynchronous: true));

        IPlan<int> IStep<int>.Plan => s_plan;

        private Result<int> Execute(StepContext context) => Flow.Ok(Item);
    }

    private static Func<bool> CreateSyncUnitRunner(IStep<Unit> step)
    {
        // Use the real Unit plan with a replaced synchronous body, without measuring reflection or rewriting.
        var stepType = step.GetType();
        var plan = stepType.GetProperty("Plan", BindingFlags.Public | BindingFlags.Static)!.GetValue(null);
        var create = typeof(ForEachTests).GetMethod(
            nameof(CreateSyncUnitRunnerCore),
            BindingFlags.NonPublic | BindingFlags.Static)!;
        return (Func<bool>)create.MakeGenericMethod(stepType).Invoke(null, [step, plan])!;
    }

    private static Func<bool> CreateSyncUnitRunnerCore<TRoot>(TRoot step, Plan<TRoot, Unit> plan)
        where TRoot : IStep<Unit>
    {
        var sync = plan.ReplaceAsync<IStep<Unit>, UnitItemStep, Unit>(static item => (UnitItemStep)item);
        return () => StepRuntime.Default.RunAsync(sync, step, default).Result.IsOk;
    }

    private static Plan<AllocationRoot, ImmutableArray<int>> CreateAllocationPlan(bool async)
    {
        var item = PlanNode.Parameter<int>("item");
        StepFactory<AllocationRoot, AllocationBody> create = (ref _, scope) => new(scope.Get(item));
        var body = PlanNode.CallAsync<AllocationRoot, AllocationBody, int>(create, [item], isSynchronous: !async);
        return new(
            PlanNode.ForEach(
                PlanNode.Ok<AllocationRoot, IEnumerable<int>>(static (ref root, _) => root.Source),
                PlanNode.Lambda(item, body)));
    }

    private static Plan<Request, ImmutableArray<int>> CreatePlan(bool async)
    {
        var item = PlanNode.Parameter<int>("item");
        var offset = PlanNode.Parameter<int>("offset");
        StepFactory<Request, ItemStep> create = (ref request, scope) =>
            request.Create(scope.Get(item), scope.Get(offset));
        var body = CallItem(async, create, [item, offset]);
        var loop = PlanNode.ForEach(
            PlanNode.Ok<Request, IEnumerable<int>>(static (ref request, _) => request.Source),
            PlanNode.Lambda(item, body));
        return new(PlanNode.Then(PlanNode.Ok<Request, int>(10), PlanNode.Lambda(offset, loop)));
    }
}
