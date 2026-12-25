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

    // Holds the definition, or the shared client conditions together with their definition.
    private readonly object? _definition;

    public required OperationDefinitionNode Definition
    {
        get => _definition as OperationDefinitionNode ?? ((SharedClientConditions)_definition!).Definition;
        init => _definition = value;
    }

    public required ITypeDefinition Type { get; init; }

    public required uint RootSelectionSetId { get; init; }

    public required ImmutableHashSet<uint> SelectionSets { get; init; }

    public required string? SchemaName { get; init; }

    public ExecutionNodeCondition[] Conditions { get; init; } = [];

    public ExecutionNodeCondition[][] ConditionAlternatives { get; init; } = [];

    public ImmutableHashSet<int> Dependents { get; init; } = [];

    public ImmutableHashSet<ParentStepRef> ParentDependencies { get; init; } = [];

    public ImmutableDictionary<string, OperationRequirement> Requirements { get; init; } = [];

    public required SelectionPath Target { get; init; }

    public required SelectionPath Source { get; init; }

    public Lookup? Lookup { get; init; }

    internal EventStreamPlan? EventStreamPlan { get; init; }

    /// <summary>
    /// The conditions that all selections of the client in this step share, or <c>null</c> when they
    /// share no more than <see cref="Conditions"/>. Setting <see cref="Definition"/> resets them.
    /// </summary>
    internal SharedClientConditions? ClientConditions
    {
        get => _definition as SharedClientConditions;
        init
        {
            if (value is not null)
            {
                _definition = value;
            }
            else if (_definition is SharedClientConditions shared)
            {
                _definition = shared.Definition;
            }
        }
    }

    /// <summary>
    /// Gets <see cref="ClientConditions"/> for a new definition of this step that adds no selection
    /// of the client, or <c>null</c> when this step has none.
    /// </summary>
    internal SharedClientConditions? GetClientConditionsFor(OperationDefinitionNode definition)
        => ClientConditions is { } shared
            ? new SharedClientConditions(definition, shared.Conditions)
            : null;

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

    /// <summary>
    /// The conditions that all selections of the client in <paramref name="Definition"/> share.
    /// </summary>
    internal sealed record SharedClientConditions(
        OperationDefinitionNode Definition,
        ExecutionNodeCondition[] Conditions);
}
