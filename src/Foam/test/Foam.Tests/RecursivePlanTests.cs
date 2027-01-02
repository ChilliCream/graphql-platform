using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using static Foam.Flow;

namespace Foam.Tests;

public sealed class RecursivePlanTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task Replace_Should_ReplaceEveryLevel_When_ThePlanIsRecursive(bool mutual, bool deep, bool marked)
    {
        // arrange
        var (plan, payment) = CreatePlan(mutual, deep, marked);
        var replacement = PlanNode.Ok<Countdown, int>(100);

        // act
        var rewritten = plan.Replace(payment, replacement);
        var result = await StepRuntime.Default.ExecuteAsync(rewritten, new Countdown(3), default);
        var original = await StepRuntime.Default.ExecuteAsync(plan, new Countdown(3), default);

        // assert
        Assert.Equal(mutual ? 202 : 400, result.Value);
        Assert.Equal(4, original.Value);
    }

    [Fact]
    public async Task Rewrite_Should_Terminate_When_AVisitorFollowsLegacyLinksDirectly()
    {
        // arrange
        var (plan, payment) = CreatePlan(mutual: true);

        // act
        var rewritten = plan.Rewrite(new HandFollowingVisitor(payment));
        var result = await StepRuntime.Default.ExecuteAsync(rewritten, new Countdown(3), default);

        // assert
        Assert.Equal(103, result.Value);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Rewrite_Should_KeepTheOriginalRoot_When_NoRecursiveNodeChanges(bool mutual, bool marked)
    {
        // arrange
        var (plan, _) = CreatePlan(mutual, marked: marked);

        // act
        var rewritten = plan.Rewrite(new IdentityVisitor());
        var validation = rewritten.Validate(new EmptyServices());

        // assert
        Assert.Same(plan.Root, rewritten.Root);
        Assert.True(validation.IsAvailable);
        Assert.Empty(validation.MissingServices);
    }

    [Fact]
    public async Task RunAsync_Should_RunTheAttachedMethod_When_AStaticPlanLinksToItself()
    {
        // arrange
        var plan = StaticCountdown.Plan;

        // act
        var compiled = await StepRuntime.Default.ExecuteAsync(plan, new StaticCountdown(3), default);
        var walked = await StepRuntime.Default.ExecuteAsync(
            plan.RewriteWithoutCompiledMethods(),
            new StaticCountdown(3),
            default);

        // assert
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.False(plan.Root.IsSynchronous);
        Assert.Equal(30, compiled.Value);
        Assert.Equal(3, walked.Value);
    }

    [Fact]
    public void RewriteWithoutCompiledMethods_Should_KeepRecursiveLinks_When_StrippingTheCallee()
    {
        // arrange
        var resolutions = 0;
        var plan = new Plan<Countdown, int>(
            PlanNode.CallRecursive<Countdown, Countdown, int>(static (ref root, _) => root, Resolve));
        var call = Assert.IsType<CallNode<Countdown, Countdown, int>>(plan.Root, exactMatch: false);

        // act
        var rewritten = plan.RewriteWithoutCompiledMethods();
        var updatedFactory = call.Update(static (ref _, _) => new(0), []);
        var stripped = Assert.IsType<CallNode<Countdown, Countdown, int>>(rewritten.Root, exactMatch: false);

        // assert
        Assert.False(call.IsSynchronous);
        Assert.False(stripped.IsSynchronous);
        Assert.False(updatedFactory.IsSynchronous);
        Assert.Equal(0, resolutions);
        Assert.False(stripped.Plan!.HasCompiledMethod);
        Assert.Equal(1, resolutions);
        Assert.True(call.Update(PlanNode.Ok<Countdown, int>(3)).IsSynchronous);

        PlanNode<Countdown, int> Resolve()
        {
            resolutions++;
            return PlanNode.Ok<Countdown, int>(1).WithCompiledAsync(static (ref _, _) => new(Ok(2)));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Replace_Should_ThrowFOAM920_When_ARecursiveCalleeReadsACallerVariable(bool mutual, bool marked)
    {
        // arrange
        var (plan, payment) = CreatePlan(mutual, marked: marked);
        var callerValue = PlanNode.Parameter<int>("callerValue");
        var call = PlanNode.Call<Countdown, Countdown, int>(static (ref root, _) => root, () => plan.Root);
        var caller = new Plan<Countdown, int>(
            PlanNode.Then(PlanNode.Ok<Countdown, int>(7), PlanNode.Lambda(callerValue, call)));
        var replacement =
            PlanNode.Ok<Countdown, int>((ref _, scope) => scope.Get(callerValue), parametersRead: [callerValue]);

        // act
        var error = Assert.Throws<InvalidOperationException>(() => caller.Replace(payment, replacement));

        // assert
        Assert.Equal("FOAM920", error.Data["foam.code"]);
        Assert.Contains("callerValue", error.Message);
        Assert.Contains(
            "Pass the value through the step's inputs. A recursive call does not pass the caller's variables.",
            error.Message);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 3)]
    [InlineData(false, 5)]
    [InlineData(true, 1)]
    [InlineData(true, 3)]
    [InlineData(true, 5)]
    public async Task Rewrite_Should_PreserveCallerReadsAtEveryLevel_When_TheCycleRebindsThem(
        bool introducesRead,
        int levels)
    {
        // arrange
        var value = PlanNode.Parameter<int>("value");
        var amount = PlanNode.Parameter<int>("amount");
        var rest = PlanNode.Parameter<int>("rest");
        var unrelated = PlanNode.Ok<Countdown, bool>(true);
        var reader = PlanNode.Ok<Countdown, int>((ref _, scope) => scope.Get(value), parametersRead: [value]);
        var payment = introducesRead ? PlanNode.Ok<Countdown, int>(1) : reader;
        PlanNode<Countdown, int> caller = null!;
        var back =
            PlanNode.CallRecursive<Countdown, Countdown, int>(
                static (ref root, _) => new(root.Remaining - 1),
                () => caller);
        var terminal = PlanNode.Ok<Countdown, bool>(static (ref root, _) => root.Remaining == 1);
        var current = PlanNode.Ok<Countdown, int>((ref _, scope) => scope.Get(amount), parametersRead: [amount]);
        var sum =
            PlanNode.Ok<Countdown, int>(
                (ref _, scope) => scope.Get(amount) + scope.Get(rest),
                parametersRead: [amount, rest]);
        var body = PlanNode.Then(
            payment,
            PlanNode.Lambda(
                amount,
                PlanNode.Conditional(terminal, current, PlanNode.Then(back, PlanNode.Lambda(rest, sum)))));
        var callee = PlanNode.Conditional(unrelated, body, PlanNode.Ok<Countdown, int>(0));
        var forward = PlanNode.Call<Countdown, Countdown, int>(static (ref root, _) => root, callee);
        caller = PlanNode.Then(PlanNode.Ok<Countdown, int>(7), PlanNode.Lambda(value, forward));
        var plan = new Plan<Countdown, int>(caller);
        var input = new Countdown(levels);

        // act
        var original = await StepRuntime.Default.ExecuteAsync(plan, input, default);
        var withReader = introducesRead ? plan.Replace(payment, reader) : plan;
        var replaced = withReader.Replace(unrelated, PlanNode.Ok<Countdown, bool>(true));
        var visitor = new RebuildCallsVisitor();
        var rebuilt = withReader.Rewrite(visitor);
        var replacedResult = await StepRuntime.Default.ExecuteAsync(replaced, input, default);
        var rebuiltResult = await StepRuntime.Default.ExecuteAsync(rebuilt, input, default);

        // assert
        Assert.Equal((introducesRead ? 1 : 7) * levels, original.Value);
        Assert.Equal(7 * levels, replacedResult.Value);
        Assert.Equal(replacedResult.Value, rebuiltResult.Value);
        Assert.Equal(2 * levels - 1, visitor.Steps.Count);
    }

    [Fact]
    public void Replace_Should_ThrowFOAM920_When_ARecursiveLinkCannotPassTheBinding()
    {
        // arrange
        var callerValue = PlanNode.Parameter<int>("callerValue");
        var payment = PlanNode.Ok<Countdown, int>(1);
        PlanNode<Countdown, int> left = null!;
        StepFactory<Countdown, Countdown> descend = static (ref root, _) => new(root.Remaining - 1);
        var right = PlanNode.Conditional(
            PlanNode.Ok<Countdown, bool>(static (ref root, _) => root.Remaining == 0),
            payment,
            PlanNode.CallRecursive<Countdown, Countdown, int>(descend, () => left));
        var forward = PlanNode.CallRecursive<Countdown, Countdown, int>(descend, () => right);
        left = PlanNode.Then(PlanNode.Ok<Countdown, int>(7), PlanNode.Lambda(callerValue, forward));
        var plan = new Plan<Countdown, int>(left);
        var replacement =
            PlanNode.Ok<Countdown, int>((ref _, scope) => scope.Get(callerValue), parametersRead: [callerValue]);

        // act
        var error = Assert.Throws<InvalidOperationException>(() => plan.Replace(payment, replacement));

        // assert
        Assert.Equal("FOAM920", error.Data["foam.code"]);
        Assert.Contains("callerValue", error.Message);
        Assert.Contains(
            "Pass the value through the step's inputs. A recursive call does not pass the caller's variables.",
            error.Message);
    }

    [Fact]
    public async Task RunAsync_Should_GiveTheCalleeAnEmptyScope_When_TheCallIsRecursive()
    {
        // arrange
        var value = PlanNode.Parameter<int>("value");
        var reader = PlanNode.Ok<Countdown, int>((ref _, scope) => scope.Get(value), parametersRead: [value]);
        var call =
            PlanNode.CallRecursive<Countdown, Countdown, int>(
                (ref _, scope) => new(scope.Get(value)),
                () => reader,
                parametersRead: [value]);
        var plan = new Plan<Countdown, int>(
            PlanNode.Then(PlanNode.Ok<Countdown, int>(7), PlanNode.Lambda(value, call)));

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await StepRuntime.Default.ExecuteAsync(plan, new Countdown(0), default)
        );

        // assert
        Assert.Equal("FOAM919", error.Data["foam.code"]);
        Assert.Contains("'value'", error.Message);
    }

    [Fact]
    public async Task Replace_Should_KeepAForwardLinkRecursive_When_ItsCalleeIsRelinked()
    {
        // arrange
        var original = PlanNode.Ok<Countdown, int>(1);
        PlanNode<Countdown, int> root = null!;
        var back =
            PlanNode.CallRecursive<Countdown, Countdown, int>(
                static (ref input, _) => new(input.Remaining - 1),
                () => root);
        var forward = PlanNode.CallRecursive<Countdown, Countdown, int>(static (ref input, _) => input, () => back);
        root = PlanNode.Conditional(
            PlanNode.Ok<Countdown, bool>(static (ref input, _) => input.Remaining == 0),
            original,
            forward);
        var plan = new Plan<Countdown, int>(root);

        // act
        var rewritten = plan.Replace(original, PlanNode.Ok<Countdown, int>(7));
        var result = await StepRuntime.Default.ExecuteAsync(rewritten, new Countdown(3), default);

        // assert
        var conditional = Assert.IsType<ConditionalNode<Countdown, int>>(rewritten.Root);
        var rewrittenForward =
            Assert.IsType<CallNode<Countdown, Countdown, int>>(conditional.IfFalse, exactMatch: false);
        Assert.Equal(forward.GetType(), rewrittenForward.GetType());
        Assert.NotSame(forward.Plan, rewrittenForward.Plan);
        Assert.Equal(7, result.Value);
    }

    [Fact]
    public async Task RunAsync_Should_ThrowFOAM927_When_RecursionIsTooDeep()
    {
        // arrange
        PlanNode<Countdown, int> root = null!;
        var lowStackCalls = 0;
        var call =
            PlanNode.CallRecursive<Countdown, Countdown, int>(Next, () => root, location: new("Countdown.cs", 4, 8));
        root = PlanNode.Conditional(
            PlanNode.Ok<Countdown, bool>(static (ref request, _) => request.Remaining == 0),
            PlanNode.Ok<Countdown, int>(1),
            call);
        var plan = new Plan<Countdown, int>(root);
        var completion = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(RunWithoutEnd, 512 * 1024);
        thread.IsBackground = true;

        // act
        thread.Start();
        var error =
            Assert.IsType<InvalidOperationException>(
                await completion.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));
        var resumed = await StepRuntime.Default.ExecuteAsync(plan, new Countdown(3), default);

        // assert
        Assert.Equal("FOAM927", error.Data["foam.code"]);
        Assert.EndsWith("Countdown", Assert.IsType<string>(error.Data["foam.step"]));
        Assert.Equal("Countdown.cs(4,8)", error.Data["foam.location"]);
        Assert.Contains("A recursive call is too deep.", error.Message);
        Assert.Contains("The stack has no room for another call.", error.Message);
        Assert.Equal(1, resumed.Value);

        Countdown Next(ref Countdown request, Scope _)
        {
            if (request.Remaining >= 0)
            {
                return new(request.Remaining - 1);
            }

            // With the product check removed, stop inside the runtime's reserved stack space
            // instead of ending the test host. Give dispatch a full level to detect low stack first.
            lowStackCalls = RuntimeHelpers.TryEnsureSufficientExecutionStack() ? 0 : lowStackCalls + 1;
            return lowStackCalls >= 2 ? new(0) : request;
        }

        void RunWithoutEnd()
        {
            try
            {
                StepRuntime.Default.ExecuteAsync(plan, new Countdown(-1), default).AsTask().GetAwaiter().GetResult();
                completion.SetResult(null);
            }
            catch (Exception exception)
            {
                completion.SetResult(exception);
            }
        }
    }

    private sealed class IdentityVisitor : PlanVisitor;

    private sealed class HandFollowingVisitor(PlanNode payment) : PlanVisitor
    {
        public override PlanNode Visit(PlanNode node)
            => ReferenceEquals(node, payment) ? PlanNode.Ok<Countdown, int>(100) : base.Visit(node);

        protected override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
            => node.Plan is { } plan ? node.Update(VisitAndConvert(plan)) : node;
    }

    private sealed class EmptyServices : IServiceProvider, IServiceProviderIsService
    {
        public object? GetService(Type serviceType) => null;

        public bool IsService(Type serviceType) => false;
    }

    private sealed record StaticCountdown(int Remaining) : IStep<int>
    {
        public static Plan<StaticCountdown, int> Plan { get; } = CreatePlan();

        IPlan<int> IStep<int>.Plan => Plan;

        private ValueTask<Result<int>> Execute(StepContext context)
            => context.Runtime.ExecuteAsync(Plan, this, context);

        private static ValueTask<Result<int>> RunCompiled(ref StaticCountdown request, StepContext context)
            => request.Remaining == 0 ? new(Ok(30)) : new StaticCountdown(request.Remaining - 1).Execute(context);

        private static Plan<StaticCountdown, int> CreatePlan()
        {
            var call =
                PlanNode.CallRecursive<StaticCountdown, StaticCountdown, int>(
                    static (ref request, _) => new(request.Remaining - 1),
                    static () => Plan.Root);
            var root = PlanNode.Conditional(
                PlanNode.Ok<StaticCountdown, bool>(static (ref request, _) => request.Remaining == 0),
                PlanNode.Ok<StaticCountdown, int>(3),
                call);
            return new(root.WithCompiledAsync(RunCompiled));
        }
    }

    private sealed record Countdown(int Remaining) : IStep<int>
    {
        private static readonly Plan<Countdown, int> s_plan = new(
            PlanNode.LeafAsync<Countdown, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private ValueTask<Result<int>> Execute(StepContext context) => throw new NotSupportedException();
    }

    private static (Plan<Countdown, int> Plan, PlanNode<Countdown, int> Payment) CreatePlan(
        bool mutual,
        bool deep = false,
        bool marked = false)
    {
        var payment = PlanNode.Ok<Countdown, int>(1);
        PlanNode<Countdown, int> left = null!;
        PlanNode<Countdown, int> right = null!;
        left = AddPayment(payment, () => mutual ? right : left, marked);
        right = AddPayment(PlanNode.Ok<Countdown, int>(1), () => left, marked);
        if (deep)
        {
            var take = PlanNode.Ok<Countdown, bool>(true);
            for (var i = 0; i < 20; i++)
            {
                left = PlanNode.Conditional(take, left, payment);
                right = PlanNode.Conditional(take, right, payment);
            }
        }

        return (new(left), payment);
    }

    private static PlanNode<Countdown, int> AddPayment(
        PlanNode<Countdown, int> payment,
        Func<PlanNode<Countdown, int>> next,
        bool marked)
    {
        var amount = PlanNode.Parameter<int>("amount");
        var subtotal = PlanNode.Parameter<int>("subtotal");
        StepFactory<Countdown, Countdown> descend = static (ref root, _) => new(root.Remaining - 1);
        var recurse = marked
            ? PlanNode.CallRecursive<Countdown, Countdown, int>(descend, next)
            : PlanNode.Call<Countdown, Countdown, int>(descend, next);
        var sum =
            PlanNode.Ok<Countdown, int>(
                (ref _, scope) => scope.Get(amount) + scope.Get(subtotal),
                parametersRead: [amount, subtotal]);
        return PlanNode.Then(
            payment,
            PlanNode.Lambda(
                amount,
                PlanNode.Conditional(
                    PlanNode.Ok<Countdown, bool>(static (ref root, _) => root.Remaining == 0),
                    PlanNode.Ok<Countdown, int>((ref _, scope) => scope.Get(amount), parametersRead: [amount]),
                    PlanNode.Then(recurse, PlanNode.Lambda(subtotal, sum)))));
    }
}
