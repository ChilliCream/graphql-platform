using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

/// <summary>
/// Describes a diagnostic without creating a Roslyn diagnostic during analysis.
/// </summary>
internal sealed record DiagnosticInfo(string DescriptorId, LocationInfo Location, EquatableArray<string> Arguments)
{
    public EquatableArray<LocationInfo> AdditionalLocations { get; init; }

    public Analysis.ContractRepair? Repair { get; init; }

    public DiagnosticProperties Properties { get; init; }

    public string? Resource { get; init; }

    public bool PrivateBodySite { get; init; }

    public bool SharedDeclarationSite { get; init; }

    public static DiagnosticInfo Create(string descriptorId, LocationInfo location, params string[] arguments)
        => new(descriptorId, location, new(arguments));
}
