using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Info;

internal sealed record OutputFieldInfo(
    MutableOutputFieldDefinition Field,
    MutableComplexTypeDefinition Type,
    MutableSchemaDefinition Schema);
