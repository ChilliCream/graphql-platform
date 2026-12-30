using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record PrivateStepInfo(
    StepContract Contract,
    EquatableArray<ExecutionParameterInfo> ExecutionParameters,
    LocationInfo? Location)
{
    public static string GeneratedName(string method) => "__FoamStep_" + method;
}
