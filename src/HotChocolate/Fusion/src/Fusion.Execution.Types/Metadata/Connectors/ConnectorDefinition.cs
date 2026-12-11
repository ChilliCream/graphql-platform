using System.Collections.Immutable;
using HotChocolate.Fusion.Language;

namespace HotChocolate.Fusion.Types.Metadata;

/// <summary>A connector declared for a generated source schema.</summary>
public abstract record ConnectorDefinition(
    SourceSchemaInfo SourceSchema,
    ImmutableArray<ConnectorRequirement> Requirements);

/// <summary>An authored argument and the selection that supplies its value.</summary>
public sealed record ConnectorRequirement(string Argument, ConnectorMapping<IValueSelectionNode> Map);

/// <summary>A mapping's source text and parsed syntax.</summary>
public sealed record ConnectorMapping<T>(string Text, T Syntax);
