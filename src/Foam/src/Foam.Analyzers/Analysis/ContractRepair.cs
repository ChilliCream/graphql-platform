using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Carries lookup keys to the diagnostics output, without adding contracts to a plan's dependencies.
/// </summary>
internal abstract record ContractRepair(string Namespace, string Fact, string What, string? Found)
{
    public sealed record Condition(
        string Namespace,
        string Fact,
        ConditionMessage Message,
        ConditionCheck Check,
        Requirement Input) : ContractRepair(Namespace, Fact, Message.What, Message.Found)
    {
        public bool IsOmitted { get; init; }

        public EquatableArray<StepContract> PrivateProofSteps { get; init; }
    }

    public readonly record struct ConditionMessage(string What, string? Found);

    public readonly record struct ConditionCheck(
        string? Value,
        FlowTypeInfo Type,
        CompositionStyle Style,
        string? Continuation,
        string Local)
    {
        public bool ConvertValue { get; init; }
    }

    public sealed record Requirement(StepIdentityInfo? Declaration, string Name, FlowTypeInfo Type, string Call);

    public sealed record Scope(StepIdentityInfo Caller, string Fact, string What, string? Found, string Call)
        : ContractRepair(Caller.Namespace, Fact, What, Found);
}
