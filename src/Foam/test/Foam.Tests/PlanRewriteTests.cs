using Foam.Tests.PlanBindingScenarios;

namespace Foam.Tests;

public sealed class PlanRewriteTests
{
    // Guard: updating an OrElse node must not lose its authored location.
    [Fact]
    public void Update_Should_PreserveLocationAndReuseUnchangedNode_When_RewritingOrElse()
    {
        // arrange
        var location = new SourceLocation("Recovery.cs", 3, 7);
        var source = PlanNode.Ok<TraceRoot, int>(1);
        var handler = PlanNode.Lambda(PlanNode.Parameter<Failure>("error"), PlanNode.Ok<TraceRoot, int>(2));
        var node = PlanNode.OrElse(source, handler, location);
        var replacement = PlanNode.Ok<TraceRoot, int>(3);

        // act
        var rewritten = node.Update(replacement, handler);
        var unchanged = node.Update(source, handler);

        // assert
        Assert.Equal(location, rewritten.Location);
        Assert.NotSame(node, rewritten);
        Assert.Same(replacement, rewritten.Source);
        Assert.Same(node, unchanged);
    }

    [Fact]
    public void Plan_Should_ThrowWhenBuilt_When_ANodeReadsAnUnboundVariable()
    {
        // arrange
        var namesake = PlanNode.Parameter<int>("value");
        var value = PlanNode.Parameter<int>("value", new("Bindings.cs", 4, 9));
        var offset = PlanNode.Parameter<int>("offset");
        var call =
            PlanNode.CallAsync<TraceRoot, BoundSteps.DoubleNumber, int>(
                (ref _, scope) => new(scope.Get(value) + scope.Get(offset)),
                [value, offset],
                location: new("Calculation.cs", 12, 8));
        var root = PlanNode.Then(PlanNode.Ok<TraceRoot, int>(1), PlanNode.Lambda(namesake, call));

        // act
        var error = Assert.Throws<InvalidOperationException>(() => new Plan<TraceRoot, int>(root));

        // assert
        Assert.Contains("'value'", error.Message);
        Assert.Equal("FOAM920", error.Data["foam.code"]);
        Assert.Contains("'offset'", error.Message);
        Assert.Contains("Bindings.cs(4,9)", error.Message);
        Assert.Contains("Calculation.cs(12,8)", error.Message);
        Assert.Contains("Call", error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rewrite_Should_ReadTheCallersVariable_When_ACalleePlanWasRewritten(bool suspend)
    {
        // arrange
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var value = PlanNode.Parameter<int>("value");
        var call =
            PlanNode.Call<TraceRoot, IncrementTwice, int>(
                static (ref _, _) => new(4),
                static () => IncrementTwice.Plan.Root);
        var root = PlanNode.Then(PlanNode.Ok<TraceRoot, int>(21), PlanNode.Lambda(value, call));
        var original = new Plan<TraceRoot, int>(root);
        var read =
            PlanNode.CallAsync<IncrementTwice, BoundSteps.DoubleNumber, int>(
                (ref _, scope) => new(scope.Get(value)),
                [value]);
        var callee = suspend
            ? PlanNode.Then(
                PlanNode.CallAsync<IncrementTwice, BoundSteps.AddOffset, int>((ref _, _) => new(0, gate.Task)),
                PlanNode.Lambda(PlanNode.Parameter<int>("ignored"), read))
            : (PlanNode<IncrementTwice, int>)read;

        // act
        var rewrittenCall = call.Update(callee);
        var rewritten = original.Replace(call, rewrittenCall);
        var request = new TraceRoot();
        var pending = StepRuntime.Default.ExecuteAsync(rewritten, request, default);

        // assert
        if (suspend)
        {
            try
            {
                Assert.False(pending.IsCompleted);
            }
            finally
            {
                gate.SetResult(0);
            }
        }

        Assert.Equal(42, (await pending).Value);
        Assert.Equal(6, (await StepRuntime.Default.ExecuteAsync(original, request, default)).Value);
        Assert.Throws<InvalidOperationException>(() => new Plan<TraceRoot, int>(rewrittenCall));
    }

    [Fact]
    public void Plan_Should_RejectTheDetachedSelector_When_GeneratedOkReadsAVariable()
    {
        // arrange
        var root =
            Assert.IsType<ThenNode<IncrementThenProject, BoundSteps.Increment, int>>(IncrementThenProject.Plan.Root);
        var map = Assert.IsType<MapNode<IncrementThenProject, int, int>>(root.Continuation.Body);
        var read = Assert.IsType<OkNode<IncrementThenProject, int>>(map.Selector.Body);

        // act
        var error = Assert.Throws<InvalidOperationException>(() => new Plan<IncrementThenProject, int>(read));

        // assert
        Assert.Same(map.Selector.Parameter, Assert.Single(read.ParametersRead));
        Assert.Contains("'value'", error.Message);
        Assert.Contains("Ok", error.Message);
    }

    [Fact]
    public void Plan_Should_RejectTheDetachedContinuation_When_GeneratedFailReadsAVariable()
    {
        // arrange
        var root = Assert.IsType<ThenNode<RejectCompletedValue, IStep<int>, Unit>>(RejectCompletedValue.Plan.Root);
        var then = Assert.IsType<ThenNode<RejectCompletedValue, int, Unit>>(root.Continuation.Body);
        var read = Assert.IsType<FailNode<RejectCompletedValue, Unit>>(then.Continuation.Body);

        // act
        var error = Assert.Throws<InvalidOperationException>(() => new Plan<RejectCompletedValue, Unit>(read));

        // assert
        Assert.Same(then.Continuation.Parameter, Assert.Single(read.ParametersRead));
        Assert.Contains("'value'", error.Message);
        Assert.Contains("Fail", error.Message);
    }

    [Fact]
    public void Plan_Should_LeaveTheLinkUnresolved_When_ACalleeHasNotBeenRewritten()
    {
        // arrange
        var call =
            PlanNode.Call<TraceRoot, IncrementTwice, int>(
                static (ref _, _) => new(4),
                static () => throw new InvalidOperationException("The callee must stay lazy."));

        // act
        var plan = new Plan<TraceRoot, int>(call);

        // assert
        Assert.Same(call, plan.Root);
    }

    [Fact]
    public async Task Update_Should_LeaveTheLinkUnresolved_When_OnlyTheCompositionFactoryChanges()
    {
        // arrange
        var resolutions = 0;
        var call =
            PlanNode.Call<TraceRoot, IncrementTwice, int>(
                static (ref _, _) => new(4),
                () =>
                {
                    resolutions++;
                    return IncrementTwice.Plan.Root;
                });

        // act
        var updated = call.Update(static (ref _, _) => new(5), []);
        var plan = new Plan<TraceRoot, int>(updated);

        // assert
        Assert.Equal(0, resolutions);
        Assert.Equal(7, (await StepRuntime.Default.ExecuteAsync(plan, new TraceRoot(), default)).Value);
        Assert.Same(call.Plan, updated.Plan);
        Assert.Equal(1, resolutions);
    }

    [Fact]
    public void Update_Should_RejectAFactoryChange_When_TheCallIsNotAComposition()
    {
        // arrange
        var call = PlanNode.CallAsync<TraceRoot, BoundSteps.DoubleNumber, int>(static (ref _, _) => new(4));

        // act
        var error = Assert.Throws<InvalidOperationException>(() => call.Update(static (ref _, _) => new(5), []));

        // assert
        Assert.Equal("FOAM918", error.Data["foam.code"]);
        Assert.Contains("Only a composition call", error.Message);
    }

    [Fact]
    public async Task Rewrite_Should_ReplaceOnlyTheSelectedCall_When_AVisitorReplacesOneOfTwoCalls()
    {
        // arrange
        var original = IncrementTwice.Plan;
        var root = Assert.IsType<ThenNode<IncrementTwice, BoundSteps.Increment, int>>(original.Root);
        var request = new IncrementTwice(4);

        // act
        var rewritten = original.Rewrite(new ReplaceSecondIncrement());
        var changed = await StepRuntime.Default.ExecuteAsync(rewritten, request, default);
        var unchanged = await request.RunAsync(default);

        // assert
        Assert.Equal(10, changed.Value);
        Assert.Equal(6, unchanged.Value);
        Assert.Same(root, IncrementTwice.Plan.Root);
        var newRoot = Assert.IsType<ThenNode<IncrementTwice, BoundSteps.Increment, int>>(rewritten.Root);
        Assert.NotSame(root, newRoot);
        Assert.Same(root.Source, newRoot.Source);
        Assert.Same(root.Continuation.Parameter, newRoot.Continuation.Parameter);
    }

    [Fact]
    public async Task Replace_Should_IsolateResults_When_OriginalAndRewrittenPlansRunConcurrently()
    {
        // arrange
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var original = IncrementAfterOffset.Plan;
        var root = Assert.IsType<ThenNode<IncrementAfterOffset, IStep<int>, int>>(original.Root);
        var sequence = Assert.IsType<ThenNode<IncrementAfterOffset, int, int>>(root.Continuation.Body);
        var call = sequence.Continuation.Body;
        var replacement =
            PlanNode.CallAsync<IncrementAfterOffset, BoundSteps.DoubleNumber, int>(
                (ref _, scope) => new(scope.Get(sequence.Continuation.Parameter)),
                [sequence.Continuation.Parameter],
                location: call.Location);
        var request = new IncrementAfterOffset(4, gate.Task);

        // act
        var rewritten = original.Replace(call, replacement);
        var changed = StepRuntime.Default.ExecuteAsync(rewritten, request, default).AsTask();
        var unchanged = StepRuntime.Default.ExecuteAsync(original, request, default).AsTask();

        // assert
        try
        {
            Assert.False(changed.IsCompleted);
            Assert.False(unchanged.IsCompleted);
        }
        finally
        {
            gate.SetResult(3);
        }

        Assert.Equal(14, (await changed).Value);
        Assert.Equal(8, (await unchanged).Value);
        Assert.Same(root, original.Root);
        Assert.Same(call, sequence.Continuation.Body);
        var newRoot = Assert.IsType<ThenNode<IncrementAfterOffset, IStep<int>, int>>(rewritten.Root);
        Assert.Same(root.Source, newRoot.Source);
        var newSequence = Assert.IsType<ThenNode<IncrementAfterOffset, int, int>>(newRoot.Continuation.Body);
        Assert.Same(sequence.Source, newSequence.Source);
        Assert.Same(replacement, newSequence.Continuation.Body);
    }

    [Fact]
    public async Task Replace_Should_MatchTheExactNode_When_CallsUseTheSameStepType()
    {
        // arrange
        var original = IncrementTwice.Plan;
        var root = Assert.IsType<ThenNode<IncrementTwice, BoundSteps.Increment, int>>(original.Root);
        var sequence = Assert.IsType<ThenNode<IncrementTwice, int, int>>(root.Continuation.Body);
        var second = sequence.Continuation.Body;
        var replacement =
            PlanNode.CallAsync<IncrementTwice, BoundSteps.DoubleNumber, int>(
                (ref _, scope) => new(scope.Get(sequence.Continuation.Parameter)),
                [sequence.Continuation.Parameter],
                location: second.Location);
        var request = new IncrementTwice(4);

        // act
        var rewritten = original.Replace(second, replacement);
        var allCalls =
            original.ReplaceAsync<BoundSteps.Increment, BoundSteps.DoubleNumber, int>(static step => new(step.Value));

        // assert
        Assert.Equal(6, (await StepRuntime.Default.ExecuteAsync(original, request, default)).Value);
        Assert.Equal(10, (await StepRuntime.Default.ExecuteAsync(rewritten, request, default)).Value);
        Assert.Equal(16, (await StepRuntime.Default.ExecuteAsync(allCalls, request, default)).Value);
    }

    [Fact]
    public async Task Replace_Should_RejectDirectReplacement_When_TheTargetIsAVariable()
    {
        // arrange
        var variable = PlanNode.Parameter<int>("value");
        var read = PlanNode.Ok<IncrementTwice, int>((ref _, scope) => scope.Get(variable), parametersRead: [variable]);
        var root = PlanNode.Then(PlanNode.Ok<IncrementTwice, int>(1), PlanNode.Lambda(variable, read));
        var original = new Plan<IncrementTwice, int>(root);

        // act
        var error = Assert.Throws<ArgumentException>(() => original.Replace(variable, PlanNode.Parameter<int>("new")));

        // assert
        Assert.Equal("FOAM921", error.Data["foam.code"]);
        Assert.Null(error.ParamName);
        Assert.Same(root, original.Root);
        Assert.Equal(1, (await StepRuntime.Default.ExecuteAsync(original, new IncrementTwice(0), default)).Value);
    }

    [Fact]
    public async Task Rewrite_Should_RunAMovedCall_When_ItsVariablesAreInScope()
    {
        // arrange
        var first = RecordStep("first", 21);
        var second = RecordStep("second", 7);
        var third = RecordStep("third", 9);
        var a = PlanNode.Parameter<int>("a");
        var b = PlanNode.Parameter<int>("b");
        var c = PlanNode.Parameter<int>("c");
        var call =
            PlanNode.CallAsync<TraceRoot, BoundSteps.DoubleNumber, int>(
                (ref trace, scope) =>
                {
                    trace.Events.Add("call");
                    return new(scope.Get(a));
                },
                [a]);
        var root = PlanNode.Then(
            first,
            PlanNode.Lambda(
                a,
                PlanNode.Then(second, PlanNode.Lambda(b, PlanNode.Then(third, PlanNode.Lambda(c, call))))));
        var original = new Plan<TraceRoot, int>(root);
        var originalTrace = new TraceRoot();
        var rewrittenTrace = new TraceRoot();

        // act
        var rewritten = original.Rewrite(new MoveCall(root));
        var before = await StepRuntime.Default.ExecuteAsync(original, originalTrace, default);
        var after = await StepRuntime.Default.ExecuteAsync(rewritten, rewrittenTrace, default);

        // assert
        var newRoot = Assert.IsType<ThenNode<TraceRoot, int, int>>(rewritten.Root);
        var moved = Assert.IsType<DoNode<TraceRoot, int, int>>(newRoot.Continuation.Body);
        Assert.Same(call, moved.Source);
        Assert.Equal(["first", "second", "third", "call"], originalTrace.Events);
        Assert.Equal(["first", "call", "second", "third"], rewrittenTrace.Events);
        Assert.Equal(42, before.Value);
        Assert.Equal(before.Value, after.Value);
    }

    private sealed class TraceRoot : IStep<int>
    {
        private static readonly Plan<TraceRoot, int> s_plan = new(
            PlanNode.LeafAsync<TraceRoot, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        public List<string> Events { get; } = [];

        private ValueTask<Result<int>> Execute(StepContext context) => throw new NotSupportedException();
    }

    private static OkNode<TraceRoot, int> RecordStep(string name, int value)
        => PlanNode.Ok<TraceRoot, int>(
            (ref trace, _) =>
            {
                trace.Events.Add(name);
                return value;
            });

    private sealed class MoveCall(ThenNode<TraceRoot, int, int> root) : PlanVisitor
    {
        public override PlanNode Visit(PlanNode node)
        {
            if (!ReferenceEquals(node, root))
            {
                return base.Visit(node);
            }

            var second = (ThenNode<TraceRoot, int, int>)root.Continuation.Body;
            var third = (ThenNode<TraceRoot, int, int>)second.Continuation.Body;
            var call = third.Continuation.Body;
            var remaining = second.Update(
                second.Source,
                second.Continuation.Update(second.Continuation.Parameter, third.Source));
            var afterCall = PlanNode.Do(call, PlanNode.Lambda(PlanNode.Parameter<int>("result"), remaining));
            return root.Update(root.Source, root.Continuation.Update(root.Continuation.Parameter, afterCall));
        }
    }

    [Fact]
    public void Replace_Should_RejectTheTarget_When_ItIsOnlyStructurallyEquivalent()
    {
        // arrange
        var source = PlanNode.Ok<IncrementTwice, int>(4);
        var original = new Plan<IncrementTwice, int>(source);
        var other = PlanNode.Ok<IncrementTwice, int>(4);

        // act
        var error = Assert.Throws<ArgumentException>(() => original.Replace(other, source));

        // assert
        Assert.Equal("FOAM916", error.Data["foam.code"]);
        Assert.Null(error.ParamName);
        Assert.Contains("not found by reference", error.Message);
    }

    [Fact]
    public async Task Replace_Should_CopyTheCalleePath_When_AReplacementTypeMatchesInsideALinkedPlan()
    {
        // arrange
        var original = IncrementAfterNested.Plan;
        var callee = IncrementTwice.Plan.Root;
        var request = new IncrementAfterNested(4);

        // act
        var rewritten =
            original.ReplaceAsync<BoundSteps.Increment, BoundSteps.DoubleNumber, int>(static step => new(step.Value));

        // assert
        Assert.Equal(7, (await StepRuntime.Default.ExecuteAsync(original, request, default)).Value);
        Assert.Equal(32, (await StepRuntime.Default.ExecuteAsync(rewritten, request, default)).Value);
        Assert.Same(callee, IncrementTwice.Plan.Root);
        var root = Assert.IsType<ThenNode<IncrementAfterNested, IncrementTwice, int>>(rewritten.Root);
        var sequence = Assert.IsType<ThenNode<IncrementAfterNested, int, int>>(root.Continuation.Body);
        var linked =
            Assert.IsType<CallNode<IncrementAfterNested, IncrementTwice, int>>(sequence.Source, exactMatch: false);
        Assert.NotNull(linked.Plan);
        Assert.NotSame(callee, linked.Plan);
    }

    [Fact]
    public async Task ReplaceAsync_Should_UseTheAsyncWalk_When_TheReplacementCanSuspend()
    {
        // arrange
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var original = IncrementOnce.Plan;
        var source =
            Assert.IsType<CallNode<IncrementOnce, BoundSteps.Increment, int>>(original.Root, exactMatch: false);
        var request = new IncrementOnce(4, gate.Task);

        // act
        var rewritten =
            original.ReplaceAsync<BoundSteps.Increment, BoundSteps.AddOffset, int>(static step =>
                new(step.Value, step.Offset)
            );
        var pending = StepRuntime.Default.ExecuteAsync(rewritten, request, default).AsTask();

        // assert
        try
        {
            Assert.False(pending.IsCompleted);
            Assert.False(rewritten.Root.IsSynchronous);
        }
        finally
        {
            gate.SetResult(3);
        }

        Assert.Equal(7, (await pending).Value);
        Assert.Equal(5, (await StepRuntime.Default.ExecuteAsync(original, request, default)).Value);
        var replacement =
            Assert.IsType<CallNode<IncrementOnce, BoundSteps.AddOffset, int>>(rewritten.Root, exactMatch: false);
        Assert.Equal(source.Location, replacement.Location);
        Assert.Equal(source.ParametersRead, replacement.ParametersRead);
        Assert.Null(replacement.Contract);
        Assert.Empty(replacement.DeclaredErrors);
    }

    [Fact]
    public void Rewrite_Should_ReportTheChildLocation_When_AVisitorChangesItsResultType()
    {
        // arrange
        var source = PlanNode.Ok<IncrementTwice, int>(4, new("Calculation.cs", 12, 8));
        var test = PlanNode.Ok<IncrementTwice, bool>(true);
        var original = new Plan<IncrementTwice, int>(PlanNode.Conditional(test, source, source));

        // act
        var error = Assert.Throws<ArgumentException>(() => original.Rewrite(new ChangeOkResultType(source)));

        // assert
        Assert.Equal("FOAM914", error.Data["foam.code"]);
        Assert.Contains("Calculation.cs(12,8)", error.Message);
        Assert.Contains("'int'", error.Message);
        Assert.Contains("'string'", error.Message);
    }

    [Fact]
    public void Replace_Should_ReportTheRootLocation_When_TheReplacementHasADifferentResultType()
    {
        // arrange
        var source = PlanNode.Ok<IncrementTwice, int>(4, new("Calculation.cs", 8, 2));
        var original = new Plan<IncrementTwice, int>(source);
        var replacement = PlanNode.Ok<IncrementTwice, string>("four");

        // act
        var error = Assert.Throws<ArgumentException>(() => original.Replace(source, replacement));

        // assert
        Assert.Contains("Calculation.cs(8,2)", error.Message);
        Assert.Same(source, original.Root);
    }

    private sealed class ChangeOkResultType(PlanNode target) : PlanVisitor
    {
        protected override PlanNode VisitOk<TRoot, TResult>(OkNode<TRoot, TResult> node)
            => ReferenceEquals(node, target) ? PlanNode.Ok<TRoot, string>("different") : base.VisitOk(node);
    }

    private sealed class ReplaceSecondIncrement : PlanVisitor
    {
        private int _visits;

        protected override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
        {
            if (typeof(TStep) != typeof(BoundSteps.Increment) || ++_visits != 2)
            {
                return base.VisitCall(node);
            }

            return PlanNode.CallAsync<TRoot, Replacement<TResult>, TResult>(
                (ref TRoot root, Scope scope) =>
                {
                    var increment = (BoundSteps.Increment)(object)node.Create(ref root, scope);
                    return new((TResult)(object)(increment.Value * 2));
                },
                node.ParametersRead,
                node.Contract,
                node.DeclaredErrors,
                node.Location);
        }
    }

    private readonly record struct Replacement<TResult>(TResult Value) : IStep<TResult>
    {
        private static readonly Plan<Replacement<TResult>, TResult> s_plan = new(
            PlanNode.LeafAsync<Replacement<TResult>, TResult>(
                static (ref step, context) => new(step.Execute(context)),
                CallContract.Empty,
                [],
                isSynchronous: true));

        IPlan<TResult> IStep<TResult>.Plan => s_plan;

        public Result<TResult> Execute(StepContext context) => Flow.Ok(Value);
    }
}
