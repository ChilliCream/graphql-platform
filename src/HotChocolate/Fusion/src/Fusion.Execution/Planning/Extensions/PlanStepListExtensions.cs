using System.Collections.Immutable;

namespace HotChocolate.Fusion.Planning;

/// <summary>
/// Provides access to plan steps whose IDs are consecutive and start at one in list order.
/// </summary>
internal static class PlanStepListExtensions
{
    public static PlanStep? ById(this ImmutableList<PlanStep> allSteps, int id)
    {
        var index = GetIndex(id);
        if (index >= 0 && index < allSteps.Count)
        {
            return allSteps[index];
        }

        return null;
    }

    public static ImmutableList<PlanStep> SetById(this ImmutableList<PlanStep> steps, PlanStep step)
        => steps.SetItem(GetIndex(step.Id), step);

    public static int NextId(this ImmutableList<PlanStep> steps)
        => steps.LastOrDefault()?.Id + 1 ?? 1;

    private static int GetIndex(int stepId) => stepId - 1;
}
