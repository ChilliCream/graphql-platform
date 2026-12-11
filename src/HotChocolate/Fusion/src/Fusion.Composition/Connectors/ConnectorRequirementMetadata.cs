using System.Collections.Immutable;

namespace HotChocolate.Fusion.Connectors;

/// <summary>
/// Records the <c>@require</c> arguments that the split removed from the connected field of a
/// generated source schema, because the parent fields they read are keys of its generated lookup.
/// </summary>
internal sealed class ConnectorRequirementMetadata
{
    public ConnectorRequirementMetadata(ImmutableArray<ConnectorRequirement> requirements)
    {
        Requirements = requirements.IsDefault ? [] : requirements;
    }

    /// <summary>
    /// Gets the removed requirements in the order of the authored arguments.
    /// </summary>
    public ImmutableArray<ConnectorRequirement> Requirements { get; }
}
