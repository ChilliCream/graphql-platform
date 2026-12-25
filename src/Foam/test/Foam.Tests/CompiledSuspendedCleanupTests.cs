using Foam.Testing;

namespace Foam.Tests;

public sealed class CompiledSuspendedCleanupTests
{
    [Fact]
    public async Task RunAsync_Should_SkipBodyConstruction_When_AcquisitionCancels()
    {
        // arrange
        using var compiled = new SiteProbe("ok") { CancelInAcquire = true };
        using var walked = new SiteProbe("ok") { CancelInAcquire = true };
        var runs = new Queue<SiteProbe>([compiled, walked]);

        // act
        var report = await PlanParity.CompareAsync(AsyncSitedWork.Plan, () =>
        {
            var probe = runs.Dequeue();
            return new(new AsyncSitedWork(probe, Task.CompletedTask), probe.Context)
            {
                EventSnapshot = () => probe.BodyConstructions.Select(value => $"build body:{value}").Concat(probe.Events),
                ExceptionIdentity = error => error is OperationCanceledException canceled
                    && canceled.CancellationToken == probe.Context.CancellationToken ? "request cancellation" : null
            };
        });

        // assert
        Assert.True(report.HasCompiledRoot);
        report.EnsureEquivalent();
        Assert.Empty(compiled.BodyConstructions);
        Assert.Equal(["release:7:False", "outer:7:False"], compiled.Events);
    }


    [Fact]
    public async Task RunAsync_Should_MatchTheWalk_When_CanceledDuringAUsingBody()
    {
        // arrange
        using var original = new SiteProbe("ok");
        using var walked = new SiteProbe("ok");
        var probes = new Queue<SiteProbe>([original, walked]);
        var tasks = new List<Task>();

        // act
        var report = await PlanParity.CompareAsync(AsyncSitedWork.Plan, () =>
        {
            var probe = probes.Dequeue();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return new(new AsyncSitedWork(probe, gate.Task), probe.Context)
            {
                EventSnapshot = () => probe.Events,
                ExceptionIdentity = error => error is OperationCanceledException canceled
                    && canceled.CancellationToken == probe.Context.CancellationToken ? "request cancellation" : null,
                CompareCompletionAtReturn = true,
                TaskDriver = task =>
                {
                    Assert.False(task.IsCompleted);
                    tasks.Add(task);
                    probe.Cancel();
                    gate.SetResult();
                }
            };
        });

        // assert
        Assert.True(report.HasCompiledRoot);
        report.EnsureEquivalent();
        Assert.All(tasks, task => Assert.Equal(TaskStatus.Canceled, task.Status));
        Assert.All(new[] { original, walked }, probe => Assert.Equal(["release:7:False", "outer:7:False"], probe.Events));
    }
}
