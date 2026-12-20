using HotChocolate.Fusion.ApolloFederation;
using HotChocolate.Fusion.Definitions;
using HotChocolate.Fusion.Logging.Contracts;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using HotChocolate.Types.Mutable.Serialization;
using HotChocolate.Utilities;
using DirectiveLocation = HotChocolate.Types.DirectiveLocation;

namespace HotChocolate.Fusion.ApolloConnect;

internal sealed partial class ConnectLink
{
    public static void BindUndeclaredDirectives(
        MutableSchemaDefinition schema,
        SourceSchemaText sourceSchemaText,
        ICompositionLog log)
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
        BindCustomRequires(schema, sourceSchemaText);
        BindUndeclaredRequires(schema);

        bool IsMissing(string name)
            => schema.DirectiveDefinitions.TryGetDirective(name, out var definition)
                && definition is MissingDirectiveDefinition;
    }

    /// <summary>
    /// Resolves the one name under which the first federation <c>@link</c> of the schema makes
    /// <c>@requires</c> available, as Apollo's <c>directive_name_in_schema</c> does: the imported
    /// name when the link imports it, otherwise the namespaced name. A schema without a
    /// federation link uses the default name.
    /// </summary>
    /// <param name="schema">
    /// The schema whose <c>@link</c> directives are read.
    /// </param>
    /// <returns>
    /// The name of <c>@requires</c> in the schema, without <c>@</c>.
    /// </returns>
    public static string ResolveRequiresName(MutableSchemaDefinition schema)
    {
        const string requires = "@" + FederationDirectiveNames.Requires;

        foreach (var link in schema.Directives[FederationDirectiveNames.Link])
        {
            if (!link.Arguments.TryGetValue("url", out var url)
                || url is not StringValueNode { Value: var urlText }
                || !urlText.Contains(
                    FederationSchemaAnalyzer.FederationUrlPrefix,
                    StringComparison.Ordinal))
            {
                continue;
            }

            if (link.Arguments.TryGetValue("import", out var imports)
                && imports is ListValueNode importList)
            {
                foreach (var import in importList.Items)
                {
                    if (import is StringValueNode { Value: requires })
                    {
                        return FederationDirectiveNames.Requires;
                    }

                    if (import is ObjectValueNode importObject
                        && GetImportField(importObject, "name") == requires)
                    {
                        return (GetImportField(importObject, "as") ?? requires).TrimStart('@');
                    }
                }
            }

            var ns = link.Arguments.TryGetValue("as", out var alias)
                && alias is StringValueNode { Value.Length: > 0 } aliasText
                    ? aliasText.Value
                    : "federation";
            return $"{ns}__{FederationDirectiveNames.Requires}";
        }

        return FederationDirectiveNames.Requires;
    }

    /// <summary>
    /// Finds the <c>@requires</c> an author declares as a custom directive next to a federation
    /// <c>@link</c> that gives the federation <c>@requires</c> another name.
    /// </summary>
    /// <param name="schema">
    /// The schema whose directive definitions are read.
    /// </param>
    /// <param name="requiresName">
    /// The name of the federation <c>@requires</c> in the schema, without <c>@</c>.
    /// </param>
    /// <returns>
    /// The declared definition, or <c>null</c> when the schema declares no custom <c>@requires</c>.
    /// </returns>
    public static MutableDirectiveDefinition? FindCustomRequires(
        MutableSchemaDefinition schema,
        string requiresName)
        => requiresName != FederationDirectiveNames.Requires
            && schema.DirectiveDefinitions.TryGetDirective(
                FederationDirectiveNames.Requires,
                out var definition)
            && definition is not (MissingDirectiveDefinition or RequiresMutableDirectiveDefinition)
                ? definition
                : null;

    private static string? GetImportField(ObjectValueNode import, string name)
        => import.Fields.FirstOrDefault(field => field.Name.Value == name)?.Value
            is StringValueNode { Value: var value }
                ? value
                : null;

    // Apollo treats a @requires the author declares next to a federation link that renames the
    // federation one as a custom directive. The parser skips the declaration and keeps its
    // federation definition, so the applications are bound to a definition of their own.
    private static void BindCustomRequires(
        MutableSchemaDefinition schema,
        SourceSchemaText sourceSchemaText)
    {
        const string name = FederationDirectiveNames.Requires;
        if (ResolveRequiresName(schema) == name
            || !schema.DirectiveDefinitions.TryGetDirective(name, out var federation)
            || federation is not RequiresMutableDirectiveDefinition
            || !(DeclaresRequires(sourceSchemaText.SourceText)
                || (sourceSchemaText.ExtensionsSourceText is { } extensions
                    && DeclaresRequires(extensions))))
        {
            return;
        }

        var definition = new MutableDirectiveDefinition(name) { Locations = federation.Locations };
        foreach (var argument in federation.Arguments)
        {
            definition.Arguments.Add(new MutableInputFieldDefinition(argument.Name, argument.Type));
        }

        schema.DirectiveDefinitions.Remove(name);
        schema.DirectiveDefinitions.Add(definition);

        foreach (var type in schema.Types.OfType<MutableComplexTypeDefinition>())
        {
            foreach (var field in type.Fields)
            {
                BindRequires(field.Directives, name, definition);
            }
        }

        static bool DeclaresRequires(string sourceText)
            => Utf8GraphQLParser.Parse(sourceText).Definitions.Any(
                static d => d is DirectiveDefinitionNode { Name.Value: name });
    }

    // Apollo drops @requires from a connector schema under the name the federation link gives
    // it. Binding a renamed or namespaced spelling keeps it from failing validation before the
    // preprocessor removes it.
    private static void BindUndeclaredRequires(MutableSchemaDefinition schema)
    {
        var name = ResolveRequiresName(schema);
        if (!schema.DirectiveDefinitions.TryGetDirective(name, out var missing)
            || missing is not MissingDirectiveDefinition)
        {
            return;
        }

        var stringType = schema.Types.TryGetType<MutableScalarTypeDefinition>(
            SpecScalarNames.String.Name,
            out var existing)
            ? existing
            : BuiltIns.String.Create();
        var definition = new MutableDirectiveDefinition(name)
        {
            Arguments =
            {
                new MutableInputFieldDefinition(
                    WellKnownArgumentNames.Fields,
                    new NonNullType(stringType))
            },
            Locations = DirectiveLocation.FieldDefinition
        };

        schema.DirectiveDefinitions.Remove(name);
        schema.DirectiveDefinitions.Add(definition);

        foreach (var type in schema.Types.OfType<MutableComplexTypeDefinition>())
        {
            foreach (var field in type.Fields)
            {
                BindRequires(field.Directives, name, definition);
            }
        }
    }

    private static void BindRequires(
        DirectiveCollection directives,
        string name,
        MutableDirectiveDefinition definition)
    {
        for (var i = 0; i < directives.Count; i++)
        {
            var directive = directives[i];
            if (directive.Name == name)
            {
                directives[i] = new Directive(definition, directive.Arguments);
            }
        }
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
