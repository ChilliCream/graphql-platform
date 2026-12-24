namespace Foam.Testing.Tests;

public sealed class RecordCallsTests
{
    [Fact]
    public async Task RecordCalls_Should_RecordConstructedInputsInOrder_When_ACompositionCallsAnotherPlan()
    {
        // arrange
        var plan = ReadTwice.Plan.RecordCalls(out var log);
        var request = new ReadTwice(7);
        Assert.Empty(log.Calls);

        // act
        var result = await StepRuntime.Default.ExecuteAsync(plan, request, default);
        var calls = log.Calls;
        await StepRuntime.Default.ExecuteAsync(ReadTwice.Plan, request, default);

        // assert
        Assert.Equal(8, result.Value);
        Assert.True(plan.Root.IsSynchronous);
        Assert.Collection(calls,
            call => Assert.Equal((typeof(ReadNumber), new ReadNumber(7)), (call.StepType, call.Inputs)),
            call => Assert.Equal((typeof(Lookup), new Lookup(8)), (call.StepType, call.Inputs)),
            call => Assert.Equal((typeof(ReadNumber), new ReadNumber(8)), (call.StepType, call.Inputs)));
        Assert.Equal(calls, log.Calls.AsEnumerable());
    }

    [Fact]
    public async Task RecordCalls_Should_KeepCallerVariables_When_ARewrittenCalleeReadsThem()
    {
        // arrange
        var value = PlanNode.Parameter<int>("value");
        var outer =
            PlanNode.Call<ReadTwice, ReadTwice, int>(static (ref _, _) => new(0), static () => ReadTwice.Plan.Root);
        var inner = PlanNode.Call<ReadTwice, Lookup, int>(static (ref _, _) => new(0), static () => Lookup.Plan.Root);
        var read = PlanNode.CallAsync<Lookup, ReadNumber, int>((ref _, scope) => new(scope.Get(value)), [value]);
        var root = PlanNode.Then(
            PlanNode.Ok<ReadTwice, int>(21),
            PlanNode.Lambda(value, outer.Update(inner.Update(read))));
        var original = new Plan<ReadTwice, int>(root);
        var request = new ReadTwice(0);
        Assert.Equal(21, (await StepRuntime.Default.ExecuteAsync(original, request, default)).Value);

        // act
        var recorded = original.RecordCalls(out var log);
        var result = await StepRuntime.Default.ExecuteAsync(recorded, request, default);

        // assert
        Assert.Equal(21, result.Value);
        Assert.Collection(log.Calls,
            call => Assert.Equal(new ReadTwice(0), call.Inputs),
            call => Assert.Equal(new Lookup(0), call.Inputs),
            call => Assert.Equal(new ReadNumber(21), call.Inputs));
    }

    [Fact]
    public async Task RecordCalls_Should_KeepCallerVariables_When_AConcreteCalleeIsUnchanged()
    {
        // arrange
        var value = PlanNode.Parameter<int>("value");
        var callee = PlanNode.Ok<Lookup, int>((ref _, scope) => scope.Get(value), parametersRead: [value]);
        var call = PlanNode.Call<ReadTwice, Lookup, int>(static (ref _, _) => new(0), callee);
        var original = new Plan<ReadTwice, int>(PlanNode.Then(
            PlanNode.Ok<ReadTwice, int>(21), PlanNode.Lambda(value, call)));

        // act
        var recorded = original.RecordCalls(out var log);
        var result = await StepRuntime.Default.ExecuteAsync(recorded, new ReadTwice(0), default);

        // assert
        Assert.Equal(21, result.Value);
        Assert.Equal(new Lookup(0), Assert.Single(log.Calls).Inputs);
        var root = Assert.IsType<ThenNode<ReadTwice, int, int>>(recorded.Root);
        var recordedCall = Assert.IsAssignableFrom<CallNode<ReadTwice, Lookup, int>>(root.Continuation.Body);
        Assert.Same(callee, recordedCall.Plan);
    }

    [Fact]
    public void Rewrite_Should_KeepTheLinkShared_When_TheCalleeRecursesAndIsUnchanged()
    {
        // arrange
        PlanNode<ReadTwice, int>? callee = null;
        var recursive = PlanNode.Call<ReadTwice, ReadTwice, int>(static (ref root, _) => root, () => callee!);
        var value = PlanNode.Parameter<int>("value");
        // The unbound read is only reachable through the shared link, so plan validation must not see it.
        callee = PlanNode.Conditional(PlanNode.Ok<ReadTwice, bool>(true), recursive,
            PlanNode.Ok<ReadTwice, int>((ref _, scope) => scope.Get(value), parametersRead: [value]));
        var original = new Plan<ReadTwice, int>(recursive);

        // act
        var rewritten = original.Rewrite(new IdentityVisitor());

        // assert
        Assert.Same(recursive, rewritten.Root);
        Assert.Same(callee, recursive.Plan);
    }

    [Fact]
    public void RecordCalls_Should_ThrowFOAM920_When_ARecursiveSharedCalleeReadsAnUnboundVariable()
    {
        // arrange
        PlanNode<ReadTwice, int> callee = null!;
        var recursive = PlanNode.CallRecursive<ReadTwice, ReadTwice, int>(static (ref root, _) => root, () => callee);
        var value = PlanNode.Parameter<int>("value");
        callee = PlanNode.Conditional(
            PlanNode.Ok<ReadTwice, bool>(true),
            recursive,
            PlanNode.Ok<ReadTwice, int>((ref _, scope) => scope.Get(value), parametersRead: [value]));
        var plan = new Plan<ReadTwice, int>(recursive);

        // act
        var error = Assert.Throws<InvalidOperationException>(() => plan.RecordCalls(out _));

        // assert
        Assert.Equal("FOAM920", error.Data["foam.code"]);
        Assert.Contains("'value'", error.Message);
    }

    private sealed class IdentityVisitor : PlanVisitor;

    [Fact]
    public async Task RecordCalls_Should_SkipReplacedAndUnreachedCalls_When_RewritesRunBeforeRecording()
    {
        // arrange
        var plan = ReadTwice.Plan.FailStep(StepSelector.OfType<ReadNumber>(), new Missing(42))
            .RecordCalls(out var log);

        // act
        var result = await StepRuntime.Default.ExecuteAsync(plan, new ReadTwice(7), default);

        // assert
        Assert.Equal(new Missing(42), result.Error.Value);
        Assert.Empty(log.Calls);
    }

    [Fact]
    public async Task RecordCalls_Should_LogBeforeCompletion_When_AnAsyncLeafSuspends()
    {
        // arrange
        var plan = ReadLater.Plan.RecordCalls(out var log);
        var input = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var root = new ReadLater(new TaskCompletionSource(), input.Task);

        // act
        var pending = StepRuntime.Default.ExecuteAsync(plan, root, default).AsTask();
        var beforeCompletion = log.Calls;
        input.SetResult(7);
        var result = await pending;

        // assert
        Assert.False(plan.Root.IsSynchronous);
        Assert.Equal(7, result.Value);
        var call = Assert.Single(beforeCompletion);
        Assert.Equal(typeof(ReadLater), call.StepType);
        Assert.Same(root, call.Inputs);
    }

    [Fact]
    public async Task RecordCalls_Should_LogOnce_When_ARecordedPlanRunsALeafRoot()
    {
        // arrange
        var plan = ReadNumber.Plan.RecordCalls(out var log);
        var root = new ReadNumber(7);

        // act
        var result = await StepRuntime.Default.ExecuteAsync(plan, root, default);

        // assert
        Assert.Equal(7, result.Value);
        var call = Assert.Single(log.Calls);
        Assert.Equal(typeof(ReadNumber), call.StepType);
        Assert.Equal(root, call.Inputs);
    }
}
