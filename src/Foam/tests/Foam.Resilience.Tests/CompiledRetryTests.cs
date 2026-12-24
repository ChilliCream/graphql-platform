using Foam.Resilience.Tests.PlanRewriting;
using Foam.Testing;
using static Foam.Flow;

namespace Foam.Resilience.Tests;

public sealed class CompiledRetryTests
{
    [Theory]
    [InlineData("inline")]
    [InlineData("suspended")]
    public async Task RunAsync_Should_MatchTheWalk_When_RetryRunsAnOpaqueChildTwice(string mode)
    {
        // arrange
        var plan = RewriteRetryOuter<int>.Plan;
        var compiled = new RetriedChild(mode);
        var walked = new RetriedChild(mode);
        var probes = new[] { compiled, walked };
        var next = 0;

        // act
        var report = await PlanParity.CompareAsync(plan, () =>
        {
            var child = probes[next++];
            return new PlanExecutionProbe<RewriteRetryOuter<int>>(new(child), default)
            {
                EventSnapshot = () => child.Events,
                CompareCompletionAtReturn = true,
                TaskDriver = task => child.Drive(task)
            };
        });

        // assert
        Assert.True(report.HasCompiledRoot);
        report.EnsureEquivalent();
        Assert.Equal(["call:1", "call:2"], compiled.Events);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task RunAsync_Should_MatchTheWalk_When_RetryIsCanceledBetweenAttempts(int index)
    {
        // arrange
        using var compiled = new CancelingChild(index);
        using var walked = new CancelingChild(index);
        var probes = new Queue<CancelingChild>([compiled, walked]);

        // act
        var report = await PlanParity.CompareAsync(RewriteRetryOuter<int>.Plan, () => probes.Dequeue().Probe());

        // assert
        Assert.True(report.HasCompiledRoot);
        report.EnsureEquivalent();
        Assert.Equal(index, compiled.Events.Count);
    }

    [Theory]
    [InlineData(true, 4)]
    [InlineData(false, 1)]
    public async Task RunAsync_Should_MatchTheWalk_When_RetryAsksTheError(bool transient, int calls)
    {
        // arrange
        using var compiled = new CancelingChild(index: -1);
        using var walked = new CancelingChild(index: -1);
        var probes = new Queue<CancelingChild>([compiled, walked]);

        // act
        var report = await PlanParity.CompareAsync(
            RewriteRetryByError.Plan,
            () =>
            {
                var child = probes.Dequeue();
                return new PlanExecutionProbe<RewriteRetryByError>(new(child, transient), default)
                {
                    EventSnapshot = () => child.Events
                };
            });

        // assert
        Assert.True(report.HasCompiledRoot);
        report.EnsureEquivalent();
        Assert.Equal(calls, compiled.Events.Count);
    }

    private sealed class CancelingChild(int index) : IStep<int>, IDisposable
    {
        private static readonly Plan<CancelingChild, int> s_plan = new(
            PlanNode.LeafAsync<CancelingChild, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        private readonly CancellationTokenSource _source = new();

        public List<string> Events { get; } = [];

        IPlan<int> IStep<int>.Plan => s_plan;

        public PlanExecutionProbe<RewriteRetryOuter<int>> Probe()
        {
            if (index == 0)
            {
                _source.Cancel();
            }
            return new(new(this), StepRuntime.Default.CreateContext(cancellationToken: _source.Token))
            {
                EventSnapshot = () => Events,
                ExceptionIdentity = static exception => exception.Message
            };
        }

        private ValueTask<Result<int>> Execute(StepContext context)
        {
            Events.Add("call");
            if (Events.Count == index)
            {
                _source.Cancel();
            }
            return new((Result<int>)Error(new RewriteRetryBusy()));
        }

        public void Dispose() => _source.Dispose();
    }

    private sealed class RetriedChild(string mode) : IStep<int>
    {
        private static readonly Plan<RetriedChild, int> s_plan = new(
            PlanNode.LeafAsync<RetriedChild, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<string> Events { get; } = [];

        IPlan<int> IStep<int>.Plan => s_plan;

        private async ValueTask<Result<int>> Execute(StepContext context)
        {
            var attempt = Events.Count + 1;
            Events.Add($"call:{attempt}");
            if (mode == "suspended")
            {
                await _gate.Task.ConfigureAwait(false);
            }
            return attempt == 1 ? Error(new RewriteRetryBusy()) : Ok(42);
        }

        public void Drive(Task task)
        {
            Assert.Equal(mode == "inline", task.IsCompleted);
            _gate.SetResult();
        }
    }
}
