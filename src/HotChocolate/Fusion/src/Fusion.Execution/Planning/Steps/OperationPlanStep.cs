using System.Buffers;
using System.Collections.Immutable;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Types.Metadata;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Planning;

public record OperationPlanStep : PlanStep
{
    private const int StackAllocWordLimit = 32;
    private const int StackAllocDependentLimit = 32;

    public required OperationDefinitionNode Definition { get; init; }

    public required ITypeDefinition Type { get; init; }

    public required uint RootSelectionSetId { get; init; }

    public required ImmutableHashSet<uint> SelectionSets { get; init; }

    public required string? SchemaName { get; init; }

    public ExecutionNodeCondition[] Conditions { get; init; } = [];

    public ExecutionNodeCondition[][] ConditionAlternatives { get; init; } = [];

    public ImmutableHashSet<int> Dependents { get; init; } = [];

    public ImmutableHashSet<ParentStepRef> ParentDependencies { get; init; } = [];

    public ImmutableDictionary<string, OperationRequirement> Requirements { get; init; }
#if NET10_0_OR_GREATER
        = [];
#else
        = ImmutableDictionary<string, OperationRequirement>.Empty;
#endif

    public required SelectionPath Target { get; init; }

    public required SelectionPath Source { get; init; }

    public Lookup? Lookup { get; init; }

    internal SelectionSetNode? UnresolvedLookupKey { get; init; }

    internal EventStreamPlan? EventStreamPlan { get; init; }

    public bool DependsOn(OperationPlanStep otherStep, ImmutableList<PlanStep> allSteps)
    {
        if (otherStep.Dependents.Contains(Id))
        {
            return true;
        }

        if (otherStep.Dependents.IsEmpty)
        {
            return false;
        }

        var wordCount = (Math.Max(allSteps.Count, otherStep.Id) >> 6) + 1;
        ulong[]? rented = null;
        var visited = wordCount <= StackAllocWordLimit
            ? stackalloc ulong[wordCount]
            : (rented = ArrayPool<ulong>.Shared.Rent(wordCount)).AsSpan(0, wordCount);
        visited.Clear();

        try
        {
            return DependsOnIterative(otherStep, Id, allSteps, visited);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<ulong>.Shared.Return(rented);
            }
        }
    }

    private static bool DependsOnIterative(
        OperationPlanStep otherStep,
        int targetId,
        ImmutableList<PlanStep> allSteps,
        Span<ulong> visited)
    {
        Span<int> dependentStack = stackalloc int[StackAllocDependentLimit];
        int[]? rented = null;
        var dependentCount = 0;
        var currentStep = otherStep;

        try
        {
            while (true)
            {
                var word = currentStep.Id >> 6;
                var bit = 1UL << (currentStep.Id & 63);

                if ((visited[word] & bit) == 0)
                {
                    visited[word] |= bit;

                    if (currentStep.Dependents.Contains(targetId))
                    {
                        return true;
                    }

                    foreach (var dependentId in currentStep.Dependents)
                    {
                        if (dependentCount == dependentStack.Length)
                        {
                            var expandedStack = ArrayPool<int>.Shared.Rent(dependentStack.Length * 2);
                            dependentStack[..dependentCount].CopyTo(expandedStack);

                            if (rented is not null)
                            {
                                ArrayPool<int>.Shared.Return(rented);
                            }

                            rented = expandedStack;
                            dependentStack = expandedStack;
                        }

                        dependentStack[dependentCount++] = dependentId;
                    }
                }

                OperationPlanStep? dependentStep = null;
                while (dependentCount > 0 && dependentStep is null)
                {
                    var dependentId = dependentStack[--dependentCount];
                    dependentStep = allSteps.ById(dependentId) as OperationPlanStep;
                }

                if (dependentStep is null)
                {
                    return false;
                }

                currentStep = dependentStep;
            }
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<int>.Shared.Return(rented);
            }
        }
    }
}
