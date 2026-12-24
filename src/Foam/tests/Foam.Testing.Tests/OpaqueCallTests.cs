namespace Foam.Testing.Tests;

public sealed class OpaqueCallTests
{
    [Fact]
    public async Task FailStep_Should_SkipOnlyTheSelectedCall_When_ACompositionCallsTwoAsyncSteps()
    {
        // arrange
        var request = CreateRequest();
        var error = new Missing(42);
        var plan = ReadAsyncPair.Plan.FailStep(StepSelector.OfType<ReadOrFailLater>(), error);

        // act
        var result = await StepRuntime.Default.ExecuteAsync(plan, request, default);

        // assert
        Assert.True(request.FirstStarted.Task.IsCompletedSuccessfully);
        Assert.False(request.SecondStarted.Task.IsCompleted);
        Assert.Equal(typeof(Missing), result.Error.Type);
        Assert.Same(error, result.Error.Value);
    }

    [Fact]
    public async Task FailStep_Should_RejectAnUndeclaredError_When_AnOpaqueCallMatchesAtRuntime()
    {
        // arrange
        var request = CreateRequest();
        var plan = ReadAsyncPair.Plan.FailStep(StepSelector.OfType<ReadOrFailLater>(), 42);

        // act
        var error = await Assert.ThrowsAsync<ArgumentException>(() =>
            StepRuntime.Default.ExecuteAsync(plan, request, default).AsTask()
        );

        // assert
        Assert.Equal("error", error.ParamName);
        Assert.True(request.FirstStarted.Task.IsCompletedSuccessfully);
        Assert.False(request.SecondStarted.Task.IsCompleted);
    }

    [Fact]
    public async Task ReplaceStep_Should_ReplaceOnlyTheSelectedResult_When_AnOpaqueCallMatchesAtRuntime()
    {
        // arrange
        var request = CreateRequest();
        var plan = ReadAsyncPair.Plan.ReplaceStep(StepSelector.OfType<ReadOrFailLater>(), 42).RecordCalls(out var log);

        // act
        var result = await StepRuntime.Default.ExecuteAsync(plan, request, default);

        // assert
        Assert.Equal(42, result.Value);
        Assert.True(request.FirstStarted.Task.IsCompletedSuccessfully);
        Assert.False(request.SecondStarted.Task.IsCompleted);
        var call = Assert.Single(log.Calls);
        Assert.Equal(typeof(ReadLater), call.StepType);
        Assert.Equal(new ReadLater(request.FirstStarted, request.Input), call.Inputs);
    }

    [Fact]
    public async Task ReplaceStep_Should_RunTheOriginalCalls_When_NoOpaqueInstanceMatches()
    {
        // arrange
        var request = CreateRequest();
        var plan = ReadAsyncPair.Plan.ReplaceStep(StepSelector.OfType<ReadNumber>(), 42);

        // act
        var result = await StepRuntime.Default.ExecuteAsync(plan, request, default);

        // assert
        Assert.Equal(8, result.Value);
        Assert.True(request.FirstStarted.Task.IsCompletedSuccessfully);
        Assert.True(request.SecondStarted.Task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task Replace_Should_KeepCallerVariables_When_AnOpaqueCallHasARewrittenCallee()
    {
        // arrange
        var value = PlanNode.Parameter<int>("value");
        var call = PlanNode.Call<CallRoot, BaseStep, int>(
            (ref root, scope) => scope.Get(value) == 21 ? (BaseStep)root.Step : new FirstStep(),
            static () => PlanNode.Ok<BaseStep, int>(0), [value]);
        var callee = PlanNode.Ok<BaseStep, int>((ref _, scope) => scope.Get(value), parametersRead: [value]);
        var root = PlanNode.Then(PlanNode.Ok<CallRoot, int>(21), PlanNode.Lambda(value, call.Update(callee)));
        var original = new Plan<CallRoot, int>(root);
        var nonmatching = new CallRoot(new SecondStep());
        Assert.Equal(21, (await StepRuntime.Default.ExecuteAsync(original, nonmatching, default)).Value);

        // act
        var replaced = original.ReplaceStep(StepSelector.OfType<FirstStep>(), 42);
        var result = await StepRuntime.Default.ExecuteAsync(replaced, nonmatching, default);
        var matched = await StepRuntime.Default.ExecuteAsync(replaced, new CallRoot(new FirstStep()), default);

        // assert
        Assert.Equal(21, result.Value);
        Assert.Equal(42, matched.Value);
        var rewrittenRoot = Assert.IsType<ThenNode<CallRoot, int, int>>(replaced.Root);
        var guarded = Assert.IsType<ThenNode<CallRoot, BaseStep, int>>(rewrittenRoot.Continuation.Body);
        var create = Assert.IsType<OkNode<CallRoot, BaseStep>>(guarded.Source);
        var conditional = Assert.IsType<ConditionalNode<CallRoot, int>>(guarded.Continuation.Body);
        var test = Assert.IsType<OkNode<CallRoot, bool>>(conditional.Test);
        var fallback = Assert.IsAssignableFrom<CallNode<CallRoot, BaseStep, int>>(conditional.IfFalse);
        Assert.Same(callee, fallback.Plan);
        Assert.Same(value, Assert.Single(create.ParametersRead));
        Assert.Same(guarded.Continuation.Parameter, Assert.Single(test.ParametersRead));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplaceStep_Should_KeepCallerVariables_When_ItRewritesANestedOpaqueCall(bool runAsync)
    {
        // arrange
        var value = PlanNode.Parameter<int>("value");
        PlanNode<IStep<int>, int> read = runAsync
            ? PlanNode.CallAsync<IStep<int>, Result<int>, int>((ref _, scope) => Flow.Ok(scope.Get(value)), [value])
            : PlanNode.Ok<IStep<int>, int>((ref _, scope) => scope.Get(value), parametersRead: [value]);
        var inner = PlanNode.Call<IStep<int>, IStep<int>, int>(static (ref step, _) => step, read);
        var outer = PlanNode.Call<CallRoot, IStep<int>, int>(static (ref root, _) => root.Step, inner);
        var original = new Plan<CallRoot, int>(
            PlanNode.Then(PlanNode.Ok<CallRoot, int>(21), PlanNode.Lambda(value, outer)));
        var request = new CallRoot(new SecondStep());
        var baseline = await StepRuntime.Default.ExecuteAsync(original, request, default);
        Assert.Equal(21, baseline.Value);

        // act
        var replaced = original.ReplaceStep(StepSelector.OfType<NeverCreated>(), 42);
        var result = await StepRuntime.Default.ExecuteAsync(replaced, request, default);

        // assert
        Assert.Equal(21, result.Value);
        Assert.Equal(!runAsync, replaced.Root.IsSynchronous);
        var rewrittenRoot = Assert.IsType<ThenNode<CallRoot, int, int>>(replaced.Root);
        var guard = Assert.IsType<ThenNode<CallRoot, IStep<int>, int>>(rewrittenRoot.Continuation.Body);
        var branch = Assert.IsType<ConditionalNode<CallRoot, int>>(guard.Continuation.Body);
        var fallback = Assert.IsAssignableFrom<CallNode<CallRoot, IStep<int>, int>>(branch.IfFalse);
        Assert.IsType<ThenNode<IStep<int>, IStep<int>, int>>(fallback.Plan);
    }

    [Fact]
    public void ReplaceStep_Should_RejectAnIncompatibleValue_When_AnOpaqueCallCouldMatch()
    {
        // arrange
        var plan = ReadAsyncPair.Plan;
        var selector = StepSelector.OfType<ReadOrFailLater>();

        // act
        var error = Assert.Throws<ArgumentException>(() => plan.ReplaceStep(selector, "text"));

        // assert
        Assert.Equal("value", error.ParamName);
    }

    [Fact]
    public void ReplaceStep_Should_RejectTheSelector_When_AnOpaqueCallCannotCreateTheExactSelectedType()
    {
        // arrange
        var plan = ReadAsyncPair.Plan;
        var selector = StepSelector.OfType<BaseStep>();

        // act
        var error = Assert.Throws<ArgumentException>(() => plan.ReplaceStep(selector, 42));

        // assert
        Assert.Equal("select", error.ParamName);
    }

    [Fact]
    public void FailStep_Should_RejectTheTypeSelector_When_ThereIsNoCompatibleCall()
    {
        // arrange
        var plan = ReadNumber.Plan;
        var selector = StepSelector.OfType<Lookup>();

        // act
        var error = Assert.Throws<ArgumentException>(() => plan.FailStep(selector, new Missing(42)));

        // assert
        Assert.Equal("select", error.ParamName);
    }

    [Fact]
    public async Task ReplaceStep_Should_KeepSynchronousDispatch_When_TheCallHasABaseType()
    {
        // arrange
        var node = PlanNode.CallAsync<BaseStep, BaseStep, int>(static (ref step, _) => step);
        var original = new Plan<BaseStep, int>(node);
        var plan = original.ReplaceStep(StepSelector.OfType<FirstStep>(), 42);

        // act
        var matching = await StepRuntime.Default.ExecuteAsync(plan, new FirstStep(), default);
        var other = await StepRuntime.Default.ExecuteAsync(plan, new SecondStep(), default);

        // assert
        Assert.Equal(42, matching.Value);
        Assert.Equal(7, other.Value);
    }

    [Fact]
    public async Task SuspendStep_Should_GateOnlyTheSelectedCall_When_AnOpaqueCallMatchesAtRuntime()
    {
        // arrange
        var request = CreateRequest();
        var plan = ReadAsyncPair.Plan.SuspendStep(StepSelector.OfType<ReadOrFailLater>(), out var gate);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(5));

        // act
        var pending = StepRuntime
            .Default.ExecuteAsync(
                plan,
                request,
                StepRuntime.Default.CreateContext(cancellationToken: cancellation.Token))
            .AsTask();
        await gate.Entered.WaitAsync(cancellation.Token);
        var firstHadStarted = request.FirstStarted.Task.IsCompletedSuccessfully;
        var secondHadStarted = request.SecondStarted.Task.IsCompleted;
        var wasPending = !pending.IsCompleted;
        gate.Release();
        var result = await pending.WaitAsync(cancellation.Token);

        // assert
        Assert.True(firstHadStarted);
        Assert.False(secondHadStarted);
        Assert.True(wasPending);
        Assert.True(request.SecondStarted.Task.IsCompletedSuccessfully);
        Assert.Equal(8, result.Value);
    }

    [Fact]
    public async Task RecordCalls_Should_LogConcreteStepTypes_When_TheGeneratedCallTypesAreOpaque()
    {
        // arrange
        var request = CreateRequest();
        var original = ReadAsyncPair.Plan;
        var plan = original.RecordCalls(out var log);

        // act
        var result = await StepRuntime.Default.ExecuteAsync(plan, request, default);

        // assert
        var opaqueCall = $"Call {typeof(IStep<int>)} (";
        Assert.Equal(2, original.ToText().Split(opaqueCall, StringSplitOptions.None).Length - 1);
        Assert.Equal(8, result.Value);
        Assert.Collection(log.Calls,
            call => Assert.Equal((typeof(ReadLater), new ReadLater(request.FirstStarted, request.Input)),
                (call.StepType, call.Inputs)),
            call => Assert.Equal((typeof(ReadOrFailLater), new ReadOrFailLater(request.SecondStarted, 8)),
                (call.StepType, call.Inputs)));
    }

    [Fact]
    public async Task ReplaceStep_Should_CancelTheNonmatchingCall_When_ItsFactoryCancelsTheCallerToken()
    {
        // arrange
        using var originalCaller = new CancellationTokenSource();
        using var guardedCaller = new CancellationTokenSource();
        var originalRequest = new CallRoot(new A(), originalCaller);
        var guardedRequest = new CallRoot(new A(), guardedCaller);
        var plan = CreateOpaquePlan();
        var guarded = plan.ReplaceStep(StepSelector.OfType<B>(), 99);

        // act
        var original = await StepRuntime.Default.ExecuteAsync(
            plan,
            originalRequest,
            StepRuntime.Default.CreateContext(cancellationToken: originalCaller.Token));
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            StepRuntime
                .Default.ExecuteAsync(
                    guarded,
                    guardedRequest,
                    StepRuntime.Default.CreateContext(cancellationToken: guardedCaller.Token))
                .AsTask()
        );

        // assert
        Assert.Equal(7, original.Value);
        Assert.True(originalCaller.IsCancellationRequested);
        Assert.Equal(guardedCaller.Token, error.CancellationToken);
        Assert.Equal(1, originalRequest.Created);
        Assert.Equal(1, guardedRequest.Created);
    }

    [Fact]
    public async Task ReplaceStep_Should_ReplaceTheSuspendedCall_When_TheSameOpaqueTypeMatches()
    {
        // arrange
        var request = CreateRequest();
        var selector = StepSelector.OfType<ReadOrFailLater>();
        var plan = ReadAsyncPair.Plan.SuspendStep(selector, out var gate).ReplaceStep(selector, 99);

        // act
        var (result, wasPending) = await RunThroughGateAsync(plan, request, gate);

        // assert
        Assert.True(wasPending);
        Assert.Equal(99, result.Value);
        Assert.True(request.FirstStarted.Task.IsCompletedSuccessfully);
        Assert.False(request.SecondStarted.Task.IsCompleted);
    }

    [Fact]
    public async Task FailStep_Should_FailTheSuspendedCall_When_TheSameOpaqueTypeMatches()
    {
        // arrange
        var request = CreateRequest();
        var selector = StepSelector.OfType<ReadOrFailLater>();
        var error = new Missing(3);
        var plan = ReadAsyncPair.Plan.SuspendStep(selector, out var gate).FailStep(selector, error);

        // act
        var (result, wasPending) = await RunThroughGateAsync(plan, request, gate);

        // assert
        Assert.True(wasPending);
        Assert.Same(error, result.Error.Value);
        Assert.True(request.FirstStarted.Task.IsCompletedSuccessfully);
        Assert.False(request.SecondStarted.Task.IsCompleted);
    }

    [Fact]
    public async Task ReplaceStep_Should_ReplaceTheSuspendedCall_When_RecordingWasAppliedInBetween()
    {
        // arrange
        var request = CreateRequest();
        var selector = StepSelector.OfType<ReadOrFailLater>();
        var plan = ReadAsyncPair.Plan.SuspendStep(selector, out var gate)
            .RecordCalls(out var log).ReplaceStep(selector, 99);

        // act
        var (result, wasPending) = await RunThroughGateAsync(plan, request, gate);

        // assert
        Assert.True(wasPending);
        Assert.Equal(99, result.Value);
        Assert.False(request.SecondStarted.Task.IsCompleted);
        AssertRecordedSuspension(log, request);
    }

    [Fact]
    public async Task FailStep_Should_FailTheSuspendedCall_When_RecordingWasAppliedInBetween()
    {
        // arrange
        var request = CreateRequest();
        var selector = StepSelector.OfType<ReadOrFailLater>();
        var error = new Missing(3);
        var plan = ReadAsyncPair.Plan.SuspendStep(selector, out var gate)
            .RecordCalls(out var log).FailStep(selector, error);

        // act
        var (result, wasPending) = await RunThroughGateAsync(plan, request, gate);

        // assert
        Assert.True(wasPending);
        Assert.Same(error, result.Error.Value);
        Assert.False(request.SecondStarted.Task.IsCompleted);
        AssertRecordedSuspension(log, request);
    }

    [Fact]
    public async Task SuspendStep_Should_NotEnterTheGate_When_TheSameOpaqueTypeWasReplacedAndRecorded()
    {
        // arrange
        var request = CreateRequest();
        var selector = StepSelector.OfType<ReadOrFailLater>();
        var plan = ReadAsyncPair.Plan.ReplaceStep(selector, 99)
            .RecordCalls(out var log).SuspendStep(selector, out var gate);
        gate.Release();

        // act
        var result = await StepRuntime.Default.ExecuteAsync(plan, request, default);

        // assert
        Assert.Equal(99, result.Value);
        Assert.False(gate.Entered.IsCompleted);
        Assert.False(request.SecondStarted.Task.IsCompleted);
        Assert.Equal(new ReadLater(request.FirstStarted, request.Input), Assert.Single(log.Calls).Inputs);
    }

    [Fact]
    public async Task RecordCalls_Should_LogTheOriginalInstance_When_ARecordedFallbackIsLaterReplaced()
    {
        // arrange
        var request = CreateRequest();
        var plan = ReadAsyncPair.Plan.ReplaceStep(StepSelector.OfType<ReadNumber>(), 42)
            .RecordCalls(out var before).ReplaceStep(StepSelector.OfType<ReadOrFailLater>(), 99)
            .RecordCalls(out var after);

        // act
        var result = await StepRuntime.Default.ExecuteAsync(plan, request, default);

        // assert
        Assert.Equal(99, result.Value);
        Assert.False(request.SecondStarted.Task.IsCompleted);
        var first = new ReadLater(request.FirstStarted, request.Input);
        Assert.Collection(before.Calls,
            call => Assert.Equal(first, call.Inputs),
            call => Assert.Equal(new ReadOrFailLater(request.SecondStarted, 8), call.Inputs));
        Assert.Equal(first, Assert.Single(after.Calls).Inputs);
    }

    [Fact]
    public async Task ReplaceStep_Should_KeepTheEarlierSuspension_When_ASecondOpaqueTypeIsSelected()
    {
        // arrange
        var request = CreateRequest();
        var plan = ReadAsyncPair.Plan.SuspendStep(StepSelector.OfType<ReadLater>(), out var gate)
            .ReplaceStep(StepSelector.OfType<ReadOrFailLater>(), 99);

        // act
        var (result, wasPending) = await RunThroughGateAsync(plan, request, gate);

        // assert
        Assert.True(wasPending);
        Assert.Equal(99, result.Value);
        Assert.True(request.FirstStarted.Task.IsCompletedSuccessfully);
        Assert.False(request.SecondStarted.Task.IsCompleted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplaceStep_Should_KeepTheEarlierSuspension_When_AStaticSelectorMatches(bool usePredicate)
    {
        // arrange
        var request = new CallRoot(new B());
        var suspended = CreateOpaquePlan().SuspendStep(StepSelector.OfType<B>(), out var gate);
        var plan = ReplaceByStaticType(suspended, usePredicate);

        // act
        var (result, wasPending) = await RunThroughGateAsync(plan, request, gate);

        // assert
        Assert.True(wasPending);
        Assert.Equal(1, request.Created);
        Assert.Equal(101, result.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplaceStep_Should_KeepTheEarlierResult_When_AStaticSelectorMatches(bool usePredicate)
    {
        // arrange
        var request = new CallRoot(new B());
        var replaced = CreateOpaquePlan().ReplaceStep(StepSelector.OfType<B>(), 100);
        var plan = ReplaceByStaticType(replaced, usePredicate);

        // act
        var result = await StepRuntime.Default.ExecuteAsync(plan, request, default);

        // assert
        Assert.Equal(1, request.Created);
        Assert.Equal(100, result.Value);
    }

    [Fact]
    public async Task ReplaceStep_Should_ReplaceTheSuspendedCall_When_AVisitorRebuildsItsFactory()
    {
        // arrange
        var request = new CallRoot(new B());
        var selector = StepSelector.OfType<B>();
        var visitor = new RebuildAsyncCallVisitor();
        var plan = CreateOpaquePlan().SuspendStep(selector, out var gate)
            .Rewrite(visitor).ReplaceStep(selector, 102);

        // act
        var (result, wasPending) = await RunThroughGateAsync(plan, request, gate);

        // assert
        Assert.True(visitor.RebuiltCall);
        Assert.True(wasPending);
        Assert.Equal(1, request.Created);
        Assert.Equal(102, result.Value);
    }

    private static async Task<(Result<int> Result, bool WasPending)> RunThroughGateAsync<TRoot>(
        Plan<TRoot, int> plan, TRoot request, StepGate gate) where TRoot : IStep<int>
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(5));
        var pending = StepRuntime
            .Default.ExecuteAsync(
                plan,
                request,
                StepRuntime.Default.CreateContext(cancellationToken: cancellation.Token))
            .AsTask();
        await gate.Entered.WaitAsync(cancellation.Token);
        var wasPending = !pending.IsCompleted;
        gate.Release();
        return (await pending.WaitAsync(cancellation.Token), wasPending);
    }

    private static void AssertRecordedSuspension(CallLog log, ReadAsyncPair request)
        => Assert.Collection(log.Calls,
            call => Assert.Equal(new ReadLater(request.FirstStarted, request.Input), call.Inputs),
            call => Assert.Equal("GatedStep`1", call.StepType.Name),
            call => Assert.Equal(new ReadOrFailLater(request.SecondStarted, 8), call.Inputs));

    private static Plan<CallRoot, int> CreateOpaquePlan()
        => new(PlanNode.CallAsync<CallRoot, IStep<int>, int>(static (ref root, _) =>
        {
            root.Created++;
            root.Caller?.Cancel();
            return root.Step;
        }));

    private static Plan<CallRoot, int> ReplaceByStaticType(Plan<CallRoot, int> plan, bool usePredicate)
        => usePredicate
            ? plan.ReplaceStep(static call => call.StepType == typeof(IStep<int>), 101)
            : plan.ReplaceStep(StepSelector.OfType<IStep<int>>(), 101);

    private sealed record CallRoot(IStep<int> Step, CancellationTokenSource? Caller = null) : IStep<int>
    {
        private static readonly Plan<CallRoot, int> s_plan = new(
            PlanNode.LeafAsync<CallRoot, int>(static (ref _, context) => Execute(context), CallContract.Empty, []));

        IPlan<int> IStep<int>.Plan => s_plan;

        public int Created { get; set; }

        private static ValueTask<Result<int>> Execute(StepContext context) => throw new NotSupportedException();
    }

    private sealed record A : IStep<int>
    {
        private static readonly Plan<A, int> s_plan = new(
            PlanNode.LeafAsync<A, int>(static (ref step, context) => step.Execute(context), CallContract.Empty, []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private ValueTask<Result<int>> Execute(StepContext context) => new(Flow.Ok(7));
    }

    private sealed record B : IStep<int>
    {
        private static readonly Plan<B, int> s_plan = new(
            PlanNode.LeafAsync<B, int>(static (ref step, context) => step.Execute(context), CallContract.Empty, []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private ValueTask<Result<int>> Execute(StepContext context) => new(Flow.Ok(8));
    }

    private sealed class RebuildAsyncCallVisitor : PlanVisitor
    {
        public bool RebuiltCall { get; private set; }

        protected override PlanNode VisitCall<TRoot, TStep, TResult>(
            CallNode<TRoot, TStep, TResult> node)
        {
            if (node.Plan is not null || node.IsSynchronous)
            {
                return base.VisitCall(node);
            }

            RebuiltCall = true;
            return PlanNode.CallAsync<TRoot, TStep, TResult>(
                (ref root, scope) => node.Create(ref root, scope),
                node.ParametersRead, node.Contract, node.DeclaredErrors, node.Location);
        }
    }

    private static ReadAsyncPair CreateRequest()
        => new(new TaskCompletionSource(), new TaskCompletionSource(), Task.FromResult(7));

    private abstract record BaseStep : IStep<int>
    {
        private static readonly Plan<BaseStep, int> s_plan = new(
            PlanNode.LeafAsync<BaseStep, int>(
                static (ref step, context) => new(step.Execute(context)),
                CallContract.Empty,
                [],
                isSynchronous: true));

        IPlan<int> IStep<int>.Plan => s_plan;

        public Result<int> Execute(StepContext context) => Flow.Ok(7);
    }

    private sealed record FirstStep : BaseStep;

    private sealed record SecondStep : BaseStep;

    private sealed record NeverCreated : BaseStep;
}
