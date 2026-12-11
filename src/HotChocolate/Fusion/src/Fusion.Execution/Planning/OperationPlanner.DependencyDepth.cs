using System.Collections.Immutable;

namespace HotChocolate.Fusion.Planning;

public sealed partial class OperationPlanner
{
    private static readonly ImmutableDictionary<int, int> s_emptyStepDepths =
#if NET10_0_OR_GREATER
        [];
#else
        ImmutableDictionary<int, int>.Empty;
#endif

    internal readonly record struct PlanSearchCost(
        double PathCost,
        ImmutableDictionary<int, int> StepDepths);

    private static List<(int Provider, int Dependent)>? CreateDependencyDepthUpdates(PlanNode current)
        => current.Options.UseDependencyDepth ? [] : null;

    private static int GetNewStepDepth(
        PlanNode current,
        int stepId,
        List<(int Provider, int Dependent)>? depthUpdates)
    {
        var depth = 1;
        if (depthUpdates is not null)
        {
            foreach (var (provider, dependent) in depthUpdates)
            {
                if (dependent == stepId)
                {
                    depth = Math.Max(depth, GetOperationStepDepth(current, provider) + 1);
                }
            }
        }

        return depth;
    }

    private static void EnqueueWithDependencyDepths(
        PlanQueue queue,
        PlanNode next,
        List<(int Provider, int Dependent)>? depthUpdates,
        OperationPlanStep? provider)
    {
        if (!next.Options.UseDependencyDepth)
        {
            queue.EnqueueBranches(next);
            return;
        }

        if (provider?.Dependents.IsEmpty == false)
        {
            depthUpdates ??= [];
            foreach (var dependent in provider.Dependents)
            {
                depthUpdates.Add((provider.Id, dependent));
            }
        }

        if (depthUpdates is { Count: > 0 })
        {
            var depths = next.OperationStepDepths;
            var opsPerLevel = next.OpsPerLevel;
            var maxDepth = next.MaxDepth;
            var excessFanout = next.ExcessFanout;
            var threshold = next.Options.FanoutPenaltyThreshold;
            var pending = new Queue<int>();

            foreach (var (source, dependent) in depthUpdates)
            {
                if (!TryRaiseDepth(dependent, depths[source] + 1))
                {
                    return;
                }
            }

            while (pending.TryDequeue(out var stepId))
            {
                if (next.Steps.ById(stepId) is OperationPlanStep step)
                {
                    foreach (var dependent in step.Dependents)
                    {
                        if (!TryRaiseDepth(dependent, depths[stepId] + 1))
                        {
                            return;
                        }
                    }
                }
            }

            if (!ReferenceEquals(depths, next.OperationStepDepths))
            {
                var backlog = next.Backlog.UpdateKeyProviderDepths(depths);
                next = next with
                {
                    Backlog = backlog,
                    OperationStepDepths = depths,
                    MaxDepth = maxDepth,
                    OpsPerLevel = opsPerLevel,
                    ExcessFanout = excessFanout,
                    RemainingCost = PlannerCostEstimator.EstimateRemainingCost(
                        next.Options, maxDepth, opsPerLevel, backlog.Cost)
                };
            }

            bool TryRaiseDepth(int stepId, int depth)
            {
                if (!depths.TryGetValue(stepId, out var previousDepth) || previousDepth >= depth)
                {
                    return true;
                }

                // A dependency chain longer than the number of operations is cyclic.
                if (depth > next.OperationStepCount)
                {
                    return false;
                }

                var oldLevelCount = opsPerLevel[previousDepth];
                var newLevelCount = opsPerLevel.GetValueOrDefault(depth);
                opsPerLevel = oldLevelCount == 1
                    ? opsPerLevel.Remove(previousDepth)
                    : opsPerLevel.SetItem(previousDepth, oldLevelCount - 1);
                opsPerLevel = opsPerLevel.SetItem(depth, newLevelCount + 1);
                excessFanout += (newLevelCount >= threshold ? 1 : 0) - (oldLevelCount > threshold ? 1 : 0);
                maxDepth = Math.Max(maxDepth, depth);
                depths = depths.SetItem(stepId, depth);
                pending.Enqueue(stepId);
                return true;
            }
        }

        queue.EnqueueBranches(next);
    }
}
