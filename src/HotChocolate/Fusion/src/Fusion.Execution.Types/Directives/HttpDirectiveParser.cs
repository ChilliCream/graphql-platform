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
        ImmutableDictionary<string, SourceSchemaInfo> sourceSchemas)
    {
        var arguments = new ConnectorDirectiveArguments(directive, location);
        return new HttpConnectorDefinition(
            sourceSchemas[arguments.GetSchemaKey()],
            arguments.GetRequirements(),
            arguments.GetRequiredString("method"),
            arguments.GetRequiredTemplate("route"),
            arguments.GetRequiredMap("selection"))
        {
            Source = arguments.GetString("source"),
            Headers = arguments.GetHeaders(),
            Body = arguments.GetMap("body"),
            QueryParams = arguments.GetTemplate("queryParams"),
            PathSegments = arguments.GetTemplate("pathSegments"),
            IsSuccess = arguments.GetString("isSuccess"),
            Errors = arguments.GetErrors(),
            BatchArgument = arguments.GetString("batchArgument"),
            BatchKey = arguments.GetMap("batchKey"),
            BatchMaxSize = arguments.GetInt32("batchMaxSize")
        };
    }
}
