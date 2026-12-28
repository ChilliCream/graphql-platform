using Foam.Analyzers.Generators;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Checks that a flat typed result can tell the value of a step from each of its errors.
/// </summary>
internal static class ValueErrorCollision
{
    public static void Validate(
        StepContract contract,
        string value,
        LocationInfo location,
        List<DiagnosticInfo> diagnostics)
    {
        // A step with a type parameter as its value keeps the plain Result<T>. Unreliable errors add no finding.
        if (contract.IsInvalid
            || contract.HasUnreliableErrors
            || contract.ResultType is { IsTypeParameter: true })
        {
            return;
        }

        if (!contract.Errors.Contains(value) && !(contract.HasOpenErrorContract && value == StepFileInfo.FailureCase))
        {
            return;
        }

        var type = value.Replace("global::", "");
        diagnostics.Add(
            FoamDiagnosticBuilder
                .Create(Errors.ValueTypeIsErrorType, location)
                .Step(contract.DisplayName)
                .What(string.Format(ValueErrorCollision_Validate_What, contract.DisplayName, type))
                .Found(ValueErrorCollision_Validate_Found)
                .Guide(ValueErrorCollision_Validate_Guide)
                .Build());
    }
}
