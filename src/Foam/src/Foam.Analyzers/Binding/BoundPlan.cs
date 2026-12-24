using Foam.Analyzers.Analysis;
using Foam.Analyzers.Generators;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Binding;

/// <summary>
/// A declaration and its resolved call sites, in the order assigned by the plan inspector.
/// </summary>
internal record BoundPlan(DeclarationInfo Owner, EquatableArray<StepBinding> Calls)
{
    private static void BindCalls(
        PlanOperationInfo node,
        DeclarationInfo owner,
        StepContractIndex index,
        StepBinding[] calls,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (node is CallOperationInfo call)
        {
            var contract = index.Resolve(call, owner, out var ambiguous);
            calls[call.CallIndex] = new(
                contract,
                ambiguous,
                contract is not null && ReferenceEquals(contract, call.Imported))
            {
                Location = call.Location,
                Candidates = ambiguous ? index.GetAmbiguousFactories(call, owner) : default
            };
            if (contract is not null)
            {
                for (var i = 0; i < call.Arguments.Count; i++)
                {
                    var input = call.Arguments[i];
                    if (contract.FindInput(input, i) is { IsChild: true }
                        && input.Computation is { } child)
                    {
                        BindCalls(child, owner, index, calls, cancellationToken);
                    }
                }
            }
        }
        foreach (var child in node.Children)
        {
            BindCalls(child, owner, index, calls, cancellationToken);
        }
    }

    // A composition can add guarantees and errors to its declared signature.
    // Name resolution is already complete.
    public BoundPlan WithCompletedContracts(IReadOnlyDictionary<StepIdentityInfo, StepContract> completed)
    {
        StepBinding[]? updated = null;
        for (var i = 0; i < Calls.Count; i++)
        {
            var binding = Calls[i];
            if (!binding.Imported
                && binding.Contract is { } contract
                && completed.TryGetValue(contract.Identity, out var effective))
            {
                updated ??= Calls.ToArray();
                updated[i] = binding with { Contract = effective };
            }
        }
        return updated is null ? this : this with { Calls = new(updated) };
    }

    public StepBinding GetBinding(CallOperationInfo call) => Calls[call.CallIndex];

    public PlanAnalysisInfo Analyze(CancellationToken cancellationToken, Compilation? compilation = null)
    {
        if (Owner.Body is null)
        {
            return new(new RecordGenerationInfo(Owner.Shape, Owner.Contract), default);
        }

        return new PlanAnalysis(
            this,
            cancellationToken,
            items: BindForEachItems(compilation, cancellationToken)).Analyze();
    }

    public ForEachSourceBinding? BindForEachItems(Compilation? compilation, CancellationToken cancellationToken)
    {
        compilation ??= (this as RootWithPendingLoop)?.Context.Compilation;
        return compilation is not null && Owner.Body is { HasUnresolvedForEach: true, Authored: { } authored }
            ? ForEachSourceBinding.Create(compilation, authored, cancellationToken)
            : null;
    }

    // Only the incremental root input holds the compilation; linked bindings remain symbol-free.
    private sealed record RootWithPendingLoop(
        DeclarationInfo Owner,
        EquatableArray<StepBinding> Calls,
        ForEachAnalysisContext Context) : BoundPlan(Owner, Calls);

    public static BoundPlan Bind(
        DeclarationInfo owner,
        StepContractIndex index,
        CancellationToken cancellationToken,
        ForEachAnalysisContext? pendingLoop = null)
    {
        EquatableArray<StepBinding> bindings = default;
        if (owner.Body is { CallCount: > 0 } body)
        {
            var calls = new StepBinding[body.CallCount];
            BindCalls(body.Root, owner, index, calls, cancellationToken);
            bindings = new(calls);
        }
        return pendingLoop is null
            ? new BoundPlan(owner, bindings)
            : new RootWithPendingLoop(owner, bindings, pendingLoop);
    }
}
