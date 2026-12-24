using static Foam.Flow;

namespace Foam.Testing.Tests;

public sealed class RecursivePlanVisitorTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task RecordCalls_Should_RecordEveryLevel_When_APlanIsRecursive(bool mutual, bool marked)
    {
        // arrange
        var plan = CreatePlan(mutual, marked);
        var recorded = plan.RecordCalls(out var log);

        // act
        var result = await StepRuntime.Default.ExecuteAsync(recorded, new Countdown(3), default);
        var text = recorded.ToText();

        // assert
        Assert.Equal(2, result.Value);
        Assert.Equal(2, log.Calls.Count(c => c.StepType == typeof(Payment)));
        Assert.Equal(3, log.Calls.Count(c => c.StepType == typeof(Countdown)));
        Assert.Contains("(recursive link)", text);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task FailStep_Should_InjectAtTheBaseCase_When_APlanIsRecursive(bool mutual, bool marked)
    {
        // arrange
        var plan = CreatePlan(mutual, marked);
        var declined = new Declined();
        var rewritten = plan.FailStep(StepSelector.OfType<Payment>(), declined);

        // act
        var original = await StepRuntime.Default.ExecuteAsync(plan, new Countdown(3), default);
        var result = await StepRuntime.Default.ExecuteAsync(rewritten, new Countdown(3), default);

        // assert
        Assert.Equal(2, original.Value);
        Assert.False(result.IsOk);
        Assert.Same(declined, result.Error.Value);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ReplaceAsync_Should_ReplaceDeepCalls_When_APlanIsRecursive(bool mutual, bool marked)
    {
        // arrange
        var plan = CreatePlan(mutual, marked);
        var replaced = plan.ReplaceAsync<Payment, Replacement, int>(static _ => new());

        // act
        var result = await StepRuntime.Default.ExecuteAsync(replaced, new Countdown(3), default);

        // assert
        Assert.Equal(101, result.Value);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ReplaceStep_Should_ReplaceDeepCalls_When_APlanIsRecursive(bool mutual, bool marked)
    {
        // arrange
        var plan = CreatePlan(mutual, marked);
        var rewritten = plan.ReplaceStep(StepSelector.OfType<Payment>(), 100);

        // act
        var result = await StepRuntime.Default.ExecuteAsync(rewritten, new Countdown(3), default);

        // assert
        Assert.Equal(101, result.Value);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task SuspendStep_Should_WaitAtADeepCall_When_APlanIsRecursive(bool mutual, bool marked)
    {
        // arrange
        var plan = CreatePlan(mutual, marked);
        var rewritten = plan.SuspendStep(StepSelector.OfType<Payment>(), out var gate);

        // act
        var run = StepRuntime.Default.ExecuteAsync(rewritten, new Countdown(3), default);
        try
        {
            Assert.True(gate.Entered.IsCompletedSuccessfully);
            Assert.False(run.IsCompleted);
        }
        finally
        {
            gate.Release();
        }

        // assert
        Assert.Equal(2, (await run).Value);
    }

    private sealed record Replacement : IStep<int>
    {
        private static readonly Plan<Replacement, int> s_plan = new(
            PlanNode.LeafAsync<Replacement, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private async ValueTask<Result<int>> Execute(StepContext context)
        {
            await Task.Yield();
            return Ok(100);
        }
    }

    private sealed record Countdown(int Remaining) : IStep<int>
    {
        private static readonly Plan<Countdown, int> s_plan = new(
            PlanNode.LeafAsync<Countdown, int>(static (ref _, context) => Execute(context), CallContract.Empty, []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private static ValueTask<Result<int>> Execute(StepContext context) => throw new NotSupportedException();
    }

    private sealed record Payment : IStep<int>
    {
        private static readonly Plan<Payment, int> s_plan = new(
            PlanNode.LeafAsync<Payment, int>(
                static (ref step, context) => new(step.Execute(context)),
                CallContract.Empty,
                [],
                isSynchronous: true));

        IPlan<int> IStep<int>.Plan => s_plan;

        public Result<int> Execute(StepContext context) => Ok(1);
    }

    private sealed record Declined;

    private static Plan<Countdown, int> CreatePlan(bool mutual, bool marked)
    {
        PlanNode<Countdown, int> left = null!;
        PlanNode<Countdown, int> right = null!;
        var payment =
            PlanNode.CallAsync<Countdown, Payment, int>(static (ref _, _) => new(), declaredErrors: [typeof(Declined)]);
        var leftCall = Link(() => mutual ? right : left);
        var rightCall = Link(() => left);
        var terminal = PlanNode.Ok<Countdown, bool>(static (ref root, _) => root.Remaining <= 1);
        // Only the two deepest levels run Payment, so neither first-level rewrite is sufficient.
        var value = PlanNode.Parameter<int>("value");
        var add = PlanNode.Ok<Countdown, int>((ref _, scope) => scope.Get(value) + 1, parametersRead: [value]);
        var returnPayment = PlanNode.Conditional(
            PlanNode.Ok<Countdown, bool>(static (ref root, _) => root.Remaining == 0),
            payment,
            PlanNode.Then(
                payment,
                PlanNode.Lambda(
                    PlanNode.Parameter<int>("payment"),
                    PlanNode.Then(leftCall, PlanNode.Lambda(value, add)))));
        left = PlanNode.Conditional(terminal, returnPayment, leftCall);
        right = PlanNode.Conditional(terminal, returnPayment, rightCall);
        return new(left);

        CallNode<Countdown, Countdown, int> Link(Func<PlanNode<Countdown, int>> callee)
        {
            StepFactory<Countdown, Countdown> descend = static (ref root, _) => new(root.Remaining - 1);
            return marked
                ? PlanNode.CallRecursive<Countdown, Countdown, int>(descend, callee)
                : PlanNode.Call<Countdown, Countdown, int>(descend, callee);
        }
    }
}
