using System.Collections.Immutable;
using System.Diagnostics;

namespace HotChocolate.Fusion.Execution.Nodes;

internal readonly record struct ExecutionNodeResult(
    int Id,
    Activity? Activity,
    ExecutionStatus Status,
    TimeSpan Duration,
    Exception? Exception,
    ImmutableArray<ExecutionNode> DependentsToExecute,
    ImmutableArray<IOperationPlanNode> SkippedDefinitions,
    ImmutableArray<VariableValues> VariableValueSets,
    bool HadNothingToFetch,
    (Uri? Uri, string? ContentType) TransportDetails = default);
