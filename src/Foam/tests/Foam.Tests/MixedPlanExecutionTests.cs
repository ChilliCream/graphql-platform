using Foam.Testing;
using Foam.Tests.MixedPlanScenarios;
using static Foam.Flow;

namespace Foam.Tests;

public class MixedPlanExecutionTests
{
    [Fact]
    public async Task RunAsync_Should_SkipDeferredSources_When_TheCallerCancelsDuringSuspension()
    {
        // arrange
        var probe = new MixedPlanProbe();
        using var cancellation = new CancellationTokenSource();

        // act
        var pending = TestExecutor
            .ExecuteAsync(new RightNestedMixedPlan(probe), cancellationToken: cancellation.Token)
            .AsTask();
        cancellation.Cancel();
        probe.Resume();
        var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => pending.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

        // assert
        Assert.Equal(cancellation.Token, canceled.CancellationToken);
        Assert.Equal([1, 2, 3], probe.Visits.Select(visit => visit.Stage));
    }

    [Fact]
    public async Task RunAsync_Should_PreserveCallerAmbient_When_AMixedPlanSuspends()
    {
        // arrange
        var probe = new MixedPlanProbe();
        probe.Ambient.Value = 40;
        var executable = MixedPlan.Plan;

        // act
        var pending = StepRuntime.Default.ExecuteAsync(executable, new MixedPlan(probe), default);
        var callerAmbient = probe.Ambient.Value;
        probe.Resume();
        var result = await pending;

        // assert
        Assert.Equal(15, result.Value);
        Assert.Equal((40, 40), (callerAmbient, probe.Ambient.Value));
        Assert.Equal(new[] { (1, 40), (2, 1), (3, 2), (4, 2), (5, 4) }, probe.Visits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_ReportKnownAmbientDifference_When_ALeftNestedPlanSuspends(bool linked)
    {
        // arrange
        var expected = new PlanParityDifference("Events", "[1:40, 2:1, 3:2, 4:2, 5:4]", "[1:40, 2:1, 3:2, 4:40, 5:40]");

        // act
        var report = linked
            ? await Compare(MixedAmbientCaller.Plan, static probe => new MixedAmbientCaller(probe))
            : await Compare(MixedPlan.Plan, static probe => new MixedPlan(probe));

        // assert
        Assert.True(report.HasCompiledRoot);
        if (linked)
        {
            Assert.True(MixedPlan.Plan.Root.HasCompiledMethod);
        }
        // Nitro 875: the walk restores context at interior async boundaries; the compiled method does not.
        Assert.Equal(expected, Assert.Single(report.Differences));
    }

    [Fact]
    public async Task RunAsync_Should_ReportKnownAmbientDifference_When_AMapReadsAfterSuspension()
    {
        // arrange
        var plan = MixedAmbientMap.Plan;

        // act
        var report = await Compare(plan, static probe => new MixedAmbientMap(probe));

        // assert
        Assert.True(report.HasCompiledRoot);
        Assert.Equal(new("Success value", "1", "40"), Assert.Single(report.Differences));
    }

    private static ValueTask<PlanParityReport> Compare<T>(Plan<T, int> plan, Func<MixedPlanProbe, T> create)
        where T : IStep<int>
        => PlanParity.CompareAsync(plan, () =>
        {
            var probe = new MixedPlanProbe();
            probe.Ambient.Value = 40;
            return new(create(probe), default)
            {
                EventSnapshot = () => probe.Visits.Select(visit => $"{visit.Stage}:{visit.Ambient}"),
                CallerAmbientSnapshot = () => probe.Ambient.Value,
                CompareCompletionAtReturn = true,
                TaskDriver = task =>
                {
                    Assert.False(task.IsCompleted);
                    probe.Resume();
                }
            };
        });
}
