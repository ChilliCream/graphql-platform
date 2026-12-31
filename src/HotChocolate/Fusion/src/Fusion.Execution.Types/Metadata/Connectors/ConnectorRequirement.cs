using HotChocolate.Fusion.Language;

namespace HotChocolate.Fusion.Types.Metadata;

/// <summary>
/// An authored argument and the selection that supplies its value.
/// </summary>
public sealed record ConnectorRequirement(string Argument, ConnectorMapping<IValueSelectionNode> Map);
