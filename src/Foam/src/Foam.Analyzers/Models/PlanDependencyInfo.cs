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
    {
        var hidden =
            contract.IsReferenced && contract.PrivateConditions.Count != 0
                ? new HashSet<string>(
                    contract.PrivateConditions.Select(static condition => condition.Fact),
                    StringComparer.Ordinal)
                : null;
        return new(
            contract.Services,
            contract.HasUnknownServices || hasOpenChild,
            contract.Resources,
            contract.OptionalResources)
        {
            ProvidesResources = Visible(contract.Supplies),
            RequiresScope = Visible(contract.Requires),
            EnsuresResult = Visible(contract.Ensures),
            InputConditions = new(
                contract
                    .Inputs.Where(static input => input.Requires.Count != 0 || input.Ensures.Count != 0)
                    .Select(input => new PlanInputConditionInfo(
                        input.Name,
                        Visible(input.Requires),
                        Visible(input.Ensures)))
                    .Where(static input => input.Requires.Count != 0 || input.Ensures.Count != 0))
        };

        EquatableArray<string> Visible(EquatableArray<string> facts)
            => hidden is null ? facts : new(facts.Where(fact => !hidden.Contains(fact)));
    }
}
