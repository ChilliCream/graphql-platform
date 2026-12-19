using HotChocolate.Fusion.Definitions;
using HotChocolate.Fusion.Logging.Contracts;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using HotChocolate.Types.Mutable.Serialization;
using HotChocolate.Utilities;

namespace HotChocolate.Fusion.ApolloConnect;

internal sealed partial class ConnectLink
{
    public static void BindUndeclaredDirectives(MutableSchemaDefinition schema, ICompositionLog log)
    {
        if (!TryRead(schema, log, out var link) || !link.IsApplied(schema))
        {
            return;
        }

        var definitions =
            new Dictionary<string, MutableDirectiveDefinition>(StringComparer.Ordinal);
        if (IsMissing("link"))
        {
            var definition = LinkMutableDirectiveDefinition.Create(schema);
            schema.DirectiveDefinitions.Remove("link");
            schema.DirectiveDefinitions.Add(definition);
            definitions.Add("link", definition);
        }

        var connectNames = link.ConnectNames.Where(IsMissing).ToArray();
        var sourceNames = link.SourceNames.Where(IsMissing).ToArray();
        var boundTypes = new HashSet<string>(StringComparer.Ordinal);
        link.BindDefinitions(schema, definitions, boundTypes, connectNames, sourceNames);
        new ConnectDirectiveBindingVisitor(schema, boundTypes).VisitSchema(schema, definitions);

        bool IsMissing(string name)
            => schema.DirectiveDefinitions.TryGetDirective(name, out var definition)
                && definition is MissingDirectiveDefinition;
    }

    private void BindDefinitions(
        MutableSchemaDefinition schema,
        Dictionary<string, MutableDirectiveDefinition> definitions,
        HashSet<string> boundTypes,
        string[] connectNames,
        string[] sourceNames)
    {
        string Name(string name) => _linkedTypeNames[name];

        if (_linkedTypeNames.Values.Any(static name => !name.IsValidGraphQLName()))
        {
            return;
        }

        var selection = Name("JSONSelection");
        var route = Name("URLTemplate");
        var pathTemplate = Name("URLPathTemplate");
        var headers = Name("HTTPHeaderMapping");
        var connector = Name("ConnectHTTP");
        var source = Name("SourceHTTP");
        var batch = Name("ConnectBatch");
        var errors = Name("ConnectorErrors");
        var sdl = new List<string>();
        AddType(selection, $"scalar {selection}");
        AddType(headers, $"input {headers} {{ name: String!, from: String, value: String }}");
        AddType(errors, $"input {errors} {{ message: {selection}, extensions: {selection} }}");
        if (IsMissingType(pathTemplate))
        {
            AddType(pathTemplate, $"scalar {pathTemplate}");
        }

        if (connectNames.Length > 0 || IsMissingType(connector))
        {
            AddType(route, $"scalar {route}");
            AddType(batch, $"input {batch} {{ maxSize: Int }}");
            AddType(connector, $$"""
                input {{connector}} {
                  GET: {{route}}, POST: {{route}}, PUT: {{route}}
                  PATCH: {{route}}, DELETE: {{route}}
                  body: {{selection}}, headers: [{{headers}}!]
                  path: {{selection}}, queryParams: {{selection}}
                }
                """);
        }

        if (IsMissingType(route))
        {
            AddType(route, $"scalar {route}");
        }

        if (IsMissingType(batch))
        {
            AddType(batch, $"input {batch} {{ maxSize: Int }}");
        }

        if (sourceNames.Length > 0 || IsMissingType(source))
        {
            AddType(source, $$"""
                input {{source}} {
                  baseURL: String!, headers: [{{headers}}!]
                  path: {{selection}}, queryParams: {{selection}}
                }
                """);
        }

        foreach (var name in connectNames)
        {
            schema.DirectiveDefinitions.Remove(name);
            sdl.Add($"""
                directive @{name}(source: String, id: String, http: {connector}, batch: {batch},
                  errors: {errors}, selection: {selection}!, entity: Boolean = false
                  isSuccess: {selection})
                  repeatable on FIELD_DEFINITION | OBJECT
                """);
        }

        foreach (var name in sourceNames)
        {
            schema.DirectiveDefinitions.Remove(name);
            sdl.Add($"""
                directive @{name}(name: String!, http: {source}!, errors: {errors}
                  isSuccess: {selection})
                  repeatable on SCHEMA
                """);
        }

        SchemaParser.Parse(schema, string.Join('\n', sdl));
        foreach (var name in connectNames.Concat(sourceNames))
        {
            definitions.Add(name, schema.DirectiveDefinitions[name]);
        }

        bool IsMissingType(string name)
            => schema.Types.TryGetType(name, out var type) && type is MissingType;

        void AddType(string name, string definition)
        {
            if (!schema.Types.TryGetType(name, out var type) || type is MissingType)
            {
                schema.Types.Remove(name);
                sdl.Add(definition);
                boundTypes.Add(name);
            }
        }
    }
}
