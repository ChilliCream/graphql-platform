using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Info;

internal sealed record DirectivesProviderInfo(
    IDirectivesProvider Member,
    MutableSchemaDefinition Schema);
