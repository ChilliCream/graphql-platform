using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Info;

internal sealed record EnumValueInfo(
    MutableEnumValue EnumValue,
    MutableEnumTypeDefinition EnumType,
    MutableSchemaDefinition Schema);
