using static Foam.Flow;

namespace Foam.Resilience.Tests;

public sealed class CleanupDisposalTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Timeout_Should_ThrowCleanupException_When_CleanupThrowsTheDeadlineCancellation(
        bool suspend,
        bool walk)
    {
        // arrange
        var duration = TimeSpan.FromSeconds(5);
        var clock = new ManualTimeProvider();
        var calls = new List<string>();
        CancellationToken deadline = default;
        OperationCanceledException? original = null;
        var disposal = new DisposalProbe
        {
            Body = context =>
            {
                deadline = context.CancellationToken;
                calls.Add("body");
                return 42;
            },
            Release = () =>
            {
                calls.Add("dispose");
                clock.Advance(duration);
                original = new OperationCanceledException(deadline);
                throw original;
            }
        };
        var step = Provide(Use(disposal, suspend, walk).Timeout(duration), (TimeProvider)clock);

        // act
        var pending = TestExecutor
            .ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken)
            .AsTask();
        var completedAtReturn = pending.IsCompleted;
        disposal.Resume();
        var error = await Assert.ThrowsAsync<CleanupException>(() => pending);

        // assert
        Assert.Equal(!suspend, completedAtReturn);
        Assert.True(deadline.IsCancellationRequested);
        Assert.True(pending.IsFaulted);
        Assert.Same(original, error.InnerException);
        Assert.Null(error.BodyException);
        Assert.Null(error.BodyFailure);
        Assert.Equal("FOAM923", error.Data["foam.code"]);
        Assert.Equal("docs/diagnostics/FOAM923.md", error.Data["foam.docs"]);
        Assert.Equal("https://chillicream.com/docs/foam/diagnostics/foam923", error.HelpLink);
        Assert.Equal(["body", "dispose"], calls);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Using_Should_KeepTheException_When_DisposalThrowsAnOrdinaryException(bool suspend, bool walk)
    {
        // arrange
        var original = new IOException("dispose");
        var disposal = new DisposalProbe { Body = _ => 42, Release = () => throw original };
        var step = Use(disposal, suspend, walk);

        // act
        var pending = TestExecutor
            .ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken)
            .AsTask();
        var completedAtReturn = pending.IsCompleted;
        disposal.Resume();
        var error = await Assert.ThrowsAsync<IOException>(() => pending);

        // assert
        Assert.Equal(!suspend, completedAtReturn);
        Assert.True(pending.IsFaulted);
        Assert.Same(original, error);
    }

    private static IStep<int> Use(DisposalProbe probe, bool suspend, bool walk)
        => suspend
            ? Select(new WithAsyncDisposal(probe), WithAsyncDisposal.Plan, walk)
            : Select(new WithSyncDisposal(probe), WithSyncDisposal.Plan, walk);

    private static IStep<int> Select<TStep>(TStep step, Plan<TStep, int> plan, bool walk) where TStep : IStep<int>
    {
        Assert.True(plan.Root.HasCompiledMethod);
        return walk ? new Walked<TStep>(step, plan.RewriteWithoutCompiledMethods()) : step;
    }

    private sealed record Walked<TStep>(TStep Step, Plan<TStep, int> Plan) : IStep<int> where TStep : IStep<int>
    {
        private static readonly Plan<Walked<TStep>, int> s_plan = new(
            PlanNode.LeafAsync<Walked<TStep>, int>(
                static (ref walked, context) => walked.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private ValueTask<Result<int>> Execute(StepContext context) => context.Runtime.RunAsync(Plan, Step, context);
    }
}

[Step]
internal sealed partial record WithSyncDisposal(DisposalProbe Probe)
{
    private IStep<int> Execute() => Using(Ok(new SyncDisposal(Probe)), _ => Steps.DisposalBody(Probe));
}

[Step]
internal sealed partial record WithAsyncDisposal(DisposalProbe Probe)
{
    private IStep<int> Execute() => Using(Ok(new AsyncDisposal(Probe)), _ => Steps.DisposalBody(Probe));
}

[Step]
internal sealed partial record DisposalBody(DisposalProbe Probe)
{
    private int Execute(StepContext context) => Probe.Body(context);
}

internal sealed class SyncDisposal(DisposalProbe probe) : IDisposable
{
    public void Dispose() => probe.Release();
}

internal sealed class AsyncDisposal(DisposalProbe probe) : IAsyncDisposable
{
    public async ValueTask DisposeAsync()
    {
        await probe.Gate.ConfigureAwait(false);
        probe.Release();
    }
}

internal sealed class DisposalProbe
{
    private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public required Func<StepContext, int> Body { get; init; }

    public required Action Release { get; init; }

    public Task Gate => _gate.Task;

    public void Resume() => _gate.SetResult();
}
