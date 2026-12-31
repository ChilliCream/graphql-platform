using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Info;

internal sealed record EnumTypeInfo(MutableEnumTypeDefinition Type, MutableSchemaDefinition Schema);
