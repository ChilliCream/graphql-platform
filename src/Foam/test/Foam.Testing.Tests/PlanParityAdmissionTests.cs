using static Foam.Flow;

namespace Foam.Testing.Tests;

public sealed class PlanParityAdmissionTests
{
    [Theory]
    [InlineData(CancelAt.BeforeFirst)]
    [InlineData(CancelAt.BeforeSecond)]
    [InlineData(CancelAt.DuringFirst)]
    [InlineData(CancelAt.DuringSecond)]
    public async Task CompareAsync_Should_MatchCancellation_When_EachLeafIsTargeted(CancelAt cancelAt)
    {
        // arrange
        var plan = CreatePlan(Admission.CheckEveryLeaf);
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        var runs = new List<Probe>();
        var tokens = new Queue<CancellationTokenSource>([first, second]);

        // act
        var report = await PlanParity.CompareAsync(plan, () =>
        {
            var probe = new Probe(tokens.Dequeue(), cancelAt);
            runs.Add(probe);
            return probe.Observation();
        });

        // assert
        var expected = cancelAt switch
        {
            CancelAt.BeforeFirst => [],
            CancelAt.BeforeSecond => new[] { "build 1", "call 1" },
            CancelAt.DuringFirst => new[] { "build 1", "call 1", "cancel 1" },
            _ => new[] { "build 1", "call 1", "build 2", "call 2", "cancel 2" }
        };
        report.EnsureEquivalent();
        Assert.All(runs, run =>
        {
            Assert.Equal(expected, run.Events);
            Assert.Equal(TaskStatus.Canceled, run.Task!.Status);
        });
    }

    [Fact]
    public async Task CompareAsync_Should_ReportTheExtraCall_When_TheMethodMissesAnAdmissionCheck()
    {
        // arrange
        var plan = CreatePlan(Admission.SkipSecondLeaf);
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        var tokens = new Queue<CancellationTokenSource>([first, second]);

        // act
        var report = await PlanParity.CompareAsync(plan, () => new Probe(tokens.Dequeue(), CancelAt.BeforeSecond).Observation());

        // assert
        Assert.Contains(new("Events", "[build 1, call 1, build 2, call 2]", "[build 1, call 1]"), report.Differences);
        Assert.Contains(new("Task status", "RanToCompletion", "Canceled"), report.Differences);
    }

    private static Plan<Probe, int> CreatePlan(Admission admission)
    {
        var first = PlanNode.CallAsync<Probe, Leaf, int>((ref probe, _) => new(probe, 1));
        var second = PlanNode.CallAsync<Probe, Leaf, int>((ref probe, _) => new(probe, 2));
        var parameter = PlanNode.Parameter<int>("first");
        return new(PlanNode.Then(first, PlanNode.Lambda(parameter, second))
            .WithCompiledAsync((ref probe, context) => Run(probe, context)));

        async ValueTask<Result<int>> Run(Probe probe, StepContext context)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            await new Leaf(probe, 1).Execute(context).ConfigureAwait(false);
            if (admission == Admission.CheckEveryLeaf)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
            }
            return await new Leaf(probe, 2).Execute(context).ConfigureAwait(false);
        }
    }

    public enum CancelAt { BeforeFirst, BeforeSecond, DuringFirst, DuringSecond }

    private enum Admission { CheckEveryLeaf, SkipSecondLeaf }

    private sealed class Probe(CancellationTokenSource source, CancelAt cancelAt) : IStep<int>
    {
        private static readonly Plan<Probe, int> s_plan = new(
            PlanNode.LeafAsync<Probe, int>(static (ref _, context) => Execute(context), CallContract.Empty, []));

        IPlan<int> IStep<int>.Plan => s_plan;

        public List<string> Events { get; } = [];

        public Task? Task { get; private set; }

        public TaskCompletionSource? Gate { get; private set; }

        private int _awaiting;

        public PlanExecutionProbe<Probe> Observation()
        {
            if (cancelAt == CancelAt.BeforeFirst)
            {
                source.Cancel();
            }

            return new(this, StepRuntime.Default.CreateContext(cancellationToken: source.Token))
            {
                EventSnapshot = () => Events,
                ExceptionIdentity = error => error is OperationCanceledException cancellation
                    && cancellation.CancellationToken == source.Token ? "request cancellation" : null,
                TaskDriver = task =>
                {
                    Task = task;
                    if (Gate is { } gate)
                    {
                        Events.Add($"cancel {_awaiting}");
                        source.Cancel();
                        gate.SetResult();
                    }
                }
            };
        }

        public async ValueTask<Result<int>> Call(int step, CancellationToken token)
        {
            Events.Add($"call {step}");
            if (step == 1 && cancelAt == CancelAt.BeforeSecond)
            {
                source.Cancel();
            }
            else if ((step, cancelAt) is (1, CancelAt.DuringFirst) or (2, CancelAt.DuringSecond))
            {
                _awaiting = step;
                Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
                await Gate.Task.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
            }
            return Ok(step);
        }

        private static ValueTask<Result<int>> Execute(StepContext context) => throw new NotSupportedException();
    }

    private sealed class Leaf : IStep<int>
    {
        private static readonly Plan<Leaf, int> s_plan = new(
            PlanNode.LeafAsync<Leaf, int>(static (ref step, context) => step.Execute(context), CallContract.Empty, []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private readonly Probe _probe;
        private readonly int _step;

        public Leaf(Probe probe, int step)
        {
            _probe = probe;
            _step = step;
            probe.Events.Add($"build {step}");
        }

        // The compiled method calls the body itself, so only its own checks admit a leaf.
        public ValueTask<Result<int>> Execute(StepContext context) => _probe.Call(_step, context.CancellationToken);
    }
}
