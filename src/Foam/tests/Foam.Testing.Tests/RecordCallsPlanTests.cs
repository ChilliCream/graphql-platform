namespace Foam.Testing.Tests;

public sealed class RecordCallsPlanTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecordCalls_Should_KeepTheAdmittedSynchronousChildPlan(bool cancelInFactory)
    {
        var child = new PlannedNumber();
        using var originalCaller = new CancellationTokenSource();
        using var recordedCaller = new CancellationTokenSource();
        var original = new Plan<CallRoot, int>(
            PlanNode.CallAsync<CallRoot, PlannedNumber, int>(
                static (ref root, _) =>
                {
                    root.CancelInFactory?.Cancel();
                    return root.Child;
                },
                isSynchronous: true));
        var recorded = original.RecordCalls(out var log);

        var originalResult = await RunAsync(original, originalCaller);
        var recordedResult = await RunAsync(recorded, recordedCaller);

        Assert.Equal(42, originalResult.Value);
        Assert.Equal(originalResult.Value, recordedResult.Value);
        Assert.Equal(cancelInFactory, originalCaller.IsCancellationRequested);
        Assert.Equal(cancelInFactory, recordedCaller.IsCancellationRequested);
        Assert.True(recorded.Root.IsSynchronous);
        var call = Assert.Single(log.Calls);
        Assert.Equal(typeof(PlannedNumber), call.StepType);
        Assert.Same(child, call.Inputs);

        ValueTask<Result<int>> RunAsync(Plan<CallRoot, int> plan, CancellationTokenSource caller)
        {
            var request = new CallRoot(child, cancelInFactory ? caller : null);
            var context = StepRuntime.Default.CreateContext(cancellationToken: caller.Token);
            return StepRuntime.Default.ExecuteAsync(plan, request, context);
        }
    }

    private sealed record CallRoot(PlannedNumber Child, CancellationTokenSource? CancelInFactory) : IStep<int>
    {
        private static readonly Plan<CallRoot, int> s_plan = new(
            PlanNode.LeafAsync<CallRoot, int>(static (ref _, context) => Execute(context), CallContract.Empty, []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private static ValueTask<Result<int>> Execute(StepContext context) => throw new NotSupportedException();
    }

    private sealed class PlannedNumber : IStep<int>
    {
        private static readonly Plan<PlannedNumber, int> s_plan = new(
            PlanNode.LeafAsync<PlannedNumber, int>(
                static (ref _, _) => new(Flow.Ok(42)),
                CallContract.Empty,
                [],
                isSynchronous: true));

        public IPlan<int> Plan => s_plan;

        public ValueTask<Result<int>> RunAsync(StepContext context) => throw new NotSupportedException();
    }
}
