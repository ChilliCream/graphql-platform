using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Info;

internal sealed record InterfaceInfo(
    MutableInterfaceTypeDefinition InterfaceType,
    MutableSchemaDefinition Schema);
