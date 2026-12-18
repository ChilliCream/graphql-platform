using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Info;

internal sealed record InputTypeInfo(
    MutableInputObjectTypeDefinition InputType,
    MutableSchemaDefinition Schema);
