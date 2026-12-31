using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Info;

internal sealed record LookupFieldInfo(
    MutableOutputFieldDefinition LookupField,
    string? Path,
    MutableSchemaDefinition Schema);
