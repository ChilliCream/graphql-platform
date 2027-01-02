using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Links reusable compositions in dependency order. No recursive expansion of the call graph.
/// </summary>
internal sealed partial class StepDependencyGraph
{
    // Drivers fork from the same immutable declaration. A reuse check compares the
    // fork's inputs, and a declaration's entries expire when the driver releases it.
    private readonly ConditionalWeakTable<DeclarationInfo, PlanCache> _plans = new();

    public BoundPlan Bind(
        DeclarationInfo owner,
        EquatableArray<StepContract> contracts,
        EquatableArray<string> factoryNamespaces,
        CancellationToken cancellationToken)
    {
        var entry = _plans.GetValue(owner, static _ => new PlanCache());
        if (Volatile.Read(ref entry.Binding) is { } cached
            && cached.Contracts.Equals(contracts)
            && cached.FactoryNamespaces.Equals(factoryNamespaces))
        {
            return cached.Plan;
        }
        var plan = BoundPlan.Bind(
            owner,
            new StepContractIndex(contracts, cancellationToken),
            cancellationToken);
        Volatile.Write(ref entry.Binding, new(plan, contracts, factoryNamespaces));
        return plan;
    }

    public ImmutableArray<PlanAnalysisInfo> Link(
        EquatableArray<BoundPlan> plans,
        CancellationToken cancellationToken,
        Compilation? compilation = null,
        object? semanticSurface = null)
    {
        if (plans.Count == 0)
        {
            return [];
        }
        var privateBodies = plans.Any(static plan => plan.Owner.Contract.PrivateOwnerArity is not null)
            ? new PrivatePlanBodies(compilation, cancellationToken)
            : null;
        var positions = new Dictionary<StepIdentityInfo, int>(plans.Count);
        for (var i = 0; i < plans.Count; i++)
        {
            positions[plans[i].Owner.Contract.Identity] = i;
        }

        var pending = new int[plans.Count];
        var callers = new List<int>?[plans.Count];
        var ready = new Queue<int>();
        var completed = new Dictionary<StepIdentityInfo, StepContract>(plans.Count);
        for (var i = 0; i < plans.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var plan = plans[i];
            foreach (var binding in plan.Calls)
            {
                if (!binding.Imported
                    && binding.Contract is { } target
                    && positions.TryGetValue(target.Identity, out var dependency))
                {
                    (callers[dependency] ??= []).Add(i);
                    pending[i]++;
                }
            }

            if (pending[i] == 0)
            {
                ready.Enqueue(i);
            }
        }

        var dependencies = ImmutableArray.CreateBuilder<PlanAnalysisInfo>(plans.Count);
        while (ready.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var i = ready.Dequeue();
            var result = Analyze(plans[i], completed, cancellationToken, compilation, semanticSurface, privateBodies);
            dependencies.Add(result);
            completed[result.Output.Contract.Identity] = result.Output.Contract;
            if (callers[i] is not { } dependents)
            {
                continue;
            }
            foreach (var caller in dependents)
            {
                if (--pending[caller] == 0)
                {
                    ready.Enqueue(caller);
                }
            }
        }

        if (dependencies.Count != plans.Count)
        {
            LinkRemaining(
                plans,
                positions,
                pending,
                callers,
                completed,
                dependencies,
                cancellationToken,
                compilation,
                semanticSurface,
                privateBodies);
        }
        if (privateBodies is not null)
        {
            PrivatePlanBodies.UseCallSiteAnalysis(dependencies);
        }
        return dependencies.MoveToImmutable();
    }

    private PlanAnalysisInfo Analyze(
        BoundPlan plan,
        Dictionary<StepIdentityInfo, StepContract> completed,
        CancellationToken cancellationToken,
        Compilation? compilation,
        object? semanticSurface,
        PrivatePlanBodies? privateBodies)
    {
        var isPrivateBody = plan.Owner.Contract.PrivateOwnerArity is not null;
        var itemSurface =
            semanticSurface is not null && plan.Owner.Body?.HasUnresolvedTypes == true ? semanticSurface : null;
        if (!isPrivateBody
            && privateBodies is not null
            && plan.Calls.Any(static call => call.Contract?.PrivateOwnerArity is not null))
        {
            // The transfer depends on the private body, not just on its completed contract.
            var caller = plan.WithCompletedContracts(completed);
            return new PlanAnalysis(
                caller,
                cancellationToken,
                linkedTypes: caller.BindLinkedTypes(compilation, cancellationToken),
                privateBodies: privateBodies).Analyze();
        }
        var entry = _plans.GetValue(plan.Owner, static _ => new PlanCache());
        if (Volatile.Read(ref entry.Analysis) is { } cached
            && ReferenceEquals(cached.Binding, plan)
            && ReferenceEquals((cached as AnalyzedPendingLoop)?.ItemSurface, itemSurface))
        {
            var callsMatch = true;
            for (var i = 0; i < plan.Calls.Count; i++)
            {
                var binding = plan.Calls[i];
                var contract =
                    !binding.Imported
                    && binding.Contract is { } declared
                    && completed.TryGetValue(declared.Identity, out var effective)
                        ? effective
                        : binding.Contract;
                if (contract != cached.Linked.Calls[i].Contract)
                {
                    callsMatch = false;
                    break;
                }
            }
            if (callsMatch)
            {
                if (isPrivateBody)
                {
                    privateBodies!.Add(cached.Linked, completed);
                }
                return cached.Result;
            }
        }
        var current = plan.WithCompletedContracts(completed);
        if (isPrivateBody)
        {
            privateBodies!.Add(current, completed);
        }
        // Finish the loop body before the ready queue makes its contract visible to callers.
        var result = current.Analyze(cancellationToken, itemSurface is null ? null : compilation);
        Volatile.Write(
            ref entry.Analysis,
            itemSurface is null
                ? new AnalyzedComposition(plan, current, result)
                : new AnalyzedPendingLoop(plan, current, result, itemSurface));
        return result;
    }

    private sealed class PlanCache
    {
        public BoundComposition? Binding;
        public AnalyzedComposition? Analysis;
    }

    private sealed record BoundComposition(
        BoundPlan Plan,
        EquatableArray<StepContract> Contracts,
        EquatableArray<string> FactoryNamespaces);

    private record AnalyzedComposition(BoundPlan Binding, BoundPlan Linked, PlanAnalysisInfo Result);

    private sealed record AnalyzedPendingLoop(
        BoundPlan Binding,
        BoundPlan Linked,
        PlanAnalysisInfo Result,
        object ItemSurface) : AnalyzedComposition(Binding, Linked, Result);
}
