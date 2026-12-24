using System.Runtime.CompilerServices;
using System.Threading.Tasks.Sources;
using static Foam.Flow;

namespace Foam.Tests;

public sealed class PlanSuspensionTests
{
    private static readonly ParameterNode<int> s_first = PlanNode.Parameter<int>("first");
    private static readonly ParameterNode<int> s_second = PlanNode.Parameter<int>("second");

    private static readonly ThenNode<Probe, int, int> s_plan = PlanNode.Then(
        PlanNode.CallAsync<Probe, AwaitSignal, int>(static (ref probe, _) =>
        {
            probe.Visit(20);
            return new(probe.Source);
        }),
        PlanNode.Lambda(s_first, PlanNode.Map(
            PlanNode.CallAsync<Probe, AwaitSignal, int>(static (ref probe, _) =>
            {
                probe.Visit(30);
                return new(probe.Next);
            }),
            PlanNode.Lambda(s_second,
                PlanNode.Ok<Probe, int>(static (ref probe, scope) =>
                {
                    probe.Visits.Add(probe.Ambient.Value);
                    return scope.Get(s_first) + scope.Get(s_second) + 1;
                })))));

    [Fact]
    public async Task RunAsync_Should_PreserveAwaitingBehavior_When_BothOperationsSuspend()
    {
        // arrange
        var probe = new Probe();
        probe.Ambient.Value = 10;

        // act
        var pending = PlanNode.RunAsync(s_plan, probe);
        var sourceWasPending = !pending.IsCompleted;
        probe.Source.Complete();
        var nextWasPending = !pending.IsCompleted;
        var ambientBeforeNext = probe.Ambient.Value;
        probe.Next.Complete();
        var result = await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // assert
        Assert.True(sourceWasPending && nextWasPending);
        Assert.Equal((1, 1, 1, 1), (probe.Source.Registrations, probe.Source.Results, probe.Next.Registrations,
            probe.Next.Results));
        Assert.Equal([10, 20, 30], probe.Visits);
        Assert.Equal((10, 10, 7), (ambientBeforeNext, probe.Ambient.Value, result.Value));
    }

    [Fact]
    public async Task RunAsync_Should_ReleaseTheRoot_When_BothOperationsSuspend()
    {
        // arrange
        var (task, probeReference) = CompleteBothOperations();

        // act
        var result = await task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        // assert
        Assert.Equal(7, result.Value);
        Assert.False(probeReference.IsAlive);
        GC.KeepAlive(task);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Task<Result<int>> Task, WeakReference ProbeReference) CompleteBothOperations()
    {
        var probe = new Probe();
        var reference = new WeakReference(probe);
        var task = PlanNode.RunAsync(s_plan, probe).AsTask();
        probe.Source.Complete();
        probe.Next.Complete();
        return (task, reference);
    }

    private sealed class Probe
    {
        public Signal Source { get; } = new();

        public Signal Next { get; } = new();

        public AsyncLocal<int> Ambient { get; } = new();

        public List<int> Visits { get; } = [];

        public void Visit(int value)
        {
            Visits.Add(Ambient.Value);
            Ambient.Value = value;
        }
    }

    private sealed class AwaitSignal(Signal signal) : IStep<int>
    {
        private static readonly Plan<AwaitSignal, int> s_plan = new(
            PlanNode.LeafAsync<AwaitSignal, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private ValueTask<Result<int>> Execute(StepContext context) => signal.WaitAsync();
    }

    private sealed class Signal : IValueTaskSource<Result<int>>
    {
        private ManualResetValueTaskSourceCore<Result<int>> _source;

        public int Registrations { get; private set; }

        public int Results { get; private set; }

        public ValueTask<Result<int>> WaitAsync() => new(this, _source.Version);

        public void Complete() => _source.SetResult(Ok(3));

        public Result<int> GetResult(short token)
        {
            Results++;
            return _source.GetResult(token);
        }

        public ValueTaskSourceStatus GetStatus(short token) => _source.GetStatus(token);

        public void OnCompleted(
            Action<object?> continuation,
            object? state,
            short token,
            ValueTaskSourceOnCompletedFlags flags)
        {
            Registrations++;
            _source.OnCompleted(continuation, state, token, flags);
        }
    }
}
