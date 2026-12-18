using System.Collections.Immutable;
using System.Runtime.CompilerServices;

namespace HotChocolate.Fusion.Types.Metadata;

/// <summary>
/// A connector declared for a generated source schema.
/// </summary>
public abstract record ConnectorDefinition(
    SourceSchemaInfo SourceSchema,
    ImmutableArray<ConnectorRequirement> Requirements)
{
    private static readonly ConditionalWeakTable<ConnectorDefinition, AttachmentInfo>
        s_attachments = [];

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
