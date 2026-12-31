using Foam.Testing;

namespace Foam.Tests;

public sealed class CompiledStepMatrixTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    public async Task RunAsync_Should_MatchTheWalk_When_CanceledAtEachStep(int step, bool during)
    {
        // arrange
        using var original = new StepMatrixProbe(step, during);
        using var walked = new StepMatrixProbe(step, during);
        var runs = new Queue<StepMatrixProbe>([original, walked]);

        // act
        var report = await PlanParity.CompareAsync(GeneratedStepMatrix.Plan, () => runs.Dequeue().Observation());

        // assert
        Assert.True(report.HasCompiledRoot);
        report.EnsureEquivalent();
        Assert.All(new[] { original, walked }, run =>
        {
            Assert.Equal(TaskStatus.Canceled, run.Task!.Status);
            var expected = Enumerable.Range(0, step + (during ? 1 : 0))
                .SelectMany(i => new[] { $"build {i}", $"call {i}" });
            Assert.Equal(during ? expected.Append($"cancel {step}") : expected, run.Events);
        });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task RunAsync_Should_MatchTheOriginal_When_EachLeafIsReplacedWithAnEquivalent(int step)
    {
        // arrange
        var plan = GeneratedStepMatrix.Plan;
        var rewritten = step switch
        {
            0 => plan.ReplaceAsync<MatrixSteps.MatrixHead, SyncEquivalent, int>(x => new(() => x.Probe.Call(0, 0))),
            1 => plan.Replace(
                MatrixSteps.MatrixLeft.Plan.Root,
                PlanNode.CallAsync<MatrixSteps.MatrixLeft, AsyncEquivalent, int>(
                    static (ref root, _) =>
                    {
                        var (probe, input) = root;
                        var index = probe.Build(1);
                        return new(ct => probe.CallAsync(index, input, ct));
                    })),
            2 => plan.Replace(
                MatrixSteps.MatrixRight.Plan.Root,
                PlanNode.CallAsync<MatrixSteps.MatrixRight, AsyncEquivalent, int>(
                    static (ref root, _) =>
                    {
                        var (probe, input) = root;
                        var index = probe.Build(2);
                        return new(ct => probe.CallAsync(index, input, ct));
                    })),
            _ => plan.ReplaceAsync<MatrixSteps.MatrixTail, SyncEquivalent, int>(x =>
                new(() => x.Probe.Call(3, x.Input))
            )
        };
        using var original = new StepMatrixProbe();
        using var replacement = new StepMatrixProbe();
        var runs = new Queue<StepMatrixProbe>([original, replacement]);

        // act
        var report = await PlanParity.CompareAsync(plan, rewritten, () => runs.Dequeue().Observation());

        // assert
        Assert.True(report.HasCompiledRoot);
        Assert.False(rewritten.Root.HasCompiledMethod);
        var links = new MatrixLinks();
        links.Visit(rewritten.Root);
        Assert.Equal(step != 1, links.Methods[typeof(MatrixSteps.MatrixLeft)]);
        Assert.Equal(step != 2, links.Methods[typeof(MatrixSteps.MatrixRight)]);
        report.EnsureEquivalent();
        Assert.All(new[] { original, replacement }, run =>
        {
            Assert.Equal(10, ((Task<Result<int>>)run.Task!).GetAwaiter().GetResult().Value);
            Assert.Equal(["build 0", "call 0", "build 1", "call 1", "build 2", "call 2", "build 3", "call 3"], run.Events);
        });
    }

    private sealed class MatrixLinks : PlanVisitor
    {
        public Dictionary<Type, bool> Methods { get; } = [];

        protected override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
        {
            if (typeof(TStep) == typeof(MatrixSteps.MatrixLeft)
                || typeof(TStep) == typeof(MatrixSteps.MatrixRight))
            {
                Methods.Add(typeof(TStep), node.Plan!.HasCompiledMethod);
            }
            return base.VisitCall(node);
        }
    }

    private sealed record SyncEquivalent(Func<int> Call) : IStep<int>
    {
        private static readonly Plan<SyncEquivalent, int> s_plan = new(
            PlanNode.LeafAsync<SyncEquivalent, int>(
                static (ref step, context) => new(step.Execute(context)),
                CallContract.Empty,
                [],
                isSynchronous: true));

        IPlan<int> IStep<int>.Plan => s_plan;

        private Result<int> Execute(StepContext context) => Flow.Ok(Call());
    }

    private sealed record AsyncEquivalent(Func<CancellationToken, ValueTask<int>> Call) : IStep<int>
    {
        private static readonly Plan<AsyncEquivalent, int> s_plan = new(
            PlanNode.LeafAsync<AsyncEquivalent, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private async ValueTask<Result<int>> Execute(StepContext context)
            => Flow.Ok(await Call(context.CancellationToken).ConfigureAwait(false));
    }
}

[Step]
internal sealed partial record GeneratedStepMatrix(StepMatrixProbe Probe)
{
    private IStep<int> Execute()
        => MatrixSteps
            .MatrixHead(Probe, Probe.Build(0))
            .Then(value => MatrixSteps.MatrixLeft(Probe, value))
            .Then(value => MatrixSteps.MatrixRight(Probe, value))
            .Then(value => MatrixSteps.MatrixTail(Probe, value, Probe.Build(3)));
}

internal static partial class MatrixSteps
{
    [Step]
    internal sealed partial record MatrixLeft(StepMatrixProbe Probe, int Input)
    {
        private IStep<int> Execute() => MatrixSteps.MatrixFirst(Probe, Input, Probe.Build(1));
    }

    [Step]
    internal sealed partial record MatrixRight(StepMatrixProbe Probe, int Input)
    {
        private IStep<int> Execute() => MatrixSteps.MatrixSecond(Probe, Input, Probe.Build(2));
    }

    [Step]
    internal readonly partial record struct MatrixHead(StepMatrixProbe Probe, int Index)
    {
        private int Execute() => Probe.Call(Index, 0);
    }

    [Step]
    internal readonly partial record struct MatrixFirst(StepMatrixProbe Probe, int Input, int Index)
    {
        private ValueTask<int> Execute(CancellationToken ct) => Probe.CallAsync(Index, Input, ct);
    }

    [Step]
    internal readonly partial record struct MatrixSecond(StepMatrixProbe Probe, int Input, int Index)
    {
        private ValueTask<int> Execute(CancellationToken ct) => Probe.CallAsync(Index, Input, ct);
    }

    [Step]
    internal readonly partial record struct MatrixTail(StepMatrixProbe Probe, int Input, int Index)
    {
        private int Execute() => Probe.Call(Index, Input);
    }
}

internal sealed class StepMatrixProbe(int target = -1, bool during = false) : IDisposable
{
    private readonly CancellationTokenSource _request = new();
    private TaskCompletionSource? _gate;

    public List<string> Events { get; } = [];

    public Task? Task { get; private set; }

    public PlanExecutionProbe<GeneratedStepMatrix> Observation()
    {
        if (target == 0)
        {
            _request.Cancel();
        }

        return new(new(this), StepRuntime.Default.CreateContext(cancellationToken: _request.Token))
        {
            EventSnapshot = () => Events,
            ExceptionIdentity = error => error is OperationCanceledException canceled
                && canceled.CancellationToken == _request.Token ? "request cancellation" : null,
            CompareCompletionAtReturn = true,
            TaskDriver = task =>
            {
                Task = task;
                if (during)
                {
                    Assert.False(task.IsCompleted);
                    Assert.NotNull(_gate);
                    Events.Add($"cancel {target}");
                    _request.Cancel();
                    _gate.SetResult();
                }
            }
        };
    }

    public int Build(int step)
    {
        Events.Add($"build {step}");
        return step;
    }

    public int Call(int step, int value)
    {
        Events.Add($"call {step}");
        if (!during && target == step + 1)
        {
            _request.Cancel();
        }
        return value + step + 1;
    }

    public async ValueTask<int> CallAsync(int step, int value, CancellationToken token)
    {
        var result = Call(step, value);
        if (during && step == target)
        {
            _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await _gate.Task.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        return result;
    }

    public void Dispose() => _request.Dispose();
}
