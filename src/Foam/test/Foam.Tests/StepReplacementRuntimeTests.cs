using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;
using static Foam.Flow;

namespace Foam.Tests;

// The lookup itself, with plans and callers written by hand. StepReplacementTests covers generated steps.
public sealed class StepReplacementRuntimeTests
{
    [Theory]
    [InlineData(null, 2100)]
    [InlineData(1, 211)]
    [InlineData(2, 220)]
    [InlineData(3, 23)]
    public async Task ExecuteAsync_Should_ReplaceTheNumberedCall_When_TheReplacementNamesOne(int? call, int expected)
    {
        // arrange
        var replacement = new StepReplacement.For<AddOne, int>(static (step, _) => new(Ok(step.Value * 10)));
        var plan = new Plan<Caller, int>(
            Sequence(
                static (create, parameters) => PlanNode.CallAsync<Caller, AddOne, int>(create, parameters, call: 1),
                static (create, parameters) => PlanNode.CallAsync<Caller, AddOne, int>(create, parameters, call: 2)));
        var runtime = new StepRuntime(replacement.In<Caller>(call));

        // act
        var result = await runtime.ExecuteAsync(plan, new Caller(21), default);

        // assert
        Assert.Equal(expected, result.Value);
    }

    [Fact]
    public async Task ExecuteAsync_Should_NotReplaceTheCall_When_TheReplacementNamesANumberAndTheCallHasNone()
    {
        // arrange
        var plan = new Plan<Caller, int>(
            PlanNode.CallAsync<Caller, AddOne, int>(static (ref caller, _) => new(caller.Value)));

        // act
        var numbered = await new StepRuntime(Constant(5).In<Caller>(call: 1)).ExecuteAsync(plan, new(1), default);
        var any = await new StepRuntime(Constant(5).In<Caller>()).ExecuteAsync(plan, new(1), default);

        // assert
        Assert.Equal((2, 5), (numbered.Value, any.Value));
    }

    [Theory]
    [InlineData("shared")]
    [InlineData("concrete")]
    [InlineData("recursive")]
    public async Task ExecuteAsync_Should_ReplaceTheComposition_When_ThePlanLinksIt(string link)
    {
        // arrange
        StepFactory<Caller, AddOne> create = static (ref caller, _) => new(caller.Value);
        var callee = new AddOne(0).TypedPlan.Root;
        PlanNode<Caller, int> root = link switch
        {
            "shared" => PlanNode.Call(create, () => callee, call: 1),
            "concrete" => PlanNode.Call(create, callee, call: 1),
            "recursive" => PlanNode.CallRecursive(create, () => callee, call: 1),
            _ => throw new ArgumentOutOfRangeException(nameof(link))
        };
        var plan = new Plan<Caller, int>(root);

        // act
        var normal = await StepRuntime.Default.ExecuteAsync(plan, new(1), default);
        var first = await new StepRuntime(Constant(5).In<Caller>(call: 1)).ExecuteAsync(plan, new(1), default);
        var second = await new StepRuntime(Constant(5).In<Caller>(call: 2)).ExecuteAsync(plan, new(1), default);

        // assert
        Assert.Equal((2, 5, 2), (normal.Value, first.Value, second.Value));
    }

    [Fact]
    public async Task ExecuteAsync_Should_MatchTheRealType_When_TheCallKnowsOnlyTheInterface()
    {
        // arrange
        var plan = new Plan<Caller, int>(
            PlanNode.CallAsync<Caller, IStep<int>, int>(static (ref caller, _) => new AddOne(caller.Value)));
        var runtime = new StepRuntime(
            new StepReplacement.For<AddOne, int>(static (step, _) => new(Ok(step.Value * 10))));

        // act
        var walked = await runtime.ExecuteAsync(plan, new(7), default);
        var called = await runtime
            .CreateContext(cancellationToken: TestContext.Current.CancellationToken)
            .CallAsync<int, IStep<int>>(new AddOne(7), typeof(Caller), 1);

        // assert
        Assert.Equal((70, 70), (walked.Value, called.Value));
    }

    [Fact]
    public async Task CallAsync_Should_LimitTheReplacement_When_ItNamesTheCallerAndTheCall()
    {
        // arrange
        var context = new StepRuntime(Constant(5).In<Caller>(call: 2)).CreateContext(
            cancellationToken: TestContext.Current.CancellationToken);

        // act
        var first = await context.CallAsync<int, AddOne>(new(1), typeof(Caller), 1);
        var second = await context.CallAsync<int, AddOne>(new(1), typeof(Caller), 2);
        var elsewhere = await context.CallAsync<int, AddOne>(new(1), typeof(AddOne), 2);

        // assert
        Assert.Equal((2, 5, 2), (first.Value, second.Value, elsewhere.Value));
    }

    [Fact]
    public async Task InvokeAsync_Should_UseOnlyReplacementsWithoutACaller_When_CodeInvokesAStep()
    {
        // arrange
        var limited = new StepRuntime(Constant(5).In<Caller>()).CreateContext(
            cancellationToken: TestContext.Current.CancellationToken);
        var general = new StepRuntime(Constant(5)).CreateContext(
            cancellationToken: TestContext.Current.CancellationToken);

        // act
        var original = await limited.InvokeAsync(new AddOne(1));
        var replaced = await general.InvokeAsync(new AddOne(1));

        // assert
        Assert.Equal((2, 5), (original.Value, replaced.Value));
    }

    [Fact]
    public async Task ExecuteAsync_Should_RunTheGivenStep_When_AReplacementMatchesIt()
    {
        // arrange
        var executor = new StepExecutor(new StepRuntime(Constant(5)));

        // act
        var result = await executor.ExecuteAsync(new AddOne(1), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(2, result.Value);
    }

    [Fact]
    public async Task CallAsync_Should_RunTheFirstMatch_When_SeveralReplacementsMatch()
    {
        // arrange
        var context = new StepRuntime(Constant(1).In<AddOne>(), Constant(2), Constant(3)).CreateContext(
            cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await context.CallAsync<int, AddOne>(new(1), typeof(Caller), 1);

        // assert
        Assert.Equal(2, result.Value);
    }

    [Fact]
    public async Task CallAsync_Should_RunTheStep_When_ItIsUnobserved()
    {
        // arrange
        var context = new StepRuntime(
            new StepReplacement.For<Result<int>, int>(static (_, _) => new(Ok(5)))).CreateContext(
            cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await context.CallAsync<int, Result<int>>(Ok(1), typeof(Caller), 1);

        // assert
        Assert.Equal(1, result.Value);
    }

    [Fact]
    public async Task CallAsync_Should_Throw_When_TheReplacementReturnsNoOutcome()
    {
        // arrange
        var context = new StepRuntime(new StepReplacement.For<AddOne, int>(static (_, _) => default)).CreateContext(
            cancellationToken: TestContext.Current.CancellationToken);

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await context.CallAsync<int, AddOne>(new(1), typeof(Caller), 1)
        );

        // assert
        Assert.Equal("The replacement returned no outcome.", error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replacement_Should_NotRun_When_TheFactoryCancels(bool compiled)
    {
        // arrange
        using var source = new CancellationTokenSource();
        var runs = 0;
        var runtime = new StepRuntime(new StepReplacement.For<AddOne, int>((_, _) => new(Ok(++runs))));
        var context = runtime.CreateContext(cancellationToken: source.Token);
        var plan = new Plan<Caller, int>(PlanNode.CallAsync<Caller, AddOne, int>((ref _, _) => Create()));

        // act
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            _ = compiled
                ? await context.CallAsync<int, AddOne>(Create(), typeof(Caller), 1)
                : await runtime.ExecuteAsync(plan, new(1), context)
        );

        // assert
        Assert.Equal(source.Token, error.CancellationToken);
        Assert.Equal(0, runs);

        AddOne Create()
        {
            source.Cancel();
            return new(1);
        }
    }

    [Fact]
    public async Task ExecuteAsync_Should_AwaitTheReplacement_When_EveryAuthoredStepIsSynchronous()
    {
        // arrange
        var resume = new TaskCompletionSource();
        var plan = new Plan<Caller, int>(
            Sequence(
                static (create, parameters) =>
                    PlanNode.CallAsync<Caller, AddOne, int>(create, parameters, call: 1, isSynchronous: true),
                static (create, parameters) =>
                    PlanNode.CallAsync<Caller, AddOne, int>(create, parameters, call: 2, isSynchronous: true)));
        var runtime = new StepRuntime(
            new StepReplacement.For<AddOne, int>(
                async (step, _) =>
                {
                    await resume.Task;
                    return Ok(step.Value + 100);
                }).In<Caller>(call: 1));

        // act
        var pending = runtime.ExecuteAsync(plan, new Caller(1), default);
        var waits = !pending.IsCompleted;
        resume.SetResult();
        var result = await pending;

        // assert
        Assert.True(plan.Root.IsSynchronous);
        Assert.True(waits);
        Assert.Equal(102, result.Value);
    }

    [Fact]
    public void Constructor_Should_RejectNull()
    {
        // act
        var delegateError = Assert.Throws<ArgumentNullException>(() => new StepReplacement.For<AddOne, int>(null!));
        var firstError = Assert.Throws<ArgumentNullException>(() => new StepRuntime((StepReplacement)null!));
        var moreError = Assert.Throws<ArgumentNullException>(() => new StepRuntime(Constant(1), Constant(2), null!));

        // assert
        Assert.Equal(
            ("run", "replacement", "more"),
            (delegateError.ParamName, firstError.ParamName, moreError.ParamName));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void In_Should_RejectTheCall_When_ItIsLessThanOne(int call)
    {
        // act
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => Constant(1).In<Caller>(call));

        // assert
        Assert.Equal("call", error.ParamName);
    }

    [Fact]
    public async Task In_Should_LeaveTheOriginalUnlimited()
    {
        // arrange
        var original = Constant(5);
        _ = original.In<AddOne>();

        // act
        var result = await new StepRuntime(original)
            .CreateContext(cancellationToken: TestContext.Current.CancellationToken)
            .CallAsync<int, AddOne>(new(1), typeof(Caller), 1);

        // assert
        Assert.Equal(5, result.Value);
    }

    [Fact]
    public async Task AddFoam_Should_ResolveTheRuntime_When_ItHasSeveralConstructors()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddFoam();
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetRequiredService<StepRuntime>();

        // assert
        Assert.Equal(2, (await runtime.ExecuteAsync(new AddOne(1), default)).Value);
    }

    private static StepReplacement Constant(int value)
        => new StepReplacement.For<AddOne, int>((_, _) => new(Ok(value)));

    // Calls AddOne with the request and then with the value of the first call.
    private static PlanNode<Caller, int> Sequence(
        Func<StepFactory<Caller, AddOne>, ImmutableArray<ParameterNode>, PlanNode<Caller, int>> first,
        Func<StepFactory<Caller, AddOne>, ImmutableArray<ParameterNode>, PlanNode<Caller, int>> second)
    {
        var value = PlanNode.Parameter<int>("value");
        return PlanNode.Then(
            first(static (ref caller, _) => new(caller.Value), []),
            PlanNode.Lambda(value, second((ref _, scope) => new(scope.Get(value)), [value])));
    }

    private readonly record struct Caller(int Value) : IStep<int>
    {
        IPlan<int> IStep<int>.Plan => throw new NotSupportedException();
    }

    private sealed record AddOne(int Value) : IStep<int>
    {
        private static readonly Plan<AddOne, int> s_plan = new(
            PlanNode.LeafAsync<AddOne, int>(
                static (ref step, _) => new(Ok(step.Value + 1)),
                CallContract.Empty,
                [],
                isSynchronous: true));

        public Plan<AddOne, int> TypedPlan => s_plan;

        IPlan<int> IStep<int>.Plan => s_plan;
    }
}
