using System.Collections.Immutable;
using HotChocolate.Fusion.Types.Metadata;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Types.Directives;

internal static class HttpDirectiveParser
{
    public static bool CanParse(DirectiveNode directive)
        => directive.Name.Value == "fusion__http";

    public static HttpConnectorDefinition Parse(
        DirectiveNode directive,
        string location,
        ImmutableDictionary<string, SourceSchemaInfo> sourceSchemas,
        Dictionary<string, DirectiveNode> schemaMetadata)
    {
        var arguments = new ConnectorDirectiveArguments(directive, location);
        var sourceSchema = sourceSchemas[arguments.GetSchemaKey()];
        var metadata = arguments.GetSchemaMetadata(schemaMetadata);
        return new HttpConnectorDefinition(
            sourceSchema,
            metadata.GetRequiredString("origin"),
            metadata.GetRequiredString("coordinate"),
            arguments.GetRequirements(),
            arguments.GetRequiredString("method"),
            arguments.GetRequiredTemplate("route"),
            arguments.GetRequiredMap("selection"))
        {
            Label = metadata.GetString("label"),
            Source = arguments.GetString("source"),
            Headers = arguments.GetHeaders(),
            Body = arguments.GetMap("body"),
            QueryParams = arguments.GetMap("queryParams"),
            PathSegments = arguments.GetMap("pathSegments"),
            IsSuccess = arguments.GetMap("isSuccess"),
            Errors = arguments.GetErrors(),
            BatchArgument = arguments.GetString("batchArgument"),
            BatchKey = arguments.GetMap("batchKey"),
            BatchMaxSize = arguments.GetInt32("batchMaxSize")
        };
    }
}
