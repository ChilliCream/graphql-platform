using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Info;

internal sealed record TypeInfo(ITypeDefinition Type, MutableSchemaDefinition Schema);
