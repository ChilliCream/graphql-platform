using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record PlanDependencyInfo(
    EquatableArray<string> Services,
    bool HasUnknownServices,
    EquatableArray<string> RequiresResources,
    EquatableArray<string> OptionalResources)
{
    public EquatableArray<string> ProvidesResources { get; init; }

    public EquatableArray<string> RequiresScope { get; init; }

    public EquatableArray<string> EnsuresResult { get; init; }

    public EquatableArray<string> RequiresResult { get; init; }

    public EquatableArray<PlanInputConditionInfo> InputConditions { get; init; }

    public static PlanDependencyInfo From(StepContract contract, bool hasOpenChild = false)
        => new(
            contract.Services,
            contract.HasUnknownServices || hasOpenChild,
            contract.Resources,
            contract.OptionalResources)
        {
            ProvidesResources = contract.Supplies,
            RequiresScope = contract.Requires,
            EnsuresResult = contract.Ensures,
            RequiresResult = contract.RequiresResult,
            InputConditions = new(
                contract
                    .Inputs.Where(static input => input.Requires.Count != 0 || input.Ensures.Count != 0)
                    .Select(static input => new PlanInputConditionInfo(input.Name, input.Requires, input.Ensures)))
        };
}
