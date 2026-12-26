using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Helpers;

/// <summary>
/// Describes the concrete error type seen at a failure or recovery site.
/// </summary>
internal static class ErrorTypeDiagnostic
{
    public static FoamDiagnosticBuilder At(
        Location location,
        string step,
        string expression,
        string? actual,
        string? expected)
    {
        var diagnostic = FoamDiagnosticBuilder
            .Create(Errors.UnknownErrorType, location)
            .Step(step)
            .What($"'{expression}' in '{step}' has no verified error type.")
            .Found($"The error type is '{actual ?? "unknown"}' and the contract expects '{expected ?? "unknown"}'.")
            .Guide($"Use a concrete error type in '{expression}'.")
            .Avoid("Do not use 'object' as the error type.");
        return diagnostic;
    }
}
