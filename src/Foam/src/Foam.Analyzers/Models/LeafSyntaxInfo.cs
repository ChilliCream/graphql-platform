using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record LeafSyntaxInfo(
    EquatableArray<string> Errors,
    EquatableArray<ErrorTypeInfo> ErrorTypes,
    bool CanFail,
    bool HasRejectedOutcome) : SyntaxInfo
{
    /// <summary>
    /// Gets the first error that mentions a type parameter, and where it was returned.
    /// </summary>
    public (string Type, string? Helper, LocationInfo Location)? OpenError { get; init; }
}
