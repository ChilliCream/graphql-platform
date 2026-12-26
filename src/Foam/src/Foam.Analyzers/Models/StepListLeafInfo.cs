namespace Foam.Analyzers.Models;

/// <summary>
/// A leaf that needs services, with the declaration that a report names.
/// </summary>
internal readonly record struct StepListLeafInfo(string Type, LocationInfo? Location);
