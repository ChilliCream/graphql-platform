namespace Foam.Analyzers.Generators;

/// <summary>
/// Stores the declaration, mapped span and expression of a private plan helper.
/// </summary>
internal record PlanHelperInfo(string Declaration, string Span, string Expression)
{
    public int ExpressionOffset { get; init; }

    public string? SourceUnion { get; init; }

    public string? ErrorSelectorType { get; init; }

    public string? RethrowSpan { get; init; }

    public (string Local, string[] Spans)? RethrowSites { get; init; }

    public string? Prologue { get; init; }

    public string? NullFacts { get; init; }

    public sealed record Block(string Declaration, string Span, string Expression)
        : PlanHelperInfo(Declaration, Span, Expression);
}
