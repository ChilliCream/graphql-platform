using Microsoft.CodeAnalysis;
using static Foam.Analyzers.AnalyzerResources;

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
        expression = DiagnosticSource.Quote(expression);
        var diagnostic = FoamDiagnosticBuilder
            .Create(Errors.UnknownErrorType, location)
            .Step(step)
            .What(string.Format(ErrorTypeDiagnostic_At_What, expression, step))
            .Found(
                string.Format(
                    ErrorTypeDiagnostic_At_Found,
                    actual ?? ErrorTypeDiagnostic_At_UnknownType,
                    expected ?? ErrorTypeDiagnostic_At_UnknownType))
            .Guide(string.Format(ErrorTypeDiagnostic_At_Guide, expression))
            .Avoid(ErrorTypeDiagnostic_At_Avoid);
        return diagnostic;
    }
}
