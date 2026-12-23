using HotChocolate.Features;
using HotChocolate.Fusion.Execution;
using HotChocolate.Language;

namespace HotChocolate.Execution;

/// <summary>
/// Provides extension methods for <see cref="ISchemaDefinition"/> to access
/// </summary>
public static class FusionSchemaDefinitionExtensions
{
    public static FusionOptions GetOptions(this ISchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(schema);

        return schema.Features.GetRequired<FusionOptions>();
    }

    public static FusionRequestOptions GetRequestOptions(
        this ISchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(schema);

        return schema.Features.GetRequired<FusionRequestOptions>();
    }

    public static ParserOptions GetParserOptions(
        this ISchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(schema);

        return schema.Features.GetRequired<ParserOptions>();
    }
}
