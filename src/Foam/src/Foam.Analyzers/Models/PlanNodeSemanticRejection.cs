using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

/// <summary>
/// Why the semantic read already knows that the plan cannot be lowered, and where in the method.
/// </summary>
internal readonly record struct PlanNodeSemanticRejection(string Reason, TextSpan? Site)
{
    public string? Detail { get; init; }
}
