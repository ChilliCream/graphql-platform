using System.Collections.Immutable;
using HotChocolate.Fusion.Types.Metadata;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Types.Directives;

internal static class MapDirectiveParser
{
    public static bool CanParse(DirectiveNode directive)
        => directive.Name.Value == "fusion__map";

    public static MapConnectorDefinition Parse(
        DirectiveNode directive,
        string location,
        ImmutableDictionary<string, SourceSchemaInfo> sourceSchemas,
        Dictionary<string, DirectiveNode> schemaMetadata)
    {
        var arguments = new ConnectorDirectiveArguments(directive, location);
        var sourceSchema = sourceSchemas[arguments.GetSchemaKey()];
        var metadata = arguments.GetSchemaMetadata(schemaMetadata);
        return new MapConnectorDefinition(
            sourceSchema,
            metadata.GetRequiredString("origin"),
            metadata.GetRequiredString("coordinate"),
            arguments.GetRequirements(),
            arguments.GetRequiredMap("selection"))
        {
            Label = metadata.GetString("label")
        };
    }
}
