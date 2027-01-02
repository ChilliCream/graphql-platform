using static Foam.Flow;

namespace Foam.Tests.LeafPlanScenarios;

[Step]
internal readonly partial record struct ReadLeafValue(int Value)
{
    private async ValueTask<Result<int>> Execute(LeafReadService service, CancellationToken cancellationToken)
        => Ok(await service.ReadAsync(Value, cancellationToken).ConfigureAwait(false));
}

[Step]
internal readonly partial record struct ReadInspectedLeaf
{
    static ReadInspectedLeaf() => LeafInitialization.InspectedCount++;

    private Result<int> Execute() => Ok(LeafInitialization.InspectedCount);
}

[Step]
internal readonly partial record struct ReadBoundLeaf
{
    static ReadBoundLeaf() => LeafInitialization.BoundCount++;

    private Result<int> Execute() => Ok(LeafInitialization.BoundCount);
}

internal static class LeafInitialization
{
    internal static int InspectedCount { get; set; }

    internal static int BoundCount { get; set; }
}

internal sealed class LeafReadService : IServiceProvider
{
    private readonly TaskCompletionSource<int> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public List<(int Value, CancellationToken CancellationToken)> Calls { get; } = [];

    public int ResolutionCount { get; private set; }

    public object? GetService(Type serviceType)
    {
        if (serviceType != typeof(LeafReadService))
        {
            return null;
        }

        ResolutionCount++;
        return this;
    }

    public async Task<int> ReadAsync(int value, CancellationToken cancellationToken)
    {
        Calls.Add((value, cancellationToken));
        return value + await _completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Complete(int value) => _completion.SetResult(value);
}
