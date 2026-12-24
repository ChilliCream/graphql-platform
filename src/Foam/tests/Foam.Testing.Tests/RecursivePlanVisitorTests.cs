using Foam.Tests;
using static Foam.Flow;

namespace Foam.Testing.Tests;

public sealed class RecursivePlanVisitorTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Rewrite_Should_RebuildEveryLevel_When_APlanIsRecursive(bool mutual, bool marked)
    {
        // arrange
        var plan = CreatePlan(mutual, marked);
        var visitor = new RebuildCallsVisitor();
        var rewritten = plan.Rewrite(visitor);

        // act
        var result = await StepRuntime.Default.ExecuteAsync(rewritten, new Countdown(3), default);
        var text = rewritten.ToText();

        // assert
        Assert.Equal(2, result.Value);
        Assert.Equal(2, visitor.Steps.Count(step => step is Payment));
        Assert.Equal(3, visitor.Steps.Count(step => step is Countdown));
        Assert.Contains("(recursive link)", text);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Rewrite_Should_FailAtTheBaseCase_When_AVisitorPutsAFailureInADeepCall(bool mutual, bool marked)
    {
        // arrange
        var plan = CreatePlan(mutual, marked);
        var declined = new Declined();
        var failure = PlanNode.Fail<Countdown, int>((ref _, _) => Error(declined));
        var rewritten = plan.Rewrite(new ReplacePayment(failure));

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
        var replaced = plan.ReplaceAsync<Payment, Replacement, int>(static _ => new(Task.CompletedTask));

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
    public async Task Rewrite_Should_ReplaceDeepCalls_When_AVisitorPutsAValueInThem(bool mutual, bool marked)
    {
        // arrange
        var plan = CreatePlan(mutual, marked);
        var rewritten = plan.Rewrite(new ReplacePayment(PlanNode.Ok<Countdown, int>(100)));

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
    public async Task ReplaceAsync_Should_WaitAtADeepCall_When_TheReplacementSuspends(bool mutual, bool marked)
    {
        // arrange
        var plan = CreatePlan(mutual, marked);
        var release = new TaskCompletionSource();
        var entered = 0;
        var rewritten =
            plan.ReplaceAsync<Payment, Replacement, int>(_ =>
            {
                entered++;
                return new(release.Task);
            });

        // act
        var run = StepRuntime.Default.ExecuteAsync(rewritten, new Countdown(3), default).AsTask();
        var (enteredBefore, completedBefore) = (entered, run.IsCompleted);
        release.SetResult();
        var result = await run;

        // assert
        Assert.Equal((1, false), (enteredBefore, completedBefore));
        Assert.Equal(2, entered);
        Assert.Equal(101, result.Value);
    }

    // Puts the same node in place of every call of Payment.
    private sealed class ReplacePayment(PlanNode<Countdown, int> replacement) : PlanVisitor
    {
        protected override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
            => node is CallNode<Countdown, Payment, int> ? replacement : base.VisitCall(node);
    }

    private sealed record Replacement(Task Release) : IStep<int>
    {
        private static readonly Plan<Replacement, int> s_plan = new(
            PlanNode.LeafAsync<Replacement, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private async ValueTask<Result<int>> Execute(StepContext context)
        {
            await Release;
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
