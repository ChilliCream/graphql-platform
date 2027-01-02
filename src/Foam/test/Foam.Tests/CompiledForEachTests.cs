using System.Collections.Immutable;
using Foam.Testing;
using static Foam.Flow;

namespace Foam.Tests;

public sealed class CompiledForEachTests
{
    [Fact]
    public async Task Run_Should_CollectInOrder_When_ForEachUsesAnInput()
    {
        // arrange
        var plan = CollectEach.Plan;
        var request = new CollectEach([3, 1, 2]);

        // act
        var compiled = await request.RunAsync(default);
        var walked = await StepRuntime.Default.RunAsync(plan.WithoutCompiledMethods(), request, default);

        // assert
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.Equal([6, 2, 4], compiled.Value);
        Assert.Equal(compiled.Value.AsEnumerable(), walked.Value);
    }

    [Fact]
    public async Task Run_Should_CollectInOrder_When_ForEachUsesAContinuationValue()
    {
        // arrange
        var plan = CollectOrder.Plan;
        var request = new CollectOrder();

        // act
        var compiled = await request.RunAsync(default);
        var walked = await StepRuntime.Default.RunAsync(plan.WithoutCompiledMethods(), request, default);

        // assert
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.Equal([6, 2, 4], compiled.Value);
        Assert.Equal(compiled.Value.AsEnumerable(), walked.Value);
    }

    [Fact]
    public async Task Run_Should_KeepBothItemBindings_When_ForEachLoopsAreNested()
    {
        // arrange
        var plan = CollectNested.Plan;
        var request = new CollectNested([
            [1, 2],
            [3]
        ]);

        // act
        var compiled = await request.RunAsync(default);
        var walked = await StepRuntime.Default.RunAsync(plan.WithoutCompiledMethods(), request, default);

        // assert
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.Equal([4, 6, 12], compiled.Value.SelectMany(static row => row));
        Assert.Equal(compiled.Value.SelectMany(static row => row), walked.Value.SelectMany(static row => row));
        Assert.Equal([2, 1], walked.Value.Select(static row => row.Length));
    }

    [Fact]
    public async Task Run_Should_MatchTheWalk_When_TheSourceIsNullSuppressed()
    {
        var plan = CollectNullableEach.Plan;
        var walk = plan.WithoutCompiledMethods();
        var request = new CollectNullableEach([3, 1, 2]);
        var missing = new CollectNullableEach(null);

        Assert.True(plan.Root.HasCompiledMethod);
        var compiled = await request.RunAsync(default);
        var walked = await StepRuntime.Default.RunAsync(walk, request, default);
        Assert.Equal([6, 2, 4], compiled.Value);
        Assert.Equal(compiled.Value.AsEnumerable(), walked.Value);
        await Assert.ThrowsAsync<ArgumentNullException>("source", () => missing.RunAsync(default).AsTask());
        await Assert.ThrowsAsync<ArgumentNullException>(
            "source",
            () => StepRuntime.Default.RunAsync(walk, missing, default).AsTask());
    }

    // Guard: query variables are available to the loop in both execution paths.
    [Fact]
    public async Task Run_Should_MatchTheWalk_When_ForEachUsesAQueryVariable()
    {
        var plan = CollectQuery.Plan;
        var request = new CollectQuery();

        Assert.True(plan.Root.HasCompiledMethod);
        var compiled = await request.RunAsync(default);
        var walked = await StepRuntime.Default.RunAsync(plan.WithoutCompiledMethods(), request, default);
        Assert.Equal([6, 2, 4], compiled.Value);
        Assert.Equal(compiled.Value.AsEnumerable(), walked.Value);
    }

    // Guard: a nested lambda's parameter is not replaced with the outer plan slot.
    [Fact]
    public async Task Run_Should_MatchTheWalk_When_AnInnerLambdaShadowsTheSourceBinding()
    {
        var plan = CollectShadowed.Plan;
        var request = new CollectShadowed();

        Assert.True(plan.Root.HasCompiledMethod);
        var compiled = await request.RunAsync(default);
        var walked = await StepRuntime.Default.RunAsync(plan.WithoutCompiledMethods(), request, default);
        Assert.Equal([6, 4], compiled.Value);
        Assert.Equal(compiled.Value.AsEnumerable(), walked.Value);
    }

    // Guard: infer the Ok body type to type the result binding used as another loop's source.
    [Fact]
    public async Task Run_Should_MatchTheWalk_When_AContinuationReadsTheLinkedOkResults()
    {
        var plan = CollectLinkedOk.Plan;
        var request = new CollectLinkedOk();

        Assert.True(plan.Root.HasCompiledMethod);
        var compiled = await request.RunAsync(default);
        var walked = await StepRuntime.Default.RunAsync(plan.WithoutCompiledMethods(), request, default);
        Assert.Equal([18, 6, 12], compiled.Value);
        Assert.Equal(compiled.Value.AsEnumerable(), walked.Value);
    }

    [Theory]
    [InlineData(false, "failure", 1)]
    [InlineData(false, "failure", 2)]
    [InlineData(false, "failure", 3)]
    [InlineData(true, "failure", 1)]
    [InlineData(true, "failure", 2)]
    [InlineData(true, "failure", 3)]
    [InlineData(false, "exception", 1)]
    [InlineData(false, "exception", 2)]
    [InlineData(false, "exception", 3)]
    [InlineData(true, "exception", 1)]
    [InlineData(true, "exception", 2)]
    [InlineData(true, "exception", 3)]
    [InlineData(false, "cancel", 1)]
    [InlineData(false, "cancel", 2)]
    [InlineData(false, "cancel", 3)]
    [InlineData(true, "cancel", 1)]
    [InlineData(true, "cancel", 2)]
    [InlineData(true, "cancel", 3)]
    public async Task Run_Should_MatchTheWalk_When_AnItemFailsThrowsOrCancels(bool async, string action, int item)
    {
        // arrange
        var error = new LoopError();
        var exception = new InvalidOperationException("Item threw.");
        using var compiled = new LoopRun(action, item, error, exception);
        using var walked = new LoopRun(action, item, error, exception);

        // act
        var first = await Observe(compiled, async, walk: false);
        var second = await Observe(walked, async, walk: true);

        // assert
        Assert.Equal(first.Values, second.Values);
        Assert.Equal(first.HasFailure, second.HasFailure);
        Assert.Equal(first.Exception?.GetType(), second.Exception?.GetType());
        var lastCancels = action == "cancel" && item == 3;
        Assert.Equal(lastCancels ? new[] { 1, 2, 3 } : null, first.Values);
        Assert.Equal(action == "failure", first.HasFailure);
        if (action == "exception")
        {
            Assert.Same(exception, first.Exception);
            Assert.Same(exception, second.Exception);
        }
        else if (action == "cancel" && !lastCancels)
        {
            Assert.Equal(
                compiled.Token,
                Assert.IsType<OperationCanceledException>(first.Exception, exactMatch: false).CancellationToken);
            Assert.Equal(
                walked.Token,
                Assert.IsType<OperationCanceledException>(second.Exception, exactMatch: false).CancellationToken);
        }
        else
        {
            Assert.Null(first.Exception);
            Assert.Null(second.Exception);
        }

        Assert.Equal(Enumerable.Range(1, item), compiled.Started);
        Assert.Equal(compiled.Started, walked.Started);
        Assert.Equal(item + (action == "cancel" ? 1 : 0), compiled.Advances);
        Assert.Equal(compiled.Advances, walked.Advances);
        Assert.Equal(1, compiled.Disposals);
        Assert.Equal(1, walked.Disposals);
    }

    // Guard: the Unit overload preserves failure identity and the same admission boundaries.
    [Theory]
    [InlineData(false, "failure", 2)]
    [InlineData(true, "failure", 2)]
    [InlineData(false, "cancel", 2)]
    [InlineData(true, "cancel", 2)]
    [InlineData(false, "cancel", 3)]
    [InlineData(true, "cancel", 3)]
    public async Task Run_Should_MatchTheWalk_When_AUnitBodyFailsOrCancels(bool async, string action, int item)
    {
        var error = new LoopError();
        var exception = new InvalidOperationException();
        foreach (var walk in new[] { false, true })
        {
            using var run = new LoopRun(action, item, error, exception);
            var context = StepRuntime.Default.CreateContext(cancellationToken: run.Token);
            Result<Unit> result = default;
            var thrown = await Record.ExceptionAsync(async () =>
            {
                if (async)
                {
                    var plan = CollectAsyncRunUnit.Plan;
                    Assert.True(plan.Root.HasCompiledMethod);
                    var step = new CollectAsyncRunUnit(run.Items(), run);
                    var pending = walk
                        ? context.Runtime.RunAsync(plan.WithoutCompiledMethods(), step, context)
                        : step.RunAsync(context);
                    result = await pending;
                }
                else
                {
                    var plan = CollectSyncRunUnit.Plan;
                    Assert.True(plan.Root.HasCompiledMethod);
                    var step = new CollectSyncRunUnit(run.Items(), run);
                    result = await (
                        walk
                            ? context.Runtime.RunAsync(plan.WithoutCompiledMethods(), step, context)
                            : step.RunAsync(context));
                }
            });

            if (action == "cancel" && item < 3)
            {
                Assert.Equal(
                    run.Token,
                    Assert.IsType<OperationCanceledException>(thrown, exactMatch: false).CancellationToken);
            }
            else
            {
                Assert.Null(thrown);
                Assert.Equal(action == "cancel", result.IsOk);
                if (action == "failure")
                {
                    Assert.Same(error, result.Error.Value);
                    Assert.Equal(typeof(LoopError), result.Error.Type);
                }
            }

            Assert.Equal(Enumerable.Range(1, item), run.Started);
            Assert.Equal(item + (action == "cancel" ? 1 : 0), run.Advances);
            Assert.Equal(1, run.Disposals);
        }
    }

    [Fact]
    public async Task Run_Should_CollectUnits_When_BothTypeArgumentsAreExplicit()
    {
        // arrange
        var units = new CollectExplicitUnits([1, 2]);
        var plan = CollectExplicitUnits.Plan;

        // act
        var result = await units.RunAsync(default);
        var walked = await StepRuntime.Default.RunAsync(plan.WithoutCompiledMethods(), units, default);

        // assert
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.Equal(2, result.Value.Length);
        Assert.Equal(result.Value.AsEnumerable(), walked.Value);
    }

    private static async Task<(int[]? Values, bool HasFailure, Exception? Exception)> Observe(
        LoopRun run,
        bool async,
        bool walk)
    {
        var context = StepRuntime.Default.CreateContext(cancellationToken: run.Token);
        Result<ImmutableArray<int>> result = default;
        var exception = await Record.ExceptionAsync(async () =>
        {
            if (async)
            {
                var step = new CollectAsyncRun(run.Items(), run);
                var pending = walk
                    ? context.Runtime.RunAsync(CollectAsyncRun.Plan.WithoutCompiledMethods(), step, context)
                    : step.RunAsync(context);
                var execution = pending.AsTask();
                await Task.WhenAny(execution, run.StartedAsync.Task).WaitAsync(TestContext.Current.CancellationToken);
                try
                {
                    Assert.False(execution.IsCompleted);
                }
                finally
                {
                    run.Resume.SetResult();
                }
                result = await execution;
            }
            else
            {
                var step = new CollectSyncRun(run.Items(), run);
                result = await (
                    walk
                        ? context.Runtime.RunAsync(CollectSyncRun.Plan.WithoutCompiledMethods(), step, context)
                        : step.RunAsync(context));
            }
        });
        Assert.True(async ? CollectAsyncRun.Plan.Root.HasCompiledMethod : CollectSyncRun.Plan.Root.HasCompiledMethod);
        if (exception is not null)
        {
            return (null, false, exception);
        }

        if (result.IsOk)
        {
            return (result.Value.ToArray(), false, null);
        }

        Assert.Same(run.Error, result.Error.Value);
        Assert.Equal(typeof(LoopError), result.Error.Type);
        return (null, true, null);
    }

    [Fact]
    public async Task Run_Should_ReturnUnit_When_TheBodyReturnsUnit()
    {
        // arrange
        var plan = CollectUnit.Plan;
        var request = new CollectUnit([1, 2, 3]);

        // act
        var compiled = await request.RunAsync(default);
        var walked = await StepRuntime.Default.RunAsync(plan.WithoutCompiledMethods(), request, default);

        // assert
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.True(compiled.IsOk);
        Assert.True(walked.IsOk);
    }
}

public static partial class CollectItems
{
    [Step]
    public readonly partial record struct DoubleItem(int Item)
    {
        private int Execute() => Item * 2;
    }
}

[Step]
public readonly partial record struct CollectEach(int[] Lines)
{
    private IStep<ImmutableArray<int>> Execute() => ForEach(Lines, line => CollectItems.DoubleItem(line));
}

[Step]
public readonly partial record struct CollectNullableEach(int[]? Lines)
{
    private IStep<ImmutableArray<int>> Execute() => ForEach(Lines!, line => CollectItems.DoubleItem(line));
}

public sealed record LoopOrder(List<int> Lines);

public static partial class CollectItems
{
    [Step]
    public readonly partial record struct ReadLoopOrder
    {
        private LoopOrder Execute() => new([3, 1, 2]);
    }
}

[Step]
public readonly partial record struct CollectOrder
{
    private IStep<ImmutableArray<int>> Execute()
        => CollectItems.ReadLoopOrder().Then(order => ForEach(order.Lines, line => CollectItems.DoubleItem(line)));
}

[Step]
public readonly partial record struct CollectQuery
{
    private IStep<ImmutableArray<int>> Execute()
        => from order in CollectItems.ReadLoopOrder()
           from results in ForEach(order.Lines, line => CollectItems.DoubleItem(line))
           select results;
}

[Step]
public readonly partial record struct CollectShadowed
{
    private IStep<ImmutableArray<int>> Execute()
        => CollectItems
            .ReadLoopOrder()
            .Then(order => ForEach(order.Lines.Where(order => order > 1), line => CollectItems.DoubleItem(line)));
}

[Step]
public readonly partial record struct CollectLinkedOk
{
    private IStep<ImmutableArray<int>> Execute()
        => CollectItems
            .ReadLoopOrder()
            .Then(order =>
                ForEach(order.Lines, line => Ok(line * order.Lines.Count))
                    .Then(results => ForEach(results, result => CollectItems.DoubleItem(result)))
            );
}

[Step]
public readonly partial record struct CollectNested(int[][] Lines)
{
    private IStep<ImmutableArray<ImmutableArray<int>>> Execute()
        => ForEach(Lines, row => ForEach(row, line => CollectItems.DoubleItem(line + row[0])));
}

[Step]
public readonly partial record struct CollectUnit(int[] Lines)
{
    private IStep<Unit> Execute() => ForEach(Lines, line => CollectItems.DoubleItem(line).Then(_ => Ok()));
}

[Step]
public readonly partial record struct CollectExplicitUnits(int[] Lines)
{
    private IStep<ImmutableArray<Unit>> Execute() => ForEach<int, Unit>(Lines, _ => Ok());
}

public sealed class LoopError;

public sealed class LoopRun(string action, int target, LoopError error, InvalidOperationException exception)
    : IDisposable
{
    private readonly CancellationTokenSource _cancellation = new();
    public CancellationToken Token => _cancellation.Token;
    public LoopError Error => error;
    public TaskCompletionSource StartedAsync { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public List<int> Started { get; } = [];
    public int Advances { get; private set; }
    public int Disposals { get; private set; }

    public IEnumerable<int> Items()
    {
        try
        {
            for (var item = 1; item <= 3; item++)
            {
                Advances++;
                yield return item;
            }
            Advances++;
        }
        finally
        {
            Disposals++;
        }
    }

    public int Start(int item)
    {
        Started.Add(item);
        return item;
    }

    public Result<int> Execute(int item)
    {
        if (item != target)
        {
            return Ok(item);
        }

        switch (action)
        {
            case "failure":
                return Error(error);
            case "exception":
                throw exception;
            case "cancel":
                _cancellation.Cancel();
                break;
        }
        return Ok(item);
    }

    public void Dispose() => _cancellation.Dispose();
}

public static partial class LoopItems
{
    [Step]
    public readonly partial record struct RunLoopItem(int Item, LoopRun Loop)
    {
        private Result<int> Execute()
            => Loop.Execute(Item) is { IsOk: true } result ? Ok(result.Value) : Error(Loop.Error);
    }

    [Step]
    public readonly partial record struct RunLoopItemAsync(int Item, LoopRun Loop)
    {
        private async ValueTask<Result<int>> Execute()
        {
            Loop.StartedAsync.TrySetResult();
            await Loop.Resume.Task.ConfigureAwait(false);
            return Loop.Execute(Item) is { IsOk: true } result ? Ok(result.Value) : Error(Loop.Error);
        }
    }
}

[Step]
public sealed partial record CollectSyncRun(IEnumerable<int> Lines, LoopRun Loop)
{
    private IStep<ImmutableArray<int>> Execute()
        => ForEach(Lines, item => LoopItems.RunLoopItem(Loop.Start(item), Loop));
}

[Step]
public sealed partial record CollectAsyncRun(IEnumerable<int> Lines, LoopRun Loop)
{
    private IStep<ImmutableArray<int>> Execute()
        => ForEach(Lines, item => LoopItems.RunLoopItemAsync(Loop.Start(item), Loop));
}

public static partial class LoopItems
{
    [Step]
    public readonly partial record struct RunLoopItemUnit(int Item, LoopRun Loop)
    {
        private Result<Unit> Execute() => Loop.Execute(Item).IsOk ? Ok() : Error(Loop.Error);
    }

    [Step]
    public readonly partial record struct RunLoopItemAsyncUnit(int Item, LoopRun Loop)
    {
        private async ValueTask<Result<Unit>> Execute()
        {
            await Task.Yield();
            return Loop.Execute(Item).IsOk ? Ok() : Error(Loop.Error);
        }
    }
}

[Step]
public sealed partial record CollectSyncRunUnit(IEnumerable<int> Lines, LoopRun Loop)
{
    private IStep<Unit> Execute() => ForEach(Lines, item => LoopItems.RunLoopItemUnit(Loop.Start(item), Loop));
}

[Step]
public sealed partial record CollectAsyncRunUnit(IEnumerable<int> Lines, LoopRun Loop)
{
    private IStep<Unit> Execute() => ForEach(Lines, item => LoopItems.RunLoopItemAsyncUnit(Loop.Start(item), Loop));
}
