using Foam.Analyzers.Analysis;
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
            EnsuresResult = OpenConditions.ConcreteFacts(contract.Ensures),
            InputConditions = new(
                contract
                    .Inputs.Select(static input => new PlanInputConditionInfo(
                        input.Name,
                        OpenConditions.ConcreteFacts(input.Requires),
                        OpenConditions.ConcreteFacts(input.Ensures)))
                    .Where(static input => input.Requires.Count != 0 || input.Ensures.Count != 0))
        };
}
