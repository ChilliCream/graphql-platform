using System.Collections.Immutable;
using Foam.Testing;
using static Foam.Flow;
namespace Foam.Tests.GeneratedValidate;

public sealed class GeneratedValidateTests
{
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(10);

    [Fact]
    public Task RunAsync_Should_ReturnEveryValue_When_AllStepsSucceed()
        => CompareExecutors(SumPair.Plan, async start => Assert.Equal(3, (await start(new(1, 2), default)).Value));

    [Fact]
    public Task RunAsync_Should_CollectTheErrorsInWrittenOrder_When_EveryStepFails()
        => CompareExecutors(
            SumTriple.Plan,
            async start =>
            {
                var result = await start(new(0, -1, -2), default);

                Assert.Equal(new ValidationFailed([new Weak(0), new Weak(-1), new Weak(-2)]), result.Error.Value);
                Assert.Equal(typeof(ValidationFailed), result.Error.Type);
            });

    [Theory]
    [InlineData(0, 2, 0)]
    [InlineData(1, -1, -1)]
    public Task RunAsync_Should_HoldOneError_When_OneStepFails(int first, int second, int rejected)
        => CompareExecutors(
            SumPair.Plan,
            async start =>
                Assert.Equal(
                    new ValidationFailed([new Weak(rejected)]),
                    (await start(new(first, second), default)).Error.Value));

    [Fact]
    public Task RunAsync_Should_CollectEveryError_When_NoStepCanSucceed()
        => CompareExecutors(
            RefusePair.Plan,
            async start =>
                Assert.Equal(
                    new ValidationFailed([new Weak(1), new Weak(2)]),
                    (await start(new(1, 2), default)).Error.Value));

    [Fact]
    public Task RunAsync_Should_FlattenTheErrors_When_ValidateIsNested()
        => CompareExecutors(
            SumNested.Plan,
            async start =>
            {
                var failed = await start(new(0, -1, -2), default);
                var succeeded = await start(new(1, 2, 3), default);

                Assert.Equal(new ValidationFailed([new Weak(0), new Weak(-1), new Weak(-2)]), failed.Error.Value);
                Assert.Equal(6, succeeded.Value);
            });

    [Fact]
    public Task RunAsync_Should_FlattenTheErrors_When_ACalledStepUsesValidate()
        => CompareExecutors(
            SumCalled.Plan,
            async start =>
                Assert.Equal(
                    new ValidationFailed([new Weak(0), new Weak(0), new Blank()]),
                    (await start(new(0, ""), default)).Error.Value));

    [Theory]
    [InlineData(1, 2, 3)]
    [InlineData(0, -1, -2)]
    public Task RunAsync_Should_HandTheErrorsToOrElse_When_ValidateIsItsSource(int first, int second, int expected)
        => CompareExecutors(
            RecoverPair.Plan,
            async start => Assert.Equal(expected, (await start(new(first, second), default)).Value));

    [Theory]
    [InlineData(1, 6)]
    [InlineData(0, 99)]
    public Task RunAsync_Should_CollectTheRecoveredValue_When_ABranchRecoversFromValidate(int first, int expected)
        => CompareExecutors(
            SumRecovered.Plan,
            async start => Assert.Equal(expected, (await start(new(first, 2, 3), default)).Value));

    [Fact]
    public Task RunAsync_Should_EndTheLoopAtTheFirstFailedItem_When_ValidateRunsInForEach()
        => CompareExecutors(
            SumEachItem.Plan,
            async start =>
            {
                var succeeded = await start(new([1, 2]), default);
                var failed = await start(new([2, -1, 0]), default);

                Assert.Equal([3, 5], succeeded.Value);
                Assert.Equal(new ValidationFailed([new Weak(-1), new Weak(0)]), failed.Error.Value);
            });

    [Fact]
    public Task RunAsync_Should_ContinueWithTheNextStep_When_AForEachBranchFails()
        => CompareExecutors(
            CheckItemsAndName.Plan,
            async start =>
            {
                var succeeded = await start(new([1, 2], "a"), default);
                var failed = await start(new([2, -1, 0], ""), default);

                Assert.Equal(4, succeeded.Value);
                Assert.Equal(new ValidationFailed([new Weak(-1), new Blank()]), failed.Error.Value);
            });

    [Fact]
    public Task RunAsync_Should_ContinueWithTheNextStep_When_AResourceOrAGroupBranchFails()
        => CompareExecutors(
            CheckScopedAndGrouped.Plan,
            async start =>
            {
                var lease = new Lease();

                var succeeded = await start(new(1, 2, 3, lease), default);
                var failed = await start(new(0, -1, -2, lease), default);

                Assert.Equal(6, succeeded.Value);
                // WhenAll ends with its first failure, so the group adds one error.
                Assert.Equal(new ValidationFailed([new Weak(0), new Weak(-1), new Weak(-2)]), failed.Error.Value);
                Assert.Equal(2, lease.Releases);
            });

    [Fact]
    public Task RunAsync_Should_KeepUnitInItsSlot_When_ABranchIsACheck()
        => CompareExecutors(
            CheckThenRead.Plan,
            async start =>
            {
                Assert.Equal(2, (await start(new(1, 2), default)).Value);
                Assert.Equal(
                    new ValidationFailed([new Weak(0), new Weak(-1)]),
                    (await start(new(0, -1), default)).Error.Value);
            });

    [Fact]
    public Task RunAsync_Should_BindEveryValue_When_ValidateHasEightBranches()
        => CompareExecutors(
            JoinEight.Plan,
            async start =>
            {
                Assert.Equal("1a2b3c4d:1a2b3c4d", (await start(new(1), default)).Value);
                Assert.Equal(
                    new ValidationFailed([new Weak(0), new Weak(0), new Weak(0), new Weak(0)]),
                    (await start(new(0), default)).Error.Value);
            });

    [Fact]
    public Task RunAsync_Should_LeaveAtOnce_When_AStepThrowsAfterAFailure()
        => CompareExecutors(
            ActAfterFailure.Plan,
            async start =>
            {
                var fault = new InvalidOperationException("fault");
                var later = 0;

                var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    start(new(() => throw fault, () => ++later), default)
                );

                Assert.Same(fault, error);
                Assert.Equal(0, later);
            });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RunAsync_Should_NotStartTheNextStep_When_TheCallerCancelsAfterAFailure(bool thrown)
        => CompareExecutors(
            ActAfterFailure.Plan,
            async start =>
            {
                using var caller = new CancellationTokenSource();
                var later = 0;
                var request = new ActAfterFailure(
                    () =>
                    {
                        caller.Cancel();
                        if (thrown)
                        {
                            caller.Token.ThrowIfCancellationRequested();
                        }

                        return 1;
                    },
                    () => ++later);

                var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    start(request, StepRuntime.Default.CreateContext(cancellationToken: caller.Token))
                );

                Assert.Equal(caller.Token, canceled.CancellationToken);
                Assert.Equal(0, later);
            });

    [Theory]
    [InlineData(5, new[] { -1 })]
    [InlineData(-5, new[] { -5, -1 })]
    public async Task RunAsync_Should_CollectInWrittenOrder_When_ABranchSuspends(int resumed, int[] rejected)
        => await CompareExecutors(
            CheckLater.Plan,
            async start =>
            {
                var pending = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                var later = 0;

                var run = start(new(pending.Task, () => ++later), default);
                var startedBeforeResume = later;
                var completedBeforeResume = run.IsCompleted;
                pending.SetResult(resumed);
                var result = await run.WaitAsync(s_limit, TestContext.Current.CancellationToken);

                Assert.False(completedBeforeResume);
                Assert.Equal(0, startedBeforeResume);
                Assert.Equal(1, later);
                Assert.Equal(
                    new ValidationFailed([.. rejected.Select(static value => (object)new Weak(value))]),
                    result.Error.Value);
            });

    [Fact]
    public void Run_Should_AllocateOnlyForTheWalk_When_ASynchronousValidateSucceeds()
    {
        // arrange
        var request = new CheckPair(1, 2);
        var continued = new SumPair(1, 2);
        var walk = CheckPair.Plan.WithoutCompiledMethods();
        Assert.True(CheckPair.Plan.Root.HasCompiledMethod);
        Assert.False(walk.Root.HasCompiledMethod);

        // act
        var compiled = Allocations.MeasureSmallestRound(
            () => request.RunAsync(default).Result.Value == (1, 2),
            iterations: 1000);
        var withContinuation = Allocations.MeasureSmallestRound(
            () => continued.RunAsync(default).Result.Value == 3,
            iterations: 1000);
        var walked = Allocations.MeasureSmallestRound(
            () => StepRuntime.Default.RunAsync(walk, request, default).Result.Value == (1, 2),
            iterations: 1000);

        // assert
        Assert.Equal(0, compiled);
        Assert.Equal(0, withContinuation);
        // The walk shares its root and its values between the frames of its operators.
        Assert.Equal(64_000, walked);
    }

    private static async Task CompareExecutors<TRoot, TResult>(
        Plan<TRoot, TResult> plan,
        Func<Func<TRoot, StepContext, Task<Result<TResult>>>, Task> verify)
        where TRoot : IStep<TResult>
    {
        Assert.True(plan.Root.HasCompiledMethod);
        var walk = plan.WithoutCompiledMethods();
        Assert.False(walk.Root.HasCompiledMethod);
        foreach (var selected in new[] { plan, walk })
        {
            await verify((root, context) => StepRuntime.Default.RunAsync(selected, root, context).AsTask());
        }
    }
}

public sealed record Weak(int Value);

public sealed record Blank;

public sealed class Lease
{
    public int Releases { get; set; }
}

internal static partial class Checks
{
    [Step]
    public readonly partial record struct CheckValue(int Value)
    {
        private Result<int> Execute() => Value > 0 ? Ok(Value) : Error(new Weak(Value));
    }

    [Step]
    public readonly partial record struct CheckName(string Name)
    {
        private Result<string> Execute() => Name.Length > 0 ? Ok(Name) : Error(new Blank());
    }

    [Step]
    public readonly partial record struct RequirePositive(int Value)
    {
        private Result<Unit> Execute() => Value > 0 ? Ok() : Error(new Weak(Value));
    }

    [Step]
    public readonly partial record struct Act(Func<int> Work)
    {
        private int Execute() => Work();
    }

    [Step]
    public readonly partial record struct CheckPending(Task<int> Pending)
    {
        private async ValueTask<Result<int>> Execute()
        {
            var value = await Pending;
            return value > 0 ? Ok(value) : Error(new Weak(value));
        }
    }

    [Step]
    public readonly partial record struct TakeLease(Lease Lease)
    {
        private Lease Execute() => Lease;
    }

    [Step]
    public readonly partial record struct ReturnLease(Lease Lease)
    {
        private Unit Execute()
        {
            Lease.Releases++;
            return default;
        }
    }
}

[Step]
public sealed partial record CheckPair(int First, int Second)
{
    private IStep<(int, int)> Execute() => Validate(Checks.CheckValue(First), Checks.CheckValue(Second));
}

[Step]
public sealed partial record SumPair(int First, int Second)
{
    private IStep<int> Execute()
        => Validate(Checks.CheckValue(First), Checks.CheckValue(Second)).Map((first, second) => first + second);
}

[Step]
public sealed partial record SumTriple(int First, int Second, int Third)
{
    private IStep<int> Execute()
        => Validate(Checks.CheckValue(First), Checks.CheckValue(Second), Checks.CheckValue(Third))
            .Map((first, second, third) => first + second + third);
}

[Step]
public sealed partial record SumNested(int First, int Second, int Third)
{
    private IStep<int> Execute()
        => Validate(Checks.CheckValue(First), Validate(Checks.CheckValue(Second), Checks.CheckValue(Third)))
            .Map((first, rest) => first + rest.Item1 + rest.Item2);
}

[Step]
public sealed partial record SumCalled(int Value, string Name)
{
    private IStep<int> Execute()
        => Validate(new SumPair(Value, Value), Checks.CheckName(Name)).Map((sum, name) => sum + name.Length);
}

[Step]
public sealed partial record RecoverPair(int First, int Second)
{
    private IStep<int> Execute()
        => Validate(Checks.CheckValue(First), Checks.CheckValue(Second))
            .Map((first, second) => first + second)
            .OrElse(error =>
                error switch
                {
                    ValidationFailed failed => Ok(-failed.Errors.Length)
                }
            );
}

[Step]
public sealed partial record SumRecovered(int First, int Second, int Third)
{
    private IStep<int> Execute()
        => Validate(
                Validate(Checks.CheckValue(First), Checks.CheckValue(Second))
                    .Map((first, second) => first + second)
                    .OrElse(error =>
                        error switch
                        {
                            ValidationFailed failed => Ok(96)
                        }
                    ),
                Checks.CheckValue(Third))
            .Map((recovered, third) => recovered + third);
}

[Step]
public sealed partial record SumEachItem(int[] Values)
{
    private IStep<ImmutableArray<int>> Execute()
        => ForEach(
            Values,
            value =>
                Validate(Checks.CheckValue(value), Checks.CheckValue(value + 1))
                    .Map((first, second) => first + second));
}

[Step]
public sealed partial record CheckItemsAndName(int[] Values, string Name)
{
    private IStep<int> Execute()
        => Validate(ForEach(Values, value => Checks.CheckValue(value)), Checks.CheckName(Name))
            .Map((values, name) => values.Sum() + name.Length);
}

[Step]
public sealed partial record CheckScopedAndGrouped(int First, int Second, int Third, Lease Lease)
{
    private IStep<int> Execute()
        => Validate(
                Using(Checks.TakeLease(Lease), _ => Checks.CheckValue(First), lease => Checks.ReturnLease(lease)),
                WhenAll(Checks.CheckValue(Second), Checks.CheckValue(1)),
                Checks.CheckValue(Third))
            .Map((first, grouped, third) => first + grouped.Item1 + third);
}

[Step]
public sealed partial record RefusePair(int First, int Second)
{
    private IStep<int> Execute()
        => Validate(
                Ok(First).Then<int, Result<Unit>>(value => Error(new Weak(value))),
                Ok(Second).Then<int, Result<Unit>>(value => Error(new Weak(value))))
            .Map((_, _) => 1);
}

[Step]
public sealed partial record CheckThenRead(int First, int Second)
{
    private IStep<int> Execute()
        => Validate(Checks.RequirePositive(First), Checks.CheckValue(Second)).Map((_, second) => second);
}

[Step]
public sealed partial record JoinEight(int Value)
{
    private IStep<string> Execute()
        => Validate(
                Checks.CheckValue(Value),
                Checks.CheckName("a"),
                Checks.CheckValue(Value + Value),
                Checks.CheckName("b"),
                Checks.CheckValue(Value * 3),
                Checks.CheckName("c"),
                Checks.CheckValue(Value * 4),
                Checks.CheckName("d"))
            .Do((a, b, c, d, e, f, g, h) => Checks.RequirePositive(a))
            .Then((a, b, c, d, e, f, g, h) => Validate(Checks.CheckName($"{a}{b}{c}{d}{e}{f}{g}{h}"), Ok(a)))
            .Map((joined, _) => $"{joined}:{joined}");
}

[Step]
public sealed partial record ActAfterFailure(Func<int> Work, Func<int> Later)
{
    private IStep<int> Execute()
        => Validate(Checks.CheckValue(0), Checks.Act(Work), Checks.Act(Later))
            .Map((first, work, later) => first + work + later);
}

[Step]
public sealed partial record CheckLater(Task<int> Pending, Func<int> Later)
{
    private IStep<int> Execute()
        => Validate(Checks.CheckPending(Pending), Checks.CheckValue(-1), Checks.Act(Later))
            .Map((pending, checkedValue, later) => pending + checkedValue + later);
}
