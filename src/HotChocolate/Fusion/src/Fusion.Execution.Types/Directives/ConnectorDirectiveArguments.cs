using System.Collections.Immutable;
using FieldSelectionMapParser = HotChocolate.Fusion.Language.FieldSelectionMapParser;
using FieldSelectionMapSyntaxException = HotChocolate.Fusion.Language.FieldSelectionMapSyntaxException;
using IValueSelectionNode = HotChocolate.Fusion.Language.IValueSelectionNode;
using MappingTemplateNode = HotChocolate.Fusion.Language.MappingTemplateNode;
using MappingTemplateParser = HotChocolate.Fusion.Language.MappingTemplateParser;
using HotChocolate.Fusion.Types.Metadata;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Types.Directives;

internal readonly struct ConnectorDirectiveArguments(DirectiveNode directive, string location)
{
    public string GetRequiredString(string name)
        => GetString(name)
            ?? throw ThrowHelper.ConnectorDirectiveArgumentRequired(
                directive.Name.Value, location, name);

    public string? GetString(string name)
        => (GetValue(name) as StringValueNode)?.Value;

    public string GetSchemaKey()
        => (GetValue("schema") as EnumValueNode)?.Value
            ?? throw ThrowHelper.ConnectorDirectiveArgumentRequired(
                directive.Name.Value, location, "schema");

    public ConnectorDirectiveArguments GetSchemaMetadata(Dictionary<string, DirectiveNode> schemaMetadata)
    {
        var key = GetSchemaKey();
        var metadataLocation = $"{FusionBuiltIns.Schema}.{key}";
        if (!schemaMetadata.TryGetValue(key, out var metadata))
        {
            throw ThrowHelper.ConnectorDirectiveArgumentRequired(
                FusionBuiltIns.SchemaMetadata, metadataLocation, "origin");
        }

        return new ConnectorDirectiveArguments(metadata, metadataLocation);
    }

    public int? GetInt32(string name)
        => (GetValue(name) as IntValueNode)?.ToInt32();

    public ConnectorMapping<IValueSelectionNode> GetRequiredMap(string name)
        => Parse(name, GetRequiredString(name), ParseMap);

    public ConnectorMapping<MappingTemplateNode> GetRequiredTemplate(string name)
        => Parse(name, GetRequiredString(name), MappingTemplateParser.Parse);

    public ConnectorMapping<IValueSelectionNode>? GetMap(string name)
        => ParseOptional(name, GetString(name), ParseMap);

    public ImmutableArray<ConnectorRequirement> GetRequirements()
    {
        var requirements = ImmutableArray.CreateBuilder<ConnectorRequirement>();

        foreach (var item in GetObjects("requirements"))
        {
            var argument = GetRequiredField(item, "requirements", "argument");
            var map = Parse("requirements.map", GetRequiredField(item, "requirements", "map"), ParseMap);
            requirements.Add(new ConnectorRequirement(argument, map));
        }

        return requirements.ToImmutable();
    }

    public ImmutableArray<HttpHeaderDefinition> GetHeaders()
    {
        var headers = ImmutableArray.CreateBuilder<HttpHeaderDefinition>();

        foreach (var item in GetObjects("headers"))
        {
            headers.Add(new HttpHeaderDefinition(
                GetRequiredField(item, "headers", "name"),
                ParseOptional("headers.value", GetField(item, "value"), MappingTemplateParser.Parse),
                GetField(item, "from")));
        }

        return headers.ToImmutable();
    }

    public ConnectorErrorDefinition? GetErrors()
        => GetValue("errors") is ObjectValueNode errors
            ? new ConnectorErrorDefinition(
                ParseOptional("errors.message", GetField(errors, "message"), ParseMap),
                ParseOptional("errors.extensions", GetField(errors, "extensions"), ParseMap))
            : null;

    private IValueNode? GetValue(string name)
    {
        foreach (var argument in directive.Arguments)
        {
            if (argument.Name.Value == name)
            {
                return argument.Value;
            }
        }

        return null;
    }

    private IEnumerable<ObjectValueNode> GetObjects(string name)
        => GetValue(name) switch
        {
            ListValueNode list => list.Items.Cast<ObjectValueNode>(),
            ObjectValueNode item => [item],
            _ => []
        };

    private string GetRequiredField(ObjectValueNode item, string argument, string field)
        => GetField(item, field)
            ?? throw ThrowHelper.ConnectorDirectiveArgumentRequired(
                directive.Name.Value, location, $"{argument}.{field}");

    private static string? GetField(ObjectValueNode item, string name)
        => (item.Fields.FirstOrDefault(field => field.Name.Value == name)?.Value as StringValueNode)?.Value;

    private static IValueSelectionNode ParseMap(string text)
        => FieldSelectionMapParser.Parse(text);

    private ConnectorMapping<T>? ParseOptional<T>(string name, string? text, Func<string, T> parse)
        => text is null ? null : Parse(name, text, parse);

    private ConnectorMapping<T> Parse<T>(string name, string text, Func<string, T> parse)
    {
        try
        {
            return new ConnectorMapping<T>(text, parse(text));
        }
        catch (Exception ex) when (ex is FieldSelectionMapSyntaxException or ArgumentException)
        {
            throw ThrowHelper.ConnectorDirectiveMappingInvalid(directive, location, name, ex);
        }
    }
}
