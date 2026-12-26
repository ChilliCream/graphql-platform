using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

/// <summary>
/// The tree of a plan with the semantic facts about the copied expressions on its nodes and operands. It is
/// independent of a compilation snapshot.
/// </summary>
internal sealed record PlanNodeSemanticsInfo(PlanOperationInfo Plan, LinePosition PhysicalStart)
{
    public EquatableArray<string> ExternAliases { get; init; }

    /// <summary>
    /// The typed arguments that cannot be written in the generated code, wherever they lie in the plan.
    /// </summary>
    public EquatableArray<PlanNodeTypedExpressionInfo> Captures { get; init; }

    /// <summary>
    /// The variables that a copy does not take as any other, because C# or the plan has <c>dynamic</c> for them.
    /// </summary>
    public EquatableArray<DynamicVariableInfo> DynamicVariables { get; init; }

    /// <summary>
    /// The variables that no branch can read, because their type cannot be the type of a value of the plan.
    /// </summary>
    public EquatableArray<(int Declaration, string Reason, string Type)> RejectedVariables { get; init; }

    /// <summary>
    /// The code that C# never reaches, relative to the method start.
    /// </summary>
    public EquatableArray<TextSpan> UnreachedCode { get; init; }

    /// <summary>
    /// The variables that C# does not count as assigned at the start of a branch, by the start of the branch.
    /// </summary>
    public EquatableArray<(int Branch, int Declaration)> UnassignedVariables { get; init; }

    /// <summary>
    /// The first reason that the read found why the plan cannot be lowered.
    /// </summary>
    public PlanNodeSemanticRejection? Rejection { get; init; }

    /// <summary>
    /// The types that the read computed, as they are set on the nodes of the plan.
    /// </summary>
    public IReadOnlyList<ComputedPlanTypeInfo> ComputedTypes => Collect(Plan, []);

    private static List<ComputedPlanTypeInfo> Collect(PlanOperationInfo node, List<ComputedPlanTypeInfo> types)
    {
        if (node.ComputedType is { } computed)
        {
            types.Add(computed);
        }
        if (node is ForEachOperationInfo { ComputedItemType: { } item })
        {
            types.Add(item);
        }
        foreach (var child in node.FlowChildren)
        {
            Collect(child, types);
        }

        return types;
    }
}

internal readonly record struct ComputedPlanTypeInfo(string Address, string? Type, string? Rejection)
{
    public bool ForgivesNull { get; init; }

    public (TextSpan Span, string Name)? RejectionSite { get; init; }
}
