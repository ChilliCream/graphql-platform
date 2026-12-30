using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record LeafSyntaxInfo(
    EquatableArray<string> Errors,
    EquatableArray<ErrorTypeInfo> ErrorTypes,
    bool CanFail,
    bool HasRejectedOutcome) : SyntaxInfo
{
    /// <summary>
    /// Gets the first error type that mentions a type parameter of the step.
    /// </summary>
    public string? OpenErrorType { get; init; }

    public LocationInfo? UnresolvedErrorLocation { get; init; }
}
