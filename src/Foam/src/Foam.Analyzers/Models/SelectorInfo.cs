using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

/// <summary>
/// The value a switch or an <c>is</c> pattern tests.
/// </summary>
internal sealed record SelectorInfo(TextSpan Span)
{
    /// <summary>
    /// The type that the semantic read found for the value.
    /// </summary>
    public string? Type { get; init; }
}
