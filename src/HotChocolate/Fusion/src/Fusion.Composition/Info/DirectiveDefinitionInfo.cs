using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Info;

internal sealed record DirectiveDefinitionInfo(
    MutableDirectiveDefinition DirectiveDefinition,
    MutableSchemaDefinition Schema);
