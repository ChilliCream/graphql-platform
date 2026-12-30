using System.Collections.Immutable;
using System.Diagnostics;

namespace HotChocolate.Fusion.Execution.Nodes;

internal sealed record EventMessageResult(
    int Id,
    Activity? Activity,
    ExecutionStatus Status,
    IDisposable Scope,
    long StartTimestamp,
    long EndTimestamp,
    Exception? Exception,
    ImmutableArray<VariableValues> VariableValueSets,
    ImmutableArray<ExecutionNode> DependentsToExecute = default)
    : IDisposable
{
    /// <summary>
    /// Gets the errors of a request that the source schema rejected inside its stream, or an
    /// empty array when the event carries a result. The event then ends the stream.
    /// </summary>
    public ImmutableArray<IError> RequestErrors { get; init; } = [];

    public TimeSpan Duration => Stopwatch.GetElapsedTime(StartTimestamp, EndTimestamp);

    public void Dispose() => Scope.Dispose();
}
