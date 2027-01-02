using System.Collections.Immutable;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Binding;

/// <summary>
/// Finds the steps of this compilation that call a step, directly or through other steps.
/// </summary>
internal sealed class StepCallers(EquatableArray<BoundPlan> dependencies, ImmutableArray<BoundPlan> uncalledWrappers)
{
    private Dictionary<StepIdentityInfo, List<StepIdentityInfo>>? _callers;

    public HashSet<StepIdentityInfo> Find(StepIdentityInfo step, CancellationToken cancellationToken)
    {
        _callers ??= ReadCallers(cancellationToken);
        var found = new HashSet<StepIdentityInfo>();
        var pending = new Stack<StepIdentityInfo>();
        pending.Push(step);
        while (pending.Count != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_callers.TryGetValue(pending.Pop(), out var callers))
            {
                continue;
            }
            foreach (var caller in callers)
            {
                if (found.Add(caller))
                {
                    pending.Push(caller);
                }
            }
        }
        return found;
    }

    private Dictionary<StepIdentityInfo, List<StepIdentityInfo>> ReadCallers(CancellationToken cancellationToken)
    {
        var result = new Dictionary<StepIdentityInfo, List<StepIdentityInfo>>();
        foreach (var plan in dependencies.Concat(uncalledWrappers))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var call in plan.Calls)
            {
                if (call is not { Imported: false, Contract: { } target })
                {
                    continue;
                }
                if (!result.TryGetValue(target.Identity, out var callers))
                {
                    result.Add(target.Identity, callers = []);
                }
                callers.Add(plan.Owner.Contract.Identity);
            }
        }
        return result;
    }
}
