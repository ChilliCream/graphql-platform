using System.Collections.Immutable;
using System.Reflection;

namespace Foam.Tests;

public sealed class UnboundReadsTests
{
    // Guard: plan creation must not resolve a shared link, even when it points back to the root.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Plan_Should_KeepTheCalleeLazy_When_TheSharedLinkIsRecursive(bool marked)
    {
        // arrange
        var resolutions = 0;
        PlanNode<Root, int> root = null!;
        var call = marked
            ? PlanNode.CallRecursive<Root, Root, int>(static (ref input, _) => input, Resolve)
            : PlanNode.Call<Root, Root, int>(static (ref input, _) => input, Resolve);
        root = PlanNode.Conditional(PlanNode.Ok<Root, bool>(true), PlanNode.Ok<Root, int>(1), call);

        // act
        var plan = new Plan<Root, int>(root);

        // assert
        Assert.Same(root, plan.Root);
        Assert.Equal(0, resolutions);
        Assert.Same(root, call.Plan);
        Assert.Equal(1, resolutions);

        PlanNode<Root, int> Resolve()
        {
            resolutions++;
            return root;
        }
    }

    // Guard: the shared subtree is first seen bound and then seen unbound.
    [Fact]
    public void Plan_Should_ReportTheSharedReaderOnce_When_ManyPathsLeaveItUnbound()
    {
        // arrange
        var variable = PlanNode.Parameter<int>("value");
        var reader = PlanNode.Ok<Root, int>((ref _, scope) => scope.Get(variable), parametersRead: [variable]);
        PlanNode<Root, int> shared = reader;
        var test = PlanNode.Ok<Root, bool>(true);
        for (var i = 0; i < 24; i++)
        {
            shared = PlanNode.Conditional(test, shared, shared);
        }

        var bound = PlanNode.Then(PlanNode.Ok<Root, int>(1), PlanNode.Lambda(variable, shared));
        var root = PlanNode.Conditional(test, bound, shared);

        // act
        var error = Assert.Throws<InvalidOperationException>(() => new Plan<Root, int>(root));

        // assert
        Assert.Equal("FOAM920", error.Data["foam.code"]);
        Assert.Contains("The plan reads unbound variables: variable 'value' is read by the 'Ok' node.", error.Message);
    }

    // Guard: review traversal and add representative cases when the node model changes.
    [Fact]
    public void Plan_Should_RequireAReadCoverageReview_When_TheNodeModelChanges()
    {
        // arrange
        var types = typeof(PlanNode)
            .Assembly.GetTypes()
            .Where(type => typeof(PlanNode).IsAssignableFrom(type))
            .ToArray();

        // act
        var concrete = types.Where(type => !type.IsAbstract).Select(SimpleName).Order().ToArray();
        var readOwners = types
            .Where(type =>
                type.GetFields(
                        BindingFlags.Instance
                            | BindingFlags.Public
                            | BindingFlags.NonPublic
                            | BindingFlags.DeclaredOnly)
                    .Any(field => field.FieldType == typeof(ImmutableArray<ParameterNode>))
            )
            .Select(SimpleName)
            .Order()
            .ToArray();

        // assert
        Assert.Equal(
            new[]
            {
                "AsyncCallNode",
                "AsyncLeafCallNode",
                "CompositionCallNode",
                "ConditionalNode",
                "DoNode",
                "FailNode",
                "FinallyNode",
                "ForEachNode",
                "InvokeNode",
                "LambdaNode",
                "MapNode",
                "ObserveNode",
                "OkNode",
                "OrElseNode",
                "ParallelForEachNode",
                "ParameterNode",
                "ProvideNode",
                "RecursiveCallNode",
                "StepEntryNode",
                "SwitchNode",
                "ThenNode",
                "UsingNode",
                "ValidateNode",
                "WhenAllNode",
                "WhenAllNode",
                "WhenAllNode"
            },
            concrete);
        Assert.Equal(new[] { "CallNode", "FailNode", "OkNode", "ProvideNode" }, readOwners);

        static string SimpleName(Type type) => type.Name.Split('`')[0];
    }

    // Guard: the shared and recursive rows also start with an empty scope on master.
    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(false, false, 0)]
    [InlineData(false, true, 0)]
    public async Task RunAsync_Should_PassTheCallerScope_When_TheCalleeIsConcrete(
        bool concrete,
        bool recursive,
        int expected)
    {
        // arrange: observe the scope without reading a variable.
        var callee = PlanNode.Ok<Root, int>(static (ref _, scope) => scope.Equals(default(Scope)) ? 0 : 1);
        var call = (concrete, recursive) switch
        {
            (true, _) => PlanNode.Call<Root, Root, int>(static (ref input, _) => input, callee),
            (_, true) => PlanNode.CallRecursive<Root, Root, int>(static (ref input, _) => input, () => callee),
            _ => PlanNode.Call<Root, Root, int>(static (ref input, _) => input, () => callee)
        };
        var parameter = PlanNode.Parameter<int>("value");
        var plan = new Plan<Root, int>(PlanNode.Then(PlanNode.Ok<Root, int>(42), PlanNode.Lambda(parameter, call)));

        // act
        var result = await StepRuntime.Default.ExecuteAsync(plan, new Root(), default);

        // assert
        Assert.Equal(expected, result.Value);
    }

    // Guard: this depth also works on master, which used less stack per node.
    [Fact]
    public void Plan_Should_BuildWithoutExhaustingTheStack_When_TheTreeIsDeep()
    {
        // arrange
        var condition = PlanNode.Ok<Root, bool>(true);
        var fallback = PlanNode.Ok<Root, int>(0);
        PlanNode<Root, int> root = fallback;
        for (var i = 0; i < 5_000; i++)
        {
            root = PlanNode.Conditional(condition, root, fallback);
        }

        Plan<Root, int>? plan = null;
        var thread = new Thread(() => plan = new Plan<Root, int>(root), 1024 * 1024);

        // act
        thread.Start();
        thread.Join();

        // assert
        Assert.NotNull(plan);
        Assert.Same(root, plan.Root);
    }

    // Guard: construction on master also reports the callback's read after the body read.
    [Fact]
    public void Plan_Should_ReportTheCancellationReader_When_ProvideReadsAnUnboundVariable()
    {
        // arrange
        var bodyValue = PlanNode.Parameter<int>("bodyValue");
        var cancellationValue = PlanNode.Parameter<int>("cancellationValue");
        var body =
            PlanNode.Ok<Root, int>(
                (ref _, scope) => scope.Get(bodyValue),
                new("Body.cs", 3, 5),
                parametersRead: [bodyValue]);
        var root = PlanNode.Provide(
            PlanNode.Ok<Root, CancellationToken>(CancellationToken.None),
            body,
            (ref _, scope) => Flow.Error(scope.Get(cancellationValue)),
            new("Provide.cs", 7, 9),
            parametersRead: [cancellationValue]);

        // act
        var error = Assert.Throws<InvalidOperationException>(() => new Plan<Root, int>(root));

        // assert
        Assert.Equal("FOAM920", error.Data["foam.code"]);
        Assert.Contains(
            "variable 'bodyValue' is read by the 'Ok' node at 'Body.cs(3,5)'; "
                + "variable 'cancellationValue' is read by the 'Provide' node at 'Provide.cs(7,9)'.",
            error.Message);
    }

    // Guard: master also accepts a cancellation read bound by an enclosing lambda.
    [Fact]
    public void Plan_Should_AcceptTheCancellationReader_When_AnEnclosingLambdaBindsItsVariable()
    {
        // arrange
        var value = PlanNode.Parameter<int>("value");
        var provide = PlanNode.Provide(
            PlanNode.Ok<Root, CancellationToken>(CancellationToken.None),
            PlanNode.Ok<Root, int>(1),
            (ref _, scope) => Flow.Error(scope.Get(value)),
            parametersRead: [value]);
        var root = PlanNode.Then(PlanNode.Ok<Root, int>(42), PlanNode.Lambda(value, provide));

        // act
        var plan = new Plan<Root, int>(root);

        // assert
        Assert.Same(root, plan.Root);
    }

    // Guard: master also avoids repeated work on shared readers, through its node caches.
    [Fact]
    public void Plan_Should_BoundAllocationGrowth_When_TheSameReaderOccursOnManyPaths()
    {
        // arrange
        var shallow = CreateRoot(8);
        var deep = CreateRoot(16);

        // act
        var shallowBytes = Measure(shallow);
        var deepBytes = Measure(deep);

        // assert: twice as many distinct levels, but 256 times as many paths to the reader.
        Assert.True(
            deepBytes <= 4 * shallowBytes,
            $"Allocated {shallowBytes} B at depth 8 and {deepBytes} B at depth 16.");

        static long Measure(PlanNode<Root, int> root)
            => Allocations.MeasureSmallestRound(() => new Plan<Root, int>(root).Root == root, iterations: 1);

        static PlanNode<Root, int> CreateRoot(int depth)
        {
            var value = PlanNode.Parameter<int>("value");
            var test = PlanNode.Ok<Root, bool>(true);
            PlanNode<Root, int> shared =
                PlanNode.Ok<Root, int>((ref _, scope) => scope.Get(value), parametersRead: [value]);
            for (var i = 0; i < depth; i++)
            {
                shared = PlanNode.Conditional(test, shared, shared);
            }

            return PlanNode.Then(PlanNode.Ok<Root, int>(42), PlanNode.Lambda(value, shared));
        }
    }

    private sealed record Root : IStep<int>
    {
        private static readonly Plan<Root, int> s_plan = new(
            PlanNode.LeafAsync<Root, int>(static (ref step, context) => step.Execute(context), CallContract.Empty, []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private ValueTask<Result<int>> Execute(StepContext context) => throw new NotSupportedException();
    }
}
