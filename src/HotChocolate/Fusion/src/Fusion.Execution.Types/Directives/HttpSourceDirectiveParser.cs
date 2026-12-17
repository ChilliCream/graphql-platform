using HotChocolate.Fusion.Types.Metadata;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Types.Directives;

internal static class HttpSourceDirectiveParser
{
    public static bool CanParse(DirectiveNode directive)
        => directive.Name.Value == "fusion__http_source";

    public static HttpSourceDefinition Parse(DirectiveNode directive)
    {
        var arguments = new ConnectorDirectiveArguments(directive, "schema");
        return new HttpSourceDefinition(
            arguments.GetRequiredString("schema"),
            arguments.GetRequiredString("name"),
            arguments.GetRequiredTemplate("baseUrl"))
        {
            Headers = arguments.GetHeaders(),
            PathSegments = arguments.GetTemplate("pathSegments"),
            QueryParams = arguments.GetTemplate("queryParams"),
            IsSuccess = arguments.GetString("isSuccess"),
            Errors = arguments.GetErrors()
        };
    }
}
