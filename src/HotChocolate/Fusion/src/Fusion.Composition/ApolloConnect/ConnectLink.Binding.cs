using HotChocolate.Fusion.ApolloFederation;
using HotChocolate.Fusion.Definitions;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Logging.Contracts;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using HotChocolate.Utilities;
using DirectiveLocation = HotChocolate.Types.DirectiveLocation;

namespace HotChocolate.Fusion.ApolloConnect;

internal sealed partial class ConnectLink
{
    public static void BindUndeclaredDirectives(MutableSchemaDefinition schema, ICompositionLog log)
    {
        if (!TryRead(schema, log, out var link)
            || !link.IsApplied(schema)
            || !link.TryValidateTypeKinds(schema, log))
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

    private static string? GetImportField(ObjectValueNode import, string name)
        => import.Fields.FirstOrDefault(field => field.Name.Value == name)?.Value
            is StringValueNode { Value: var value }
                ? value
                : null;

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

    // A connect type or a spec scalar the schema declares as another kind cannot serve as the type
    // of a connect directive argument or field. Binding stops for the schema and the log carries
    // every such declaration.
    private bool TryValidateTypeKinds(MutableSchemaDefinition schema, ICompositionLog log)
    {
        var isValid = true;

        foreach (var (name, expectedKind) in s_typeKinds)
        {
            isValid &= IsDeclaredAs(_linkedTypeNames[name], expectedKind);
        }

        isValid &= IsDeclaredAs(SpecScalarNames.String.Name, TypeKind.Scalar);
        isValid &= IsDeclaredAs(SpecScalarNames.Int.Name, TypeKind.Scalar);
        isValid &= IsDeclaredAs(SpecScalarNames.Boolean.Name, TypeKind.Scalar);

        return isValid;

        bool IsDeclaredAs(string name, TypeKind expectedKind)
        {
            if (!schema.Types.TryGetType(name, out var type)
                || type is MissingType
                || type.Kind == expectedKind)
            {
                return true;
            }

            log.Write(LogEntryHelper.ConnectInvalidTypeKind(type, expectedKind, schema));
            return false;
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

        // A spec scalar that the schema lacks is declared after the connect types, the order in
        // which the schema parser adds a scalar on its first reference.
        var specScalars = new List<MutableScalarTypeDefinition>();

        if (IsUnbound(selection))
        {
            AddType(CreateScalar(selection));
        }

        if (IsUnbound(headers))
        {
            AddType(new ApolloHttpHeaderMappingMutableInputObjectTypeDefinition(
                headers,
                SpecScalar(SpecScalarNames.String.Name)));
        }

        if (IsUnbound(errors))
        {
            AddType(new ApolloConnectorErrorsMutableInputObjectTypeDefinition(
                errors,
                InputType(selection)));
        }

        if (IsMissingType(pathTemplate))
        {
            AddType(CreateScalar(pathTemplate));
        }

        if (connectNames.Length > 0 || IsMissingType(connector))
        {
            if (IsUnbound(route))
            {
                AddType(CreateScalar(route));
            }

            AddBatchType();

            if (IsUnbound(connector))
            {
                AddType(new ApolloConnectHttpMutableInputObjectTypeDefinition(
                    connector,
                    InputType(route),
                    InputType(selection),
                    InputType(headers)));
            }
        }

        if (IsMissingType(route))
        {
            AddType(CreateScalar(route));
        }

        if (IsMissingType(batch))
        {
            AddBatchType();
        }

        if ((sourceNames.Length > 0 || IsMissingType(source)) && IsUnbound(source))
        {
            AddType(new ApolloSourceHttpMutableInputObjectTypeDefinition(
                source,
                SpecScalar(SpecScalarNames.String.Name),
                InputType(headers),
                InputType(selection)));
        }

        foreach (var name in connectNames)
        {
            AddDirective(new ApolloConnectMutableDirectiveDefinition(
                name,
                SpecScalar(SpecScalarNames.String.Name),
                InputType(connector),
                InputType(batch),
                InputType(errors),
                InputType(selection),
                SpecScalar(SpecScalarNames.Boolean.Name)));
        }

        foreach (var name in sourceNames)
        {
            AddDirective(new ApolloSourceMutableDirectiveDefinition(
                name,
                SpecScalar(SpecScalarNames.String.Name),
                InputType(source),
                InputType(errors),
                InputType(selection)));
        }

        foreach (var scalar in specScalars)
        {
            schema.Types.Add(scalar);
        }

        bool IsMissingType(string name)
            => schema.Types.TryGetType(name, out var type) && type is MissingType;

        bool IsUnbound(string name)
            => !schema.Types.TryGetType(name, out var type) || type is MissingType;

        void AddBatchType()
        {
            if (IsUnbound(batch))
            {
                AddType(new ApolloConnectBatchMutableInputObjectTypeDefinition(
                    batch,
                    SpecScalar(SpecScalarNames.Int.Name)));
            }
        }

        void AddType(ITypeDefinition type)
        {
            schema.Types.Remove(type.Name);
            schema.Types.Add(type);
            boundTypes.Add(type.Name);
        }

        void AddDirective(MutableDirectiveDefinition directive)
        {
            schema.DirectiveDefinitions.Remove(directive.Name);
            schema.DirectiveDefinitions.Add(directive);
            definitions.Add(directive.Name, directive);
        }

        IInputType InputType(string name)
            => (IInputType)schema.Types[name];

        IInputType SpecScalar(string name)
        {
            if (schema.Types.TryGetType(name, out var type))
            {
                return (IInputType)type;
            }

            var scalar = specScalars.Find(s => s.Name.Equals(name, StringComparison.Ordinal));
            if (scalar is null)
            {
                scalar = new MutableScalarTypeDefinition(name) { IsSpecScalar = true };
                specScalars.Add(scalar);
            }

            return scalar;
        }

        static MutableScalarTypeDefinition CreateScalar(string name)
            => new(name) { IsSpecScalar = SpecScalarNames.IsSpecScalar(name) };
    }
}
