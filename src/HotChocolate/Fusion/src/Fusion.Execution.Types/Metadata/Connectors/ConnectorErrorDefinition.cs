using HotChocolate.Fusion.Language;

namespace HotChocolate.Fusion.Types.Metadata;

/// <summary>
/// The optional value selections for an HTTP error.
/// </summary>
public sealed record ConnectorErrorDefinition(
    ConnectorMapping<IValueSelectionNode>? Message,
    ConnectorMapping<IValueSelectionNode>? Extensions);
