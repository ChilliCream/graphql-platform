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
    public EquatableArray<(int Index, BoundPlan Plan)> PrivateConstructions { get; init; }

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
            linkedTypes: BindLinkedTypes(compilation, cancellationToken)).Analyze();
    }

    /// <summary>
    /// Whether a call can prove a fact about one of its arguments, or is a wrapper with a condition, which can take its
    /// type argument from the value of the child. The call can also be one of a method whose answer the plan tests.
    /// </summary>
    public bool ChecksValues
        => Owner.Body?.HasAnswerCalls == true
        || Calls.Any(static call =>
            call.Contract is { } contract
            && (
                contract.Inputs.Any(static input =>
                    input.Ensures.Count != 0 || input.OpenEnsures.Count != 0 || input.AnswerProofs.Count != 0
                )
                || contract.HasChild && contract.Inputs.Any(static input => input.HasConditions)));

    /// <summary>
    /// Whether the analysis of the plans reads types from the compilation. A composition also passes on what its calls
    /// prove, so a check in one plan can count in another.
    /// </summary>
    public static bool NeedLinkedTypes(IReadOnlyCollection<BoundPlan> plans)
        => plans.Any(static plan => plan.Owner.Body?.HasUnresolvedForEach == true)
        || plans.Any(static plan => plan.Owner.Body?.HasUnresolvedValues == true)
            && plans.Any(static plan =>
                plan.ChecksValues || plan.Calls.Any(static call => call.Contract is { RequiresResult.Count: > 0 })
            );

    public ForEachSourceBinding? BindLinkedTypes(Compilation? compilation, CancellationToken cancellationToken)
    {
        compilation ??= (this as RootWithPendingLoop)?.Context.Compilation;
        return compilation is not null && Owner.Body is { HasUnresolvedTypes: true, Authored: { } authored }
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
        var plan = new BoundPlan(owner, bindings)
        {
            PrivateConstructions =
                owner.PrivateConstructions.Count == 0
                    ? default
                    : new(
                        owner.PrivateConstructions.Select(instance =>
                            (instance.Index, Bind(instance.Declaration, index, cancellationToken))
                        ))
        };
        return pendingLoop is not null && NeedLinkedTypes([plan])
            ? new RootWithPendingLoop(owner, bindings, pendingLoop)
            : plan;
    }
}
