namespace Foam.Tests;

public sealed class RecursiveRewriteScopeTests
{
    [Theory]
    [InlineData("CS", false, 1, 902)]
    [InlineData("CS", false, 3, 1007)]
    [InlineData("CS", false, 5, 1114)]
    [InlineData("CCS", false, 1, 902)]
    [InlineData("CCS", false, 3, 1007)]
    [InlineData("CCS", false, 5, 1013)]
    [InlineData("CS", true, 1, 902)]
    [InlineData("CS", true, 3, 1007)]
    [InlineData("CS", true, 5, 1114)]
    [InlineData("CR", false, 1, 902)]
    [InlineData("CR", false, 3, 1007)]
    [InlineData("CR", false, 5, 1114)]
    public async Task Rewrite_Should_PreserveBindings_When_APlanEntersTheCycleThroughItsReader(
        string edges,
        bool introducesRead,
        int depth,
        int expected)
    {
        // arrange: an outer binder enters the cycle at its reader.
        var calls = 0;
        var (plan, gate, payment, read) = CreateCycle(edges, edges.Length - 1, true, !introducesRead, () => calls++);
        var input = new Countdown(depth);
        Assert.Equal(
            introducesRead ? depth + 1 : expected,
            (await StepRuntime.Default.ExecuteAsync(plan, input, default)).Value);

        // act
        var withReader = introducesRead ? plan.Replace(payment, read) : plan;
        var replaced = withReader.Replace(gate, PlanNode.Ok<Countdown, bool>(true));
        var value = await StepRuntime.Default.ExecuteAsync(replaced, input, default);
        var visitor = new RebuildCallsVisitor();
        var rebuilt = withReader.Rewrite(visitor);
        calls = 0;
        var rebuiltValue = await StepRuntime.Default.ExecuteAsync(rebuilt, input, default);

        // assert
        Assert.Equal(expected, value.Value);
        Assert.Equal(expected, rebuiltValue.Value);
        Assert.Equal(depth + 1, calls);
        Assert.Equal(calls, visitor.Steps.Count);
    }

    [Theory]
    [InlineData(1, 102)]
    [InlineData(3, 206)]
    [InlineData(5, 312)]
    public async Task Replace_Should_PassCallerBindings_When_AChangedSharedLinkBecomesConcrete(int depth, int expected)
    {
        // arrange: both calls in the cycle start as shared links.
        var (plan, _, payment, read) = CreateCycle("SS", 0, false, false, static () => { });
        var input = new Countdown(depth);
        Assert.Equal(depth + 1, (await StepRuntime.Default.ExecuteAsync(plan, input, default)).Value);
        var (reference, _, _, _) = CreateCycle("SS", 0, false, true, static () => { });
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await StepRuntime.Default.ExecuteAsync(reference, input, default)
        );
        Assert.Equal("FOAM919", missing.Data["foam.code"]);

        // act
        var replaced = plan.Replace(payment, read);
        var visitor = new RebuildCallsVisitor();
        var rebuilt = replaced.Rewrite(visitor);

        // assert
        Assert.Equal(expected, (await StepRuntime.Default.ExecuteAsync(replaced, input, default)).Value);
        Assert.Equal(expected, (await StepRuntime.Default.ExecuteAsync(rebuilt, input, default)).Value);
        Assert.Equal(depth, visitor.Steps.Count);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(20)]
    public async Task Rewrite_Should_NotChangeTheValue_When_TwoCyclesShareAReader(int depth)
    {
        // arrange: both binders call the same reader, which can recurse into either binder.
        var variable = PlanNode.Parameter<int>("value");
        var gate = PlanNode.Ok<Countdown, bool>(true);
        var payment = PlanNode.Ok<Countdown, int>((ref _, scope) => scope.Get(variable), parametersRead: [variable]);
        var stop = PlanNode.Ok<Countdown, bool>(static (ref input, _) => input.Remaining == 0);
        var even = PlanNode.Ok<Countdown, bool>(static (ref input, _) => input.Remaining % 2 == 0);
        PlanNode<Countdown, int> first = null!;
        PlanNode<Countdown, int> second = null!;
        var next = PlanNode.Conditional(
            even,
            PlanNode.Call<Countdown, Countdown, int>(static (ref input, _) => new(input.Remaining - 1), () => first),
            PlanNode.CallRecursive<Countdown, Countdown, int>(
                static (ref input, _) => new(input.Remaining - 1),
                () => second));
        var reader = PlanNode.Conditional(
            gate,
            Sum(payment, PlanNode.Conditional(stop, PlanNode.Ok<Countdown, int>(0), next)),
            PlanNode.Ok<Countdown, int>(-1));
        first = Bind(1);
        second = Bind(2);
        var plan = new Plan<Countdown, int>(first);
        var input = new Countdown(depth);
        var original = await StepRuntime.Default.ExecuteAsync(plan, input, default);
        Assert.Equal(depth + 1 + (depth + 1) / 2, original.Value);

        // act and assert
        var visits = 0;
        var countedGate =
            PlanNode.Ok<Countdown, bool>(
                (ref _, _) =>
                {
                    visits++;
                    return true;
                });
        var replaced = plan.Replace(gate, countedGate);
        var replacedResult = await StepRuntime.Default.ExecuteAsync(replaced, input, default);
        Assert.Equal(original.Value, replacedResult.Value);
        Assert.Equal(depth + 1, visits);

        var visitor = new RebuildCallsVisitor();
        var rebuilt = plan.Rewrite(visitor);
        var rebuiltResult = await StepRuntime.Default.ExecuteAsync(rebuilt, input, default);
        Assert.Equal(original.Value, rebuiltResult.Value);
        Assert.Equal(2 * depth + 1, visitor.Steps.Count);

        PlanNode<Countdown, int> Bind(int value)
            => PlanNode.Then(
                PlanNode.Ok<Countdown, int>(value),
                PlanNode.Lambda(
                    variable,
                    PlanNode.Call<Countdown, Countdown, int>(static (ref input, _) => input, reader)));
    }

    [Theory]
    [InlineData(true, false, 1, 902)]
    [InlineData(true, false, 3, 1107)]
    [InlineData(true, false, 5, 1314)]
    [InlineData(false, false, 1, 902)]
    [InlineData(false, false, 3, 1107)]
    [InlineData(false, false, 5, 1314)]
    [InlineData(true, true, 1, 91)]
    [InlineData(true, true, 3, 112)]
    [InlineData(true, true, 5, 133)]
    public async Task Rewrite_Should_BreakBothCycles_When_OneBackEdgeBypassesTheFirstCut(
        bool firstBinds,
        bool separateVariables,
        int depth,
        int expected)
    {
        // arrange: entry -> reader, first -> second -> reader, reader -> first or second.
        var x = PlanNode.Parameter<int>("x");
        var y = PlanNode.Parameter<int>("y");
        var variable = separateVariables ? y : x;
        var gateFirst = PlanNode.Ok<Countdown, bool>(true);
        var gateSecond = PlanNode.Ok<Countdown, bool>(true);
        var gateReader = PlanNode.Ok<Countdown, bool>(true);
        var one = PlanNode.Ok<Countdown, int>(1);
        var zero = PlanNode.Ok<Countdown, int>(0);
        var stop = PlanNode.Ok<Countdown, bool>(static (ref input, _) => input.Remaining == 0);
        var even = PlanNode.Ok<Countdown, bool>(static (ref input, _) => input.Remaining % 2 == 0);
        PlanNode<Countdown, int> first = null!;
        PlanNode<Countdown, int> second = null!;
        var dispatch = PlanNode.Conditional(
            even,
            PlanNode.Call<Countdown, Countdown, int>(Descend, () => first),
            PlanNode.CallRecursive<Countdown, Countdown, int>(Descend, () => second));
        var reader = Member(
            gateReader,
            PlanNode.Ok<Countdown, int>((ref _, scope) => scope.Get(variable), parametersRead: [variable]),
            dispatch);
        second = Bind(
            variable,
            separateVariables ? PlanNode.Ok<Countdown, int>(20) : ValueAtDepth(200),
            Member(gateSecond, one, PlanNode.Call<Countdown, Countdown, int>(Descend, reader)));
        first = Member(gateFirst, one, PlanNode.Call<Countdown, Countdown, int>(Descend, second));
        if (firstBinds)
        {
            first = Bind(x, ValueAtDepth(100), first);
        }

        var entry = PlanNode.Call<Countdown, Countdown, int>(static (ref input, _) => input, reader);
        var plan = new Plan<Countdown, int>(
            Bind(variable, separateVariables ? PlanNode.Ok<Countdown, int>(90) : ValueAtDepth(900), entry));
        var input = new Countdown(depth);
        Assert.Equal(expected, (await StepRuntime.Default.ExecuteAsync(plan, input, default)).Value);

        // act and assert
        foreach (var gate in new[] { gateFirst, gateSecond, gateReader })
        {
            var replaced = plan.Replace(gate, PlanNode.Ok<Countdown, bool>(true));
            Assert.Equal(expected, (await StepRuntime.Default.ExecuteAsync(replaced, input, default)).Value);

            var visitor = new RebuildCallsVisitor();
            var rebuilt = replaced.Rewrite(visitor);
            Assert.Equal(expected, (await StepRuntime.Default.ExecuteAsync(rebuilt, input, default)).Value);
            Assert.Equal(depth + 1, visitor.Steps.Count);
        }

        PlanNode<Countdown, int> Member(
            PlanNode<Countdown, bool> gate,
            PlanNode<Countdown, int> payment,
            PlanNode<Countdown, int> next)
            => PlanNode.Conditional(gate, Sum(payment, PlanNode.Conditional(stop, zero, next)), zero);

        static PlanNode<Countdown, int> Bind(
            ParameterNode<int> parameter,
            PlanNode<Countdown, int> value,
            PlanNode<Countdown, int> body)
            => PlanNode.Then(value, PlanNode.Lambda(parameter, body));

        static PlanNode<Countdown, int> ValueAtDepth(int value)
            => PlanNode.Ok<Countdown, int>((ref input, _) => value + input.Remaining);

        static Countdown Descend(ref Countdown input, Scope scope) => new(input.Remaining - 1);
    }

    [Fact]
    public void Replace_Should_CutTheLatestCall_When_BothCallsCanBeCut()
    {
        // arrange
        PlanNode<Countdown, int> root = null!;
        var back =
            PlanNode.Call<Countdown, Countdown, int>(static (ref input, _) => new(input.Remaining - 1), () => root);
        var forward = PlanNode.Call<Countdown, Countdown, int>(static (ref input, _) => input, back);
        var stop = PlanNode.Ok<Countdown, bool>(static (ref input, _) => input.Remaining == 0);
        root = PlanNode.Conditional(stop, PlanNode.Ok<Countdown, int>(0), forward);
        var plan = new Plan<Countdown, int>(root);

        // act
        var rewritten = plan.Replace(stop, PlanNode.Ok<Countdown, bool>(static (ref input, _) => input.Remaining <= 0));

        // assert: the latest edge is the call back to the root, not the call into the second member.
        var conditional = Assert.IsType<ConditionalNode<Countdown, int>>(rewritten.Root);
        var rewrittenForward =
            Assert.IsType<CallNode<Countdown, Countdown, int>>(conditional.IfFalse, exactMatch: false);
        Assert.StartsWith("CompositionCallNode", rewrittenForward.GetType().Name);
        var rewrittenBack =
            Assert.IsType<CallNode<Countdown, Countdown, int>>(rewrittenForward.Plan, exactMatch: false);
        Assert.StartsWith("RecursiveCallNode", rewrittenBack.GetType().Name);
        Assert.Same(rewritten.Root, rewrittenBack.Plan);
    }

    [Theory]
    [InlineData("CSC", 1, true)] // r050: the rewritten concrete path exposes an unbound root read.
    [InlineData("CS", 1, false)] // r062, r068, r074, r100: the replacement introduces a root read.
    [InlineData("SC", 1, false)]
    [InlineData("SS", 1, false)]
    [InlineData("CR", 1, false)]
    [InlineData("RC", 1, false)] // r104 and r108: across a fallback cut.
    [InlineData("RR", 1, false)]
    public void Replace_Should_GiveTheOrdinaryGuide_When_TheRewrittenRootReadsAnUnboundVariable(
        string edges,
        int entry,
        bool hasReader)
    {
        // arrange
        var (plan, gate, payment, read) = CreateCycle(edges, entry, false, hasReader, static () => { });

        // act
        var error =
            Assert.Throws<InvalidOperationException>(() =>
                hasReader ? plan.Replace(gate, PlanNode.Ok<Countdown, bool>(true)) : plan.Replace(payment, read)
            );

        // assert
        Assert.Equal("FOAM920", error.Data["foam.code"]);
        Assert.Contains("Keep each reader within the lambda that binds its variable.", error.Message);
        Assert.DoesNotContain("A recursive call does not pass the caller's variables.", error.Message);
    }

    [Fact]
    public async Task Replace_Should_KeepAnAcyclicRecursiveLinkAsynchronous_When_ItsCalleeChanges()
    {
        // arrange
        var callee = PlanNode.Ok<Countdown, int>(1);
        var plan = new Plan<Countdown, int>(
            PlanNode.CallRecursive<Countdown, Countdown, int>(static (ref input, _) => input, () => callee));

        // act
        var rewritten = plan.Replace(callee, PlanNode.Ok<Countdown, int>(7));
        var result = await StepRuntime.Default.ExecuteAsync(rewritten, new Countdown(0), default);

        // assert
        Assert.False(rewritten.Root.IsSynchronous);
        Assert.Equal(7, result.Value);
    }

    // Guard: both the recursive and nonrecursive rewrites also run on master.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replace_Should_RunTheRewrittenCallee_When_ItHasNoUnboundReads(bool recursive)
    {
        // arrange
        var value = PlanNode.Parameter<int>("value");
        var done = PlanNode.Ok<Countdown, int>(1);
        PlanNode<Countdown, int> callee = done;
        if (recursive)
        {
            var stop = PlanNode.Ok<Countdown, bool>(static (ref input, _) => input.Remaining == 0);
            var back =
                PlanNode.CallRecursive<Countdown, Countdown, int>(
                    static (ref input, _) => new(input.Remaining - 1),
                    () => callee);
            callee = PlanNode.Conditional(stop, done, back);
        }

        var call = PlanNode.Call<Countdown, Countdown, int>(static (ref input, _) => input, () => callee);
        var root = PlanNode.Then(PlanNode.Ok<Countdown, int>(42), PlanNode.Lambda(value, call));
        var plan = new Plan<Countdown, int>(root);

        // act
        var rewritten = plan.Replace(done, PlanNode.Ok<Countdown, int>(7));
        var result = await StepRuntime.Default.ExecuteAsync(rewritten, new Countdown(3), default);

        // assert
        Assert.Equal(7, result.Value);
        Assert.Equal(1, (await StepRuntime.Default.ExecuteAsync(plan, new Countdown(3), default)).Value);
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

    private static PlanNode<Countdown, int> Sum(PlanNode<Countdown, int> left, PlanNode<Countdown, int> right)
    {
        var first = PlanNode.Parameter<int>("first");
        var rest = PlanNode.Parameter<int>("rest");
        return PlanNode.Then(
            left,
            PlanNode.Lambda(
                first,
                PlanNode.Then(
                    right,
                    PlanNode.Lambda(
                        rest,
                        PlanNode.Ok<Countdown, int>(
                            (ref _, scope) => scope.Get(first) + scope.Get(rest),
                            parametersRead: [first, rest])))));
    }

    private static (
        Plan<Countdown, int> Plan,
        PlanNode<Countdown, bool> Gate,
        PlanNode<Countdown, int> Payment,
        PlanNode<Countdown, int> Read) CreateCycle(
        string edges,
        int entry,
        bool entryBinds,
        bool hasReader,
        Action onCall)
    {
        var variable = PlanNode.Parameter<int>("value");
        var gate = PlanNode.Ok<Countdown, bool>(true);
        var payment = PlanNode.Ok<Countdown, int>(1);
        var read = PlanNode.Ok<Countdown, int>((ref _, scope) => scope.Get(variable), parametersRead: [variable]);
        var members = new PlanNode<Countdown, int>[edges.Length];
        var lazy = edges.IndexOfAny(['S', 'R']);
        for (var offset = 0; offset < members.Length; offset++)
        {
            var index = (lazy - offset + members.Length) % members.Length;
            var target = (index + 1) % members.Length;
            var call = edges[index] switch
            {
                'S' => PlanNode.Call<Countdown, Countdown, int>(Descend, () => members[target]),
                'R' => PlanNode.CallRecursive<Countdown, Countdown, int>(Descend, () => members[target]),
                _ => PlanNode.Call<Countdown, Countdown, int>(Descend, members[target])
            };
            var stop = PlanNode.Ok<Countdown, bool>(static (ref input, _) => input.Remaining == 0);
            var current =
                index == members.Length - 1
                    ? hasReader
                        ? read
                        : payment
                    : PlanNode.Ok<Countdown, int>(1);
            var body = Sum(current, PlanNode.Conditional(stop, PlanNode.Ok<Countdown, int>(0), call));
            if (index == members.Length - 1)
            {
                body = PlanNode.Conditional(gate, body, PlanNode.Ok<Countdown, int>(-1));
            }

            members[index] =
                index == 0
                    ? PlanNode.Then(
                        PlanNode.Ok<Countdown, int>(static (ref input, _) => 100 + input.Remaining),
                        PlanNode.Lambda(variable, body))
                    : body;
        }

        var root = members[entry];
        if (entryBinds)
        {
            var enter = PlanNode.Call<Countdown, Countdown, int>(Enter, root);
            root = PlanNode.Then(
                PlanNode.Ok<Countdown, int>(static (ref input, _) => 900 + input.Remaining),
                PlanNode.Lambda(variable, enter));
        }

        return (new(root), gate, payment, read);

        Countdown Descend(ref Countdown input, Scope scope)
        {
            onCall();
            return new(input.Remaining - 1);
        }

        Countdown Enter(ref Countdown input, Scope scope)
        {
            onCall();
            return input;
        }
    }
}
