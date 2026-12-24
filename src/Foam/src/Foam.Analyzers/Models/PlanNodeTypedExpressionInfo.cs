using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

internal readonly record struct PlanNodeTypedExpressionInfo(TextSpan Span, string Type)
{
    public TextSpan? UnwritableSpan { get; init; }

    public (string Reason, string Name)? TypeRejection { get; init; }

    public string? TypeArgumentsExample { get; init; }
}
