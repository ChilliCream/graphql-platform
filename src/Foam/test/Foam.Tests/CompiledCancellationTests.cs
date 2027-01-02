using Foam.Testing;
using static Foam.Flow;
using static Foam.Tests.CancellationActionsExtensions;

// The items and branches are synchronous on purpose, which FOAM226 reports.
#pragma warning disable FOAM226

namespace Foam.Tests;

public sealed class CompiledCancellationTests
{
    [Theory]
    [InlineData("sync")]
    [InlineData("async")]
    public async Task Generate_Should_SkipTheNextFactory_When_ACompiledStepCancels(string kind)
    {
        // arrange
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        var probes = new[] { new CompiledCancellationProbe(first), new CompiledCancellationProbe(second) };
        var pending = new Queue<CompiledCancellationProbe>(probes);

        // act
        var report =
            kind == "sync"
                ? await PlanParity.CompareAsync(
                    SyncCancellationPlan.Plan,
                    () => CreateProbe(probe => new SyncCancellationPlan(probe)))
                : await PlanParity.CompareAsync(
                    AsyncCancellationPlan.Plan,
                    () => CreateProbe(probe => new AsyncCancellationPlan(probe)));

        // assert
        Assert.True(report.HasCompiledRoot);
        report.EnsureEquivalent();
        Assert.All(probes, probe => Assert.Equal(["cancel"], probe.Events));

        PlanExecutionProbe<TStep> CreateProbe<TStep>(Func<CompiledCancellationProbe, TStep> create)
        {
            var probe = pending.Dequeue();
            return new(create(probe), StepRuntime.Default.CreateContext(cancellationToken: probe.Token))
            {
                EventSnapshot = () => probe.Events,
                ExceptionIdentity = error =>
                    Assert.IsType<OperationCanceledException>(error, exactMatch: false).GetType().Name
            };
        }
    }

    [Theory]
    [InlineData("loop", true)]
    [InlineData("loop", false)]
    [InlineData("async-loop", true)]
    [InlineData("async-loop", false)]
    [InlineData("group", true)]
    [InlineData("group", false)]
    [InlineData("async-group", true)]
    [InlineData("async-group", false)]
    public async Task RunAsync_Should_ReportTheCancellationOfTheCaller_When_AReleaseCancelsAfterAForeignCancellation(
        string site,
        bool compiled)
    {
        // arrange
        using var caller = new CancellationTokenSource();

        // act
        var canceled = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            site switch
            {
                "loop" => Run(ForeignCancellationInLoop.Plan, new(caller)),
                "async-loop" => Run(ForeignCancellationInAsyncLoop.Plan, new(caller)),
                "group" => Run(ForeignCancellationInGroup.Plan, new(caller)),
                _ => Run(ForeignCancellationInAsyncGroup.Plan, new(caller))
            }
        );

        // assert
        Assert.Equal(caller.Token, canceled.CancellationToken);

        Task Run<TStep>(Plan<TStep, int> plan, TStep step) where TStep : IStep<int>
        {
            var selected = compiled ? plan : plan.RewriteWithoutCompiledMethods();
            var context = StepRuntime.Default.CreateContext(cancellationToken: caller.Token);
            return StepRuntime.Default.RunAsync(selected, step, context).AsTask();
        }
    }
}

internal sealed class CompiledCancellationProbe(CancellationTokenSource cancellation)
{
    public List<string> Events { get; } = [];

    public CancellationToken Token => cancellation.Token;

    public int Cancel()
    {
        Events.Add("cancel");
        cancellation.Cancel();
        return 0;
    }

    public int BuildNext()
    {
        Events.Add("next factory");
        return 1;
    }
}

[Step]
internal sealed partial record SyncCancellationPlan(CompiledCancellationProbe Probe)
{
    private IStep<int> Execute()
        => CancelSynchronously(Probe).Then(_ => CompiledValues.GeneratedCompiledValue(Probe.BuildNext()));
}

[Step]
internal sealed partial record AsyncCancellationPlan(CompiledCancellationProbe Probe)
{
    private IStep<int> Execute()
        => CancelAsynchronously(Probe).Then(_ => CompiledValues.GeneratedCompiledValue(Probe.BuildNext()));
}

internal static partial class CancellationActions
{
    [Step]
    internal sealed partial record CancelSynchronously(CompiledCancellationProbe Probe)
    {
        private int Execute() => Probe.Cancel();
    }

    [Step]
    internal sealed partial record CancelAsynchronously(CompiledCancellationProbe Probe)
    {
        private ValueTask<int> Execute() => new(Probe.Cancel());
    }
}

[Step]
internal sealed partial record ForeignCancellationInLoop(CancellationTokenSource Caller)
{
    private IStep<int> Execute()
        => ParallelForEach(new[] { 1, 2 }, _ => Using(Ok(1), _ => CancelForeign(), _ => CancelCaller(Caller)), 1)
            .Then(values => Ok(values.Length));
}

[Step]
internal sealed partial record ForeignCancellationInAsyncLoop(CancellationTokenSource Caller)
{
    private IStep<int> Execute()
        => ParallelForEach(new[] { 1, 2 }, _ => Using(Ok(1), _ => CancelForeignAsync(), _ => CancelCaller(Caller)), 1)
            .Then(values => Ok(values.Length));
}

[Step]
internal sealed partial record ForeignCancellationInGroup(CancellationTokenSource Caller)
{
    private IStep<int> Execute()
        => WhenAll(
                Using(Ok(1), _ => CancelForeign(), _ => CancelCaller(Caller)),
                CompiledValues.GeneratedCompiledValue(1))
            .Map((first, second) => first + second);
}

[Step]
internal sealed partial record ForeignCancellationInAsyncGroup(CancellationTokenSource Caller)
{
    private IStep<int> Execute()
        => WhenAll(
                Using(Ok(1), _ => CancelForeignAsync(), _ => CancelCaller(Caller)),
                CompiledValues.GeneratedCompiledValue(1))
            .Map((first, second) => first + second);
}

internal static partial class CancellationActions
{
    [Step]
    internal sealed partial record CancelForeign
    {
        private int Execute() => throw new OperationCanceledException("foreign");
    }

    [Step]
    internal sealed partial record CancelForeignAsync
    {
        private async Task<int> Execute()
        {
            await Task.Yield();
            throw new OperationCanceledException("foreign");
        }
    }

    [Step]
    internal sealed partial record CancelCaller(CancellationTokenSource Caller)
    {
        private void Execute() => Caller.Cancel();
    }
}
