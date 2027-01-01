using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Analysis;

internal sealed class RecursiveAnalysisContext(
    Dictionary<StepIdentityInfo, bool> success,
    EquatableArray<BoundPlan> plans,
    Dictionary<StepIdentityInfo, int> positions,
    Dictionary<StepIdentityInfo, StepContract> completed,
    CancellationToken cancellationToken,
    Compilation? compilation,
    PrivatePlanBodies? privateBodies)
{
    private Dictionary<StepIdentityInfo, HashSet<string>?>? _successOnlyErrors;

    public bool IsMember(StepIdentityInfo step) => success.ContainsKey(step);

    public bool CanSucceed(StepIdentityInfo step) => !success.TryGetValue(step, out var canSucceed) || canSucceed;

    public HashSet<string>? GetSuccessOnlyErrors(StepContract wrapper)
    {
        if (!CanSplit(wrapper) || !wrapper.Errors.Equals(completed[wrapper.Identity].Errors))
        {
            return null;
        }

        var cache = _successOnlyErrors ??= [];
        if (cache.TryGetValue(wrapper.Identity, out var errors))
        {
            return errors;
        }

        // Wrappers outside the group have fixed contracts. Visit nested wrappers first
        // without recursing on the generator stack; their summaries are ready for the walk.
        var walk = new Stack<(StepIdentityInfo Step, int Next)>();
        cache.Add(wrapper.Identity, null);
        walk.Push((wrapper.Identity, 0));
        while (walk.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (step, next) = walk.Pop();
            var plan = plans[positions[step]];
            if (next == plan.Calls.Count)
            {
                var linked = plan.WithCompletedContracts(completed);
                var analysis = new PlanAnalysis(
                    linked,
                    cancellationToken,
                    this,
                    childCannotSucceed: true,
                    linkedTypes: linked.BindLinkedTypes(compilation, cancellationToken),
                    privateBodies: privateBodies);
                var split = analysis.AnalyzeWrapperErrors();
                var full = completed[step].Errors;
                if (split?.IsSubsetOf(full) == true)
                {
                    cache[step] = new HashSet<string>(
                        full.Where(error => !split.Contains(error)),
                        StringComparer.Ordinal);
                }
                continue;
            }

            walk.Push((step, next + 1));
            var call = plan.Calls[next];
            if (!call.Imported
                && call.Contract is { } declared
                && completed.TryGetValue(declared.Identity, out var callee)
                && CanSplit(callee)
                && !cache.ContainsKey(callee.Identity))
            {
                cache.Add(callee.Identity, null);
                walk.Push((callee.Identity, 0));
            }
        }

        return cache[wrapper.Identity];
    }

    private bool CanSplit(StepContract contract)
        => contract.HasChild
        && contract.Errors.Count != 0
        && !contract.IsPlanUnavailable
        && !contract.HasOpenErrorContract
        && !contract.HasUnknownCalleeErrors
        && !success.ContainsKey(contract.Identity)
        && positions.ContainsKey(contract.Identity)
        && completed.ContainsKey(contract.Identity);
}
