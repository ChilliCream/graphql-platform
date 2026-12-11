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
        ImmutableDictionary<string, SourceSchemaInfo> sourceSchemas)
    {
        var arguments = new ConnectorDirectiveArguments(directive, location);
        return new MapConnectorDefinition(
            sourceSchemas[arguments.GetSchemaKey()],
            arguments.GetRequirements(),
            arguments.GetRequiredMap("selection"));
    }
}
