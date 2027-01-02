namespace Foam.Analyzers.Models;

/// <summary>
/// Carries semantic facts and whether they can be reused on another compilation of the same surface.
/// </summary>
internal readonly record struct PlanNodeSemanticRead(PlanNodeSemanticsInfo Semantics)
{
    public bool IsReusable { get; init; }
}
