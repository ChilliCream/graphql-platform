using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using HotChocolate.Fusion.Language;

namespace HotChocolate.Fusion.Types.Metadata;

/// <summary>A connector declared for a generated source schema.</summary>
public abstract record ConnectorDefinition(
    SourceSchemaInfo SourceSchema,
    ImmutableArray<ConnectorRequirement> Requirements)
{
    private static readonly ConditionalWeakTable<ConnectorDefinition, AttachmentInfo> s_attachments = [];

    /// <summary>
    /// Gets the declaring type or field, or <see langword="null"/> when a unique attachment is not known.
    /// </summary>
    internal SchemaCoordinate? Attachment
        => s_attachments.TryGetValue(this, out var info) ? info.Coordinate : null;

    /// <summary>
    /// Gets whether multiple connector directives declare this generated source.
    /// </summary>
    internal bool HasAmbiguousAttachment
        => s_attachments.TryGetValue(this, out var info) && info.Coordinate is null;

    internal void SetAttachment(SchemaCoordinate? coordinate)
        => s_attachments.AddOrUpdate(this, new AttachmentInfo(coordinate));

    private sealed record AttachmentInfo(SchemaCoordinate? Coordinate);
}

/// <summary>An authored argument and the selection that supplies its value.</summary>
public sealed record ConnectorRequirement(string Argument, ConnectorMapping<IValueSelectionNode> Map);

/// <summary>A mapping's source text and parsed syntax.</summary>
public sealed record ConnectorMapping<T>(string Text, T Syntax);
