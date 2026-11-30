using System.Collections.Immutable;

namespace HotChocolate.Fusion.Planning;

internal static class PlanStepListExtensions
{
    public static PlanStep? ById(this ImmutableList<PlanStep> allSteps, int id)
    {
        id--;
        if (id >= 0 && id < allSteps.Count)
        {
            return allSteps[id];
        }

        return null;
    }

    public static int NextId(this ImmutableList<PlanStep> steps)
        => steps.LastOrDefault()?.Id + 1 ?? 1;
}
