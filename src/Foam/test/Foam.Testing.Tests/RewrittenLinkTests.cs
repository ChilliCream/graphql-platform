using Foam.Tests;

namespace Foam.Testing.Tests;

public sealed class RewrittenLinkTests
{
    [Fact]
    public async Task Rewrite_Should_KeepCallerVariables_When_ARewrittenCalleeReadsThem()
    {
        // arrange
        var value = PlanNode.Parameter<int>("value");
        var outer =
            PlanNode.Call<ReadTwice, ReadTwice, int>(static (ref _, _) => new(0), static () => ReadTwice.Plan.Root);
        var inner = PlanNode.Call<ReadTwice, Lookup, int>(static (ref _, _) => new(0), static () => Lookup.Plan.Root);
        var read = PlanNode.CallAsync<Lookup, Reads.ReadNumber, int>((ref _, scope) => new(scope.Get(value)), [value]);
        var root = PlanNode.Then(
            PlanNode.Ok<ReadTwice, int>(21),
            PlanNode.Lambda(value, outer.Update(inner.Update(read))));
        var original = new Plan<ReadTwice, int>(root);
        var request = new ReadTwice(0);
        Assert.Equal(21, (await StepRuntime.Default.ExecuteAsync(original, request, default)).Value);
        var visitor = new RebuildCallsVisitor();

        // act
        var rewritten = original.Rewrite(visitor);
        var result = await StepRuntime.Default.ExecuteAsync(rewritten, request, default);

        // assert
        Assert.Equal(21, result.Value);
        Assert.Equal([new ReadTwice(0), new Lookup(0), new Reads.ReadNumber(21)], visitor.Steps);
    }

    [Fact]
    public async Task Rewrite_Should_KeepCallerVariables_When_AConcreteCalleeIsUnchanged()
    {
        // arrange
        var value = PlanNode.Parameter<int>("value");
        var callee = PlanNode.Ok<Lookup, int>((ref _, scope) => scope.Get(value), parametersRead: [value]);
        var call = PlanNode.Call<ReadTwice, Lookup, int>(static (ref _, _) => new(0), callee);
        var original = new Plan<ReadTwice, int>(
            PlanNode.Then(PlanNode.Ok<ReadTwice, int>(21), PlanNode.Lambda(value, call)));
        var visitor = new RebuildCallsVisitor();

        // act
        var rewritten = original.Rewrite(visitor);
        var result = await StepRuntime.Default.ExecuteAsync(rewritten, new ReadTwice(0), default);

        // assert
        Assert.Equal(21, result.Value);
        Assert.Equal([new Lookup(0)], visitor.Steps);
        var root = Assert.IsType<ThenNode<ReadTwice, int, int>>(rewritten.Root);
        var rewrittenCall = Assert.IsType<CallNode<ReadTwice, Lookup, int>>(root.Continuation.Body, exactMatch: false);
        Assert.NotSame(call, rewrittenCall);
        Assert.Same(callee, rewrittenCall.Plan);
    }

    [Fact]
    public void Rewrite_Should_KeepTheLinkShared_When_TheCalleeRecursesAndIsUnchanged()
    {
        // arrange
        PlanNode<ReadTwice, int>? callee = null;
        var recursive = PlanNode.Call<ReadTwice, ReadTwice, int>(static (ref root, _) => root, () => callee!);
        var value = PlanNode.Parameter<int>("value");
        // The unbound read is only reachable through the shared link, so plan validation must not see it.
        callee = PlanNode.Conditional(
            PlanNode.Ok<ReadTwice, bool>(true),
            recursive,
            PlanNode.Ok<ReadTwice, int>((ref _, scope) => scope.Get(value), parametersRead: [value]));
        var original = new Plan<ReadTwice, int>(recursive);

        // act
        var rewritten = original.Rewrite(new IdentityVisitor());

        // assert
        Assert.Same(recursive, rewritten.Root);
        Assert.Same(callee, recursive.Plan);
    }

    [Fact]
    public void Rewrite_Should_ThrowFOAM920_When_ARecursiveSharedCalleeReadsAnUnboundVariable()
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
        var error = Assert.Throws<InvalidOperationException>(() => plan.Rewrite(new RebuildCallsVisitor()));

        // assert
        Assert.Equal("FOAM920", error.Data["foam.code"]);
        Assert.Contains("'value'", error.Message);
    }

    private sealed class IdentityVisitor : PlanVisitor;
}
