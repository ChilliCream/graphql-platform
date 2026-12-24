using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Info;

internal sealed record FieldArgumentInfo(
    MutableInputFieldDefinition Argument,
    MutableOutputFieldDefinition Field,
    MutableComplexTypeDefinition Type,
    MutableSchemaDefinition Schema);
