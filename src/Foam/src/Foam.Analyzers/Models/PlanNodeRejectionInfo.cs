namespace Foam.Analyzers.Models;

internal readonly record struct PlanNodeRejectionInfo(string Reason, LocationInfo? Location)
{
    public string? Detail { get; init; }
}
