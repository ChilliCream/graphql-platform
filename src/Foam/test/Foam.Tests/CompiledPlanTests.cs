using System.Runtime.CompilerServices;
using Foam.Testing;
using static Foam.Flow;

namespace Foam.Tests;

public sealed class CompiledPlanTests
{
    [Fact]
    public async Task Rewrite_Should_DropTheMethodOnlyUpToTheRoot_When_ANestedStepIsReplaced()
    {
        // arrange
        var leaf = PlanNode.CallAsync<Request, Constant, int>(static (ref _, _) => new(1));
        var inner = Compose(leaf, siblingIndex: 5, index: 2);
        var middle = Compose(Call(inner), siblingIndex: 4, index: 1);
        var plan = new Plan<Request, int>(Compose(Call(middle), siblingIndex: 3, index: 0));
        var original = new Request(new int[6]);
        var rewritten = new Request(new int[6]);

        // act
        var before = await StepRuntime.Default.RunAsync(plan, original, default);
        var replacement = plan.Replace(leaf, PlanNode.CallAsync<Request, Constant, int>(static (ref _, _) => new(10)));
        var after = await StepRuntime.Default.RunAsync(replacement, rewritten, default);

        // assert
        Assert.Equal(7, before.Value);
        Assert.Equal(16, after.Value);
        Assert.Equal([1, 1, 1, 1, 1, 1], original.MethodCalls);
        Assert.Equal([0, 0, 0, 1, 1, 1], rewritten.MethodCalls);
    }

    [Fact]
    public async Task Rewrite_Should_KeepTheSameMethod_When_TheVisitorChangesNothing()
    {
        // arrange
        var plan = new Plan<Request, int>(Count(Call(Count(PlanNode.Ok<Request, int>(1), 1)), 0));
        var request = new Request(new int[2]);

        // act
        var rewritten = plan.Rewrite(new NoChanges());
        var result = await StepRuntime.Default.RunAsync(rewritten, request, default);

        // assert
        Assert.Same(plan.Root, rewritten.Root);
        Assert.Equal(1, result.Value);
        Assert.Equal([1, 1], request.MethodCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_LetTheMethodCheckCancellation_When_APlanCarriesAMethod(bool asynchronous)
    {
        // arrange
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var exception = new OperationCanceledException(cancellation.Token);
        var request = new Request(new int[1]);
        var node = asynchronous
            ? AsyncNode().WithCompiledAsync(Check)
            : PlanNode.Ok<Request, int>(0).WithCompiledAsync(Check);
        var plan = new Plan<Request, int>(node);

        // act
        var pending = StepRuntime
            .Default.RunAsync(plan, request, StepRuntime.Default.CreateContext(cancellationToken: cancellation.Token))
            .AsTask();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);

        // assert
        Assert.True(pending.IsCanceled);
        Assert.Same(exception, error);
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal([1], request.MethodCalls);

        [MethodImpl(MethodImplOptions.NoInlining)]
        ValueTask<Result<int>> Check(ref Request root, StepContext context)
        {
            root.MethodCalls[0]++;
            if (context.CancellationToken.IsCancellationRequested)
            {
                throw exception;
            }
            return new(Ok(1));
        }
    }

    [Fact]
    public async Task RunAsync_Should_UseBothForms_When_AnAsyncCompositionLosesItsMethod()
    {
        // arrange
        var ambient = new AsyncLocal<int> { Value = 1 };
        var request = new Request(new int[1]);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var leaf = AsyncNode();
        var childValue = PlanNode.Parameter<int>("childValue");
        var child = PlanNode
            .Then(
                leaf,
                PlanNode.Lambda(
                    childValue,
                    PlanNode.Ok<Request, int>((ref _, scope) => scope.Get(childValue), parametersRead: [childValue])))
            .WithCompiledAsync((ref _, context) => Compiled(context));
        var source = Call(child);
        var value = PlanNode.Parameter<int>("value");
        var plan = new Plan<Request, int>(
            PlanNode.Then(
                source,
                PlanNode.Lambda(
                    value,
                    PlanNode.Ok<Request, int>(
                        (ref _, scope) => scope.Get(value) + ambient.Value,
                        parametersRead: [value]))));
        var rewrite = plan.Replace(
            leaf,
            PlanNode.CallAsync<Request, Constant, int>(
                (ref _, _) =>
                {
                    ambient.Value = 100;
                    return new Constant(11);
                }));

        // act
        var pending = StepRuntime.Default.RunAsync(plan, request, default);
        var suspended = !pending.IsCompleted;
        release.SetResult();
        var compiledResult = await pending;
        var walkedResult = await StepRuntime.Default.RunAsync(rewrite, request, default);

        // assert
        Assert.True(suspended);
        Assert.Equal(8, compiledResult.Value);
        Assert.Equal(12, walkedResult.Value);
        Assert.Equal(1, ambient.Value);
        Assert.Equal([1], request.MethodCalls);

        [MethodImpl(MethodImplOptions.NoInlining)]
        async ValueTask<Result<int>> Compiled(StepContext context)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            request.MethodCalls[0]++;
            ambient.Value = 100;
            await release.Task.ConfigureAwait(false);
            return Ok(7);
        }
    }

    [Fact]
    public async Task Run_Should_InvokeTheMethod_When_AScalarSelectorCarriesIt()
    {
        // arrange
        var request = new Request(new int[1]);
        var selector = Count(PlanNode.Ok<Request, int>(5), 0);
        var plan = new Plan<Request, int>(
            PlanNode.Map(PlanNode.Ok<Request, int>(1), PlanNode.Lambda(PlanNode.Parameter<int>("value"), selector)));

        // act
        var result = await StepRuntime.Default.RunAsync(plan, request, default);

        // assert
        Assert.Equal(5, result.Value);
        Assert.Equal([1], request.MethodCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Plan_Should_RejectTheNode_When_ItHasACompiledMethodAndUnboundReads(bool asynchronous)
    {
        // arrange
        var value = PlanNode.Parameter<int>("value", new("Bind.cs", 2, 3));
        var reader =
            PlanNode.Ok<Request, int>(
                (ref _, scope) => scope.Get(value),
                new("Read.cs", 5, 7),
                parametersRead: [value]);
        var node = asynchronous
            ? PlanNode
                .Then(AsyncNode(), PlanNode.Lambda(PlanNode.Parameter<int>("other"), reader))
                .WithCompiledAsync(static (ref _, _) => new(Ok(1)))
            : reader.WithCompiledAsync(static (ref _, _) => new(Ok(1)));

        // act
        var error = Assert.Throws<InvalidOperationException>(() => new Plan<Request, int>(node));

        // assert
        Assert.Equal("FOAM920", error.Data["foam.code"]);
        Assert.Contains("variable 'value' at 'Bind.cs(2,3)' is read by the 'Ok' node at 'Read.cs(5,7)'", error.Message);
        Assert.Contains("Keep each reader within the lambda that binds its variable.", error.Message);
    }

    [Fact]
    public async Task WithoutCompiledMethods_Should_StripTheRecursiveLink_When_APlanLinksBackToItself()
    {
        // arrange
        PlanNode<Request, int>? root = null;
        var recursive =
            PlanNode.Call<Request, Request, int>(
                static (ref request, _) => request with { Depth = request.Depth - 1 },
                () => root!);
        root = PlanNode
            .Conditional(
                PlanNode.Ok<Request, bool>(static (ref request, _) => request.Depth == 0),
                AsyncNode(),
                recursive)
            .WithCompiledAsync(RunCompiled);
        var original = new Plan<Request, int>(root);
        var request = new Request(new int[1], Depth: 2);

        // act
        var stripped = original.WithoutCompiledMethods();
        var result = await StepRuntime.Default.RunAsync(stripped, request, default);

        // assert
        Assert.Equal(7, result.Value);
        Assert.Equal([0], request.MethodCalls);
        Assert.True(original.Root.HasCompiledMethod);
        var conditional = Assert.IsType<ConditionalNode<Request, int>>(stripped.Root);
        var link = Assert.IsType<CallNode<Request, Request, int>>(conditional.IfFalse, exactMatch: false);
        Assert.Same(stripped.Root, link.Plan);
        Assert.False(stripped.Root.HasCompiledMethod);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static ValueTask<Result<int>> RunCompiled(ref Request root, StepContext context)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            root.MethodCalls[0]++;
            return new(Ok(7));
        }
    }

    private static PlanNode<Request, int> Compose(PlanNode<Request, int> source, int siblingIndex, int index)
    {
        var value = PlanNode.Parameter<int>("value");
        var sibling = PlanNode.Parameter<int>("sibling");
        return Count(
            PlanNode.Then(
                source,
                PlanNode.Lambda(
                    value,
                    PlanNode.Then(
                        Call(Count(PlanNode.Ok<Request, int>(2), siblingIndex)),
                        PlanNode.Lambda(
                            sibling,
                            PlanNode.Ok<Request, int>(
                                (ref _, scope) => scope.Get(value) + scope.Get(sibling),
                                parametersRead: [value, sibling]))))),
            index);
    }

    private static PlanNode<Request, int> Count(PlanNode<Request, int> node, int index)
    {
        return node.WithCompiledAsync(RunAsync);

        [MethodImpl(MethodImplOptions.NoInlining)]
        ValueTask<Result<int>> RunAsync(ref Request root, StepContext context)
        {
            root.MethodCalls[index]++;
            return PlanNode.RunAsync(node, root, context);
        }
    }

    private static CallNode<Request, Request, int> Call(PlanNode<Request, int> node)
        => PlanNode.Call<Request, Request, int>(static (ref root, _) => root, node);

    private static PlanNode<Request, int> AsyncNode()
        => PlanNode.CallAsync<Request, Constant, int>(static (ref _, _) => new(7));

    private sealed class NoChanges : PlanVisitor;

    private sealed record Request(int[] MethodCalls, int Depth = 0) : IStep<int>
    {
        private static readonly Plan<Request, int> s_plan = new(
            PlanNode.LeafAsync<Request, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private ValueTask<Result<int>> Execute(StepContext context) => throw new NotSupportedException();
    }

    private sealed class Constant(int value) : IStep<int>
    {
        private static readonly Plan<Constant, int> s_plan = new(
            PlanNode.LeafAsync<Constant, int>(
                static (ref step, context) => new(step.Execute(context)),
                CallContract.Empty,
                [],
                isSynchronous: true));

        IPlan<int> IStep<int>.Plan => s_plan;

        private Result<int> Execute(StepContext context) => Ok(value);
    }
}
