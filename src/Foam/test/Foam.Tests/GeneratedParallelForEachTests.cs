using System.Collections;
using System.Collections.Immutable;
using Foam.Testing;
using static Foam.Flow;
using static Foam.Tests.GeneratedParallelForEach.ParallelItemsExtensions;

// The parity tests run synchronous bodies on purpose, which FOAM226 reports.
#pragma warning disable FOAM226

namespace Foam.Tests.GeneratedParallelForEach;

public sealed class GeneratedParallelForEachTests
{
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(10);

    public enum Ending
    {
        Failure,
        Exception,
        OwnCancellation,
        CallerCancellation
    }

    public enum LimitSource
    {
        Input,
        LambdaVariable,
        NamedArguments
    }

    [Fact]
    public Task RunAsync_Should_CollectInSourceOrder_When_TheSourceIsAnInput()
        => CompareExecutors(
            TripleInputLines.Plan,
            async start =>
            {
                var result = await Bounded(start(new([3, 1, 2]), default));

                Assert.Equal([9, 3, 6], result.Value);
            });

    [Fact]
    public Task RunAsync_Should_CollectInSourceOrder_When_TheSourceIsAContinuationValue()
        => CompareExecutors(
            TripleOrderLines.Plan,
            async start =>
            {
                var result = await Bounded(start(new(), default));

                Assert.Equal([9, 3, 6], result.Value);
            });

    [Fact]
    public Task RunAsync_Should_CollectInSourceOrder_When_TheSourceIsAQueryVariable()
        => CompareExecutors(
            TripleQueryLines.Plan,
            async start =>
            {
                var result = await Bounded(start(new(), default));

                Assert.Equal([39, 33, 36], result.Value);
            });

    [Theory]
    [InlineData(LimitSource.Input)]
    [InlineData(LimitSource.LambdaVariable)]
    [InlineData(LimitSource.NamedArguments)]
    public Task RunAsync_Should_OverlapUpToTheLimit_When_TheLimitIsAValue(LimitSource limit)
        => limit switch
        {
            LimitSource.Input => AssertOverlapOfTwo(
                GateInputLimit.Plan,
                gates => new GateInputLimit([0, 1, 2], 2, gates)),
            LimitSource.LambdaVariable => AssertOverlapOfTwo(
                GateVariableLimit.Plan,
                gates => new GateVariableLimit([0, 1, 2], gates)),
            _ => AssertOverlapOfTwo(GateNamedArguments.Plan, gates => new GateNamedArguments([0, 1, 2], 2, gates))
        };

    [Fact]
    public Task RunAsync_Should_EvaluateTheSourceBeforeTheLimit_When_NamedArgumentsReverseThem()
        => CompareExecutors(
            TraceNamedArguments.Plan,
            async start =>
            {
                var trace = new Trace();

                var result = await Bounded(start(new([1, 2], trace), default));

                Assert.Equal([3, 6], result.Value);
                Assert.Equal(["source", "limit"], trace.Entries);
            });

    [Theory]
    [InlineData("source", new[] { "source" })]
    [InlineData("limit", new[] { "source", "limit" })]
    public Task RunAsync_Should_StopWhereTheWalkStops_When_AnOperandCancelsTheCaller(string operand, string[] expected)
        => CompareExecutors(
            TraceOperands.Plan,
            async start =>
            {
                using var caller = new CancellationTokenSource();
                var trace = new Trace
                {
                    Reading = name =>
                    {
                        if (name == operand)
                        {
                            caller.Cancel();
                        }
                    }
                };

                var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    Bounded(start(new(trace), StepRuntime.Default.CreateContext(cancellationToken: caller.Token)))
                );

                Assert.Equal(caller.Token, canceled.CancellationToken);
                Assert.Equal(expected, trace.Entries);
            });

    [Fact]
    public Task RunAsync_Should_ThrowForTheCaller_When_TheSourceCancelsAndTheLimitIsOmitted()
        => CompareExecutors(
            TraceNullSource.Plan,
            async start =>
            {
                using var caller = new CancellationTokenSource();
                var trace = new Trace { Reading = _ => caller.Cancel() };

                var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    Bounded(start(new(trace), StepRuntime.Default.CreateContext(cancellationToken: caller.Token)))
                );

                Assert.Equal(caller.Token, canceled.CancellationToken);
            });

    [Fact]
    public Task RunAsync_Should_ThrowForTheSource_When_TheSourceIsNull()
        => CompareExecutors(
            TripleNullableLines.Plan,
            async start =>
                await Assert.ThrowsAsync<ArgumentNullException>("source", () => Bounded(start(new(null), default))));

    [Theory]
    [InlineData(0)]
    [InlineData(-2)]
    public Task RunAsync_Should_ThrowBeforeReadingTheSource_When_TheLimitIsInvalid(int limit)
        => CompareExecutors(
            TripleLimitedSource.Plan,
            async start =>
            {
                var trace = new Trace();

                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
                    "maxDegreeOfParallelism",
                    () => Bounded(start(new(trace, limit), default)));

                Assert.Empty(trace.Entries);
            });

    [Fact]
    public Task RunAsync_Should_RunEveryItem_When_TheBodyReturnsUnit()
        => CompareExecutors(
            NoteLines.Plan,
            async start =>
            {
                var trace = new Trace();

                var result = await Bounded(start(new([1, 2, 3], trace), default));

                Assert.True(result.IsOk);
                Assert.Equal(["1", "2", "3"], trace.Entries);
            });

    [Fact]
    public Task RunAsync_Should_CollectUnits_When_BothTypeArgumentsAreExplicit()
        => CompareExecutors(
            CollectUnitLines.Plan,
            async start =>
            {
                var result = await Bounded(start(new([1, 2]), default));

                Assert.Equal(2, result.Value.Length);
            });

    [Fact]
    public Task RunAsync_Should_KeepBothItemBindings_When_LoopsAreNested()
        => CompareExecutors(
            TripleNestedLines.Plan,
            async start =>
            {
                var result = await Bounded(
                    start(
                        new([
                            [1, 2],
                            [3]
                        ]),
                        default));

                Assert.Equal([2, 1], result.Value.Select(static row => row.Length));
                Assert.Equal([6, 9, 18], result.Value.SelectMany(static row => row));
            });

    [Fact]
    public Task RunAsync_Should_JoinTheLoop_When_ItRunsInAWhenAllBranch()
        => CompareExecutors(
            TripleBesideOne.Plan,
            async start =>
            {
                var result = await Bounded(start(new([1, 2]), default));

                Assert.Equal(12, result.Value);
            });

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 17)]
    public async Task RunAsync_Should_SumTheTree_When_TheLoopVisitsChildren(bool hasChildren, int expected)
    {
        // arrange
        var tree = new Node(2, hasChildren ? [new(3, [new(5, [])]), new(7, [])] : []);
        var text = PriceNode.Plan.ToText();

        // act / assert
        Assert.Contains("ParallelForEach", text);
        Assert.Contains("(recursive link)", text);
        await CompareExecutors(
            PriceNode.Plan,
            async start => Assert.Equal(expected, (await Bounded(start(new(tree), default))).Value));
    }

    [Theory]
    [InlineData(Ending.Failure, 0)]
    [InlineData(Ending.Failure, 1)]
    [InlineData(Ending.Failure, 2)]
    [InlineData(Ending.Exception, 0)]
    [InlineData(Ending.Exception, 1)]
    [InlineData(Ending.Exception, 2)]
    [InlineData(Ending.OwnCancellation, 0)]
    [InlineData(Ending.OwnCancellation, 1)]
    [InlineData(Ending.OwnCancellation, 2)]
    [InlineData(Ending.CallerCancellation, 0)]
    [InlineData(Ending.CallerCancellation, 1)]
    [InlineData(Ending.CallerCancellation, 2)]
    public Task RunAsync_Should_EndAsTheWalk_When_AnItemEndsTheLoop(Ending ending, int item)
        => CompareExecutors(
            GateInputLimit.Plan,
            async start =>
            {
                // arrange
                using var caller = new CancellationTokenSource();
                var failure = new LineError();
                Exception fault =
                    ending == Ending.OwnCancellation
                        ? new OperationCanceledException()
                        : new InvalidOperationException("line");
                var gates = new LineGates(3);
                gates.Ends(item, End);

                LineError? End()
                {
                    switch (ending)
                    {
                        case Ending.Failure:
                            return failure;
                        case Ending.CallerCancellation:
                            caller.Cancel();
                            return null;
                        default:
                            throw fault;
                    }
                }

                // act: two items run, and the third starts when one of them ends
                var run = start(
                    new([0, 1, 2], 2, gates),
                    StepRuntime.Default.CreateContext(cancellationToken: caller.Token));
                Assert.Equal([0, 1], gates.Started);
                for (var earlier = 0; earlier < item; earlier++)
                {
                    gates.Release(earlier);
                    await gates.Entered(2);
                }
                gates.Release(item);

                // assert
                switch (ending)
                {
                    case Ending.Failure:
                        Assert.Same(failure, (await Bounded(run)).Error.Value);
                        break;
                    case Ending.CallerCancellation:
                        var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Bounded(run));
                        Assert.Equal(caller.Token, canceled.CancellationToken);
                        break;
                    default:
                        Assert.Same(fault, await Assert.ThrowsAnyAsync<Exception>(() => Bounded(run)));
                        break;
                }
                Assert.Equal(item == 0 ? [0, 1] : [0, 1, 2], gates.Started);
            });

    private static Task AssertOverlapOfTwo<TRoot>(Plan<TRoot, ImmutableArray<int>> plan, Func<LineGates, TRoot> create)
        where TRoot : IStep<ImmutableArray<int>>
        => CompareExecutors(
            plan,
            async start =>
            {
                var gates = new LineGates(3);

                var run = start(create(gates), default);
                Assert.Equal([0, 1], gates.Started);
                gates.Release(0);
                await gates.Entered(2);
                gates.Release(1);
                gates.Release(2);

                Assert.Equal([0, 10, 20], (await Bounded(run)).Value);
            });

    private static async Task CompareExecutors<TRoot, TResult>(
        Plan<TRoot, TResult> plan,
        Func<Func<TRoot, StepContext, Task<Result<TResult>>>, Task> verify)
        where TRoot : IStep<TResult>
    {
        Assert.True(plan.Root.HasCompiledMethod);
        var walk = plan.WithoutCompiledMethods();
        Assert.False(walk.Root.HasCompiledMethod);
        foreach (var selected in new[] { plan, walk })
        {
            await verify((root, context) => StepRuntime.Default.RunAsync(selected, root, context).AsTask());
        }
    }

    private static Task<T> Bounded<T>(Task<T> task) => task.WaitAsync(s_limit, TestContext.Current.CancellationToken);
}

public sealed class LineError;

public sealed class Trace
{
    public List<string> Entries { get; } = [];

    public Action<string>? Reading { get; init; }

    public T Read<T>(string name, T value)
    {
        Entries.Add(name);
        Reading?.Invoke(name);
        return value;
    }

    public IEnumerable<int> Items() => new LoggedItems(this);

    private sealed class LoggedItems(Trace trace) : IEnumerable<int>
    {
        public IEnumerator<int> GetEnumerator()
        {
            trace.Entries.Add("enumerator");
            return Enumerable.Range(1, 1).GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

// Holds every item until the test releases it. An item sees the loop's token and has no error unless the test says
// otherwise.
public sealed class LineGates(int count)
{
    private readonly TaskCompletionSource[] _entered = Gates(count);
    private readonly TaskCompletionSource[] _released = Gates(count);
    private readonly Func<LineError?>?[] _ends = new Func<LineError?>?[count];

    public int[] Started => [.. Enumerable.Range(0, count).Where(item => _entered[item].Task.IsCompleted)];

    public void Ends(int item, Func<LineError?> end) => _ends[item] = end;

    public Task Entered(int item)
        => _entered[item].Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

    public void Release(int item) => _released[item].TrySetResult();

    public async ValueTask<LineError?> Run(int item, CancellationToken cancellationToken)
    {
        _entered[item].SetResult();
        await _released[item].Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        return _ends[item]?.Invoke();
    }

    private static TaskCompletionSource[] Gates(int count)
        => [
            .. Enumerable
                .Range(0, count)
                .Select(static _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
        ];
}

public static partial class ParallelItems
{
    [Step]
    public readonly partial record struct TripleLine(int Line)
    {
        private int Execute() => Line * 3;
    }

    [Step]
    public readonly partial record struct GateLine(int Line, LineGates Gates)
    {
        private async ValueTask<Result<int>> Execute(CancellationToken cancellationToken)
            => await Gates.Run(Line, cancellationToken).ConfigureAwait(false) is { } error
                ? Error(error)
                : Ok(Line * 10);
    }

    [Step]
    public readonly partial record struct NoteLine(int Line, Trace Trace)
    {
        private int Execute() => Trace.Read(Line.ToString(), Line);
    }
}

public sealed record TripledOrder(List<int> Lines, int Width, int Offset);

public static partial class ParallelItems
{
    [Step]
    public readonly partial record struct ReadTripledOrder
    {
        private TripledOrder Execute() => new([3, 1, 2], 2, 10);
    }

    [Step]
    public readonly partial record struct ReadLoopWidth
    {
        private int Execute() => 2;
    }
}

[Step]
public readonly partial record struct TripleInputLines(int[] Lines)
{
    private IStep<ImmutableArray<int>> Execute() => ParallelForEach(Lines, line => TripleLine(line));
}

[Step]
public readonly partial record struct TripleNullableLines(int[]? Lines)
{
    private IStep<ImmutableArray<int>> Execute() => ParallelForEach(Lines!, line => TripleLine(line));
}

[Step]
public readonly partial record struct TripleLimitedSource(Trace Trace, int Limit)
{
    private IStep<ImmutableArray<int>> Execute() => ParallelForEach(Trace.Items(), line => TripleLine(line), Limit);
}

[Step]
public sealed partial record TraceOperands(Trace Trace)
{
    private IStep<ImmutableArray<int>> Execute()
        => ParallelForEach(Trace.Read("source", Trace.Items()), line => TripleLine(line), Trace.Read("limit", 2));
}

[Step]
public sealed partial record TraceNullSource(Trace Trace)
{
    private IStep<ImmutableArray<int>> Execute()
        => ParallelForEach(Trace.Read<IEnumerable<int>>("source", null!), line => TripleLine(line));
}

[Step]
public readonly partial record struct TripleOrderLines
{
    private IStep<ImmutableArray<int>> Execute()
        => ReadTripledOrder().Then(order => ParallelForEach(order.Lines, line => TripleLine(line)));
}

[Step]
public readonly partial record struct TripleQueryLines
{
    private IStep<ImmutableArray<int>> Execute()
        => from order in ReadTripledOrder()
           from results in ParallelForEach(order.Lines, line => TripleLine(line + order.Offset), order.Width)
           select results;
}

[Step]
public sealed partial record GateInputLimit(int[] Lines, int Limit, LineGates Gates)
{
    private IStep<ImmutableArray<int>> Execute()
        => ParallelForEach(Lines, line => GateLine(line, Gates), maxDegreeOfParallelism: Limit);
}

[Step]
public sealed partial record GateVariableLimit(int[] Lines, LineGates Gates)
{
    private IStep<ImmutableArray<int>> Execute()
        => ReadLoopWidth().Then(width => ParallelForEach(Lines, line => GateLine(line, Gates), width));
}

[Step]
public sealed partial record GateNamedArguments(int[] Lines, int Limit, LineGates Gates)
{
    private IStep<ImmutableArray<int>> Execute()
        => ParallelForEach(maxDegreeOfParallelism: Limit, body: line => GateLine(line, Gates), source: Lines);
}

[Step]
public sealed partial record TraceNamedArguments(int[] Lines, Trace Trace)
{
    private IStep<ImmutableArray<int>> Execute()
        => ParallelForEach(
            maxDegreeOfParallelism: Trace.Read("limit", 2),
            body: line => TripleLine(line),
            source: Trace.Read("source", Lines));
}

[Step]
public sealed partial record NoteLines(int[] Lines, Trace Trace)
{
    private IStep<Unit> Execute() => ParallelForEach(Lines, line => NoteLine(line, Trace).Then(_ => Ok()));
}

[Step]
public sealed partial record TripleNestedLines(int[][] Lines)
{
    private IStep<ImmutableArray<ImmutableArray<int>>> Execute()
        => ParallelForEach(Lines, row => ParallelForEach(row, line => TripleLine(line + row[0])));
}

[Step]
public readonly partial record struct CollectUnitLines(int[] Lines)
{
    private IStep<ImmutableArray<Unit>> Execute() => ParallelForEach<int, Unit>(Lines, _ => Ok());
}

[Step]
public readonly partial record struct TripleBesideOne(int[] Lines)
{
    private IStep<int> Execute()
        => WhenAll(ParallelForEach(Lines, line => TripleLine(line)), TripleLine(1))
            .Map((lines, one) => lines.Sum() + one);
}

public sealed record Node(int Cost, Node[] Children);

[Step]
public sealed partial record PriceNode(Node Node)
{
    private IStep<int> Execute()
        => Node.Children.Length == 0
            ? Ok(Node.Cost)
            : ParallelForEach(Node.Children, child => new PriceNode(child)).Map(prices => Node.Cost + prices.Sum());
}
