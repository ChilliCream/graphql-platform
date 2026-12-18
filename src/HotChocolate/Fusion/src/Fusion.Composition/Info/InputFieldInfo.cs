using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Info;

internal sealed record InputFieldInfo(
    MutableInputFieldDefinition Field,
    MutableInputObjectTypeDefinition Type,
    MutableSchemaDefinition Schema);
