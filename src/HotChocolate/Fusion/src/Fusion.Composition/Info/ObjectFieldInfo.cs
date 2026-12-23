using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Info;

internal sealed record ObjectFieldInfo(
    MutableOutputFieldDefinition Field,
    MutableObjectTypeDefinition Type,
    MutableSchemaDefinition Schema);
