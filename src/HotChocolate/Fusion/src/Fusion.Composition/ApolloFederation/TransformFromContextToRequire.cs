using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.ApolloFederation;

/// <summary>
/// Transforms <c>@fromContext</c> directives on field arguments into <c>@require</c>
/// directives whose field selection map starts at the context, and rewrites the Apollo
/// <c>@context</c> directive to the Fusion <c>@context</c> directive.
/// </summary>
internal static class TransformFromContextToRequire
{
    private static readonly string[] s_directiveNames =
    [
        FederationDirectiveNames.Context,
        FederationDirectiveNames.FromContext
    ];

    private static readonly string[] s_scalarNames =
    [
        FederationTypeNames.ContextFieldValue
    ];

    /// <summary>
    /// Resolves the names under which the schema spells the Apollo <c>@context</c> and
    /// <c>@fromContext</c> directives and the <c>ContextFieldValue</c> scalar.
    /// </summary>
    /// <param name="schema">
    /// The schema whose federation <c>@link</c> directives are read.
    /// </param>
    /// <returns>
    /// The resolved vocabulary.
    /// </returns>
    public static FederationVocabulary ResolveVocabulary(MutableSchemaDefinition schema)
        => FederationVocabulary.Resolve(schema, s_directiveNames, s_scalarNames);

    /// <summary>
    /// Binds the applications of a <c>@context</c> or <c>@fromContext</c> directive that the
    /// schema applies under a renamed or namespaced name without declaring it. Applications
    /// of <c>@context</c> become the Fusion <c>@context</c> directive, applications of
    /// <c>@fromContext</c> keep their name and bind to a new definition.
    /// </summary>
    /// <param name="schema">
    /// The mutable schema definition to transform in place.
    /// </param>
    internal static void BindUndeclaredDirectives(MutableSchemaDefinition schema)
    {
        var vocabulary = ResolveVocabulary(schema);
        var contextDef = FusionBuiltIns.SourceSchemaDirectives[WellKnownDirectiveNames.Context];

        foreach (var name in vocabulary.DirectiveNames)
        {
            if (!schema.DirectiveDefinitions.TryGetDirective(name, out var definition)
                || definition is not MissingDirectiveDefinition
                || !vocabulary.TryGetCanonicalName(name, out var canonicalName))
            {
                continue;
            }

            switch (canonicalName)
            {
                case FederationDirectiveNames.Context:
                    foreach (var type in schema.Types)
                    {
                        switch (type)
                        {
                            case MutableComplexTypeDefinition complexType:
                                RewriteContext(complexType.Directives, vocabulary, contextDef);
                                break;

                            case MutableUnionTypeDefinition unionType:
                                RewriteContext(unionType.Directives, vocabulary, contextDef);
                                break;
                        }
                    }

                    schema.DirectiveDefinitions.Remove(name);
                    break;

                case FederationDirectiveNames.FromContext
                    when schema.Types.TryGetType<MutableScalarTypeDefinition>(
                        WellKnownTypeNames.FieldSelectionSet,
                        out var fieldSelectionSetType):
                    var fromContextDef = new MutableDirectiveDefinition(name)
                    {
                        Arguments =
                        {
                            new MutableInputFieldDefinition(
                                WellKnownArgumentNames.Field,
                                fieldSelectionSetType)
                        },
                        Locations = Types.DirectiveLocation.ArgumentDefinition
                    };

                    schema.DirectiveDefinitions.Remove(name);
                    schema.DirectiveDefinitions.Add(fromContextDef);

                    foreach (var type in schema.Types)
                    {
                        if (type is not MutableComplexTypeDefinition complexType)
                        {
                            continue;
                        }

                        foreach (var field in complexType.Fields)
                        {
                            foreach (var argument in field.Arguments)
                            {
                                BindFromContext(argument.Directives, name, fromContextDef);
                            }
                        }
                    }

                    break;
            }
        }
    }

    private static void BindFromContext(
        DirectiveCollection directives,
        string name,
        MutableDirectiveDefinition definition)
    {
        if (directives.Count == 0)
        {
            return;
        }

        foreach (var directive in directives.AsEnumerable().ToList())
        {
            if (directive.Name == name)
            {
                directives.Replace(directive, new Directive(definition, directive.Arguments));
            }
        }
    }

    /// <summary>
    /// Replaces every <c>@fromContext</c> directive in the schema with a <c>@require</c>
    /// directive. The argument keeps its name, type and default value. A <c>@context</c>
    /// directive that is applied under another name is replaced with the Fusion
    /// <c>@context</c> directive.
    /// </summary>
    /// <param name="schema">
    /// The mutable schema definition to transform in place.
    /// </param>
    /// <param name="vocabulary">
    /// The names of the directives, as returned by <see cref="ResolveVocabulary"/>.
    /// </param>
    public static void Apply(MutableSchemaDefinition schema, FederationVocabulary vocabulary)
    {
        var requireDef = FusionBuiltIns.SourceSchemaDirectives[WellKnownDirectiveNames.Require];
        var contextDef = FusionBuiltIns.SourceSchemaDirectives[WellKnownDirectiveNames.Context];

        foreach (var type in schema.Types)
        {
            switch (type)
            {
                case MutableComplexTypeDefinition complexType:
                    RewriteContext(complexType.Directives, vocabulary, contextDef);

                    foreach (var field in complexType.Fields)
                    {
                        foreach (var argument in field.Arguments)
                        {
                            RewriteFromContext(argument, vocabulary, requireDef);
                        }
                    }

                    break;

                case MutableUnionTypeDefinition unionType:
                    RewriteContext(unionType.Directives, vocabulary, contextDef);
                    break;
            }
        }
    }

    private static void RewriteContext(
        DirectiveCollection directives,
        FederationVocabulary vocabulary,
        MutableDirectiveDefinition contextDef)
    {
        if (directives.Count == 0)
        {
            return;
        }

        foreach (var directive in directives.AsEnumerable().ToList())
        {
            // An application under the default name is already the Fusion directive.
            if (directive.Name == FederationDirectiveNames.Context
                || !IsDirective(vocabulary, directive, FederationDirectiveNames.Context))
            {
                continue;
            }

            directives.Replace(
                directive,
                directive.Arguments.TryGetValue(WellKnownArgumentNames.Name, out var name)
                    ? new Directive(
                        contextDef,
                        new ArgumentAssignment(WellKnownArgumentNames.Name, name))
                    : new Directive(contextDef));
        }
    }

    private static void RewriteFromContext(
        MutableInputFieldDefinition argument,
        FederationVocabulary vocabulary,
        MutableDirectiveDefinition requireDef)
    {
        var fromContextDirective = argument.Directives.AsEnumerable().FirstOrDefault(
            d => IsDirective(vocabulary, d, FederationDirectiveNames.FromContext));

        if (fromContextDirective is null)
        {
            return;
        }

        if (!fromContextDirective.Arguments.TryGetValue("field", out var fieldValue)
            || fieldValue is not StringValueNode fieldString
            || ToFieldSelectionMap(fieldString.Value) is not { } fieldSelectionMap)
        {
            return;
        }

        argument.Directives.Remove(fromContextDirective);
        argument.Directives.Add(
            new Directive(
                requireDef,
                new ArgumentAssignment("field", fieldSelectionMap)));
    }

    /// <summary>
    /// Determines whether the directive is an application of the Apollo <c>@fromContext</c>
    /// directive under any of its names.
    /// </summary>
    /// <param name="vocabulary">
    /// The names of the directives.
    /// </param>
    /// <param name="directive">
    /// The applied directive.
    /// </param>
    /// <returns>
    /// <c>true</c> when the directive is a <c>@fromContext</c> application; otherwise,
    /// <c>false</c>.
    /// </returns>
    internal static bool IsFromContext(FederationVocabulary vocabulary, Directive directive)
        => IsDirective(vocabulary, directive, FederationDirectiveNames.FromContext);

    private static bool IsDirective(
        FederationVocabulary vocabulary,
        Directive directive,
        string canonicalName)
        => vocabulary.TryGetCanonicalName(directive.Name, out var resolved)
            && resolved == canonicalName;

    /// <summary>
    /// Converts the <c>field</c> value of a <c>@fromContext</c> directive into a field selection
    /// map.
    /// </summary>
    /// <param name="value">
    /// The <c>field</c> value: a <c>$</c> and a context name, followed by one selection set with a
    /// single chain of fields, or by inline fragments with a type condition that each hold a
    /// single chain of fields.
    /// </param>
    /// <returns>
    /// The field selection map, or <c>null</c> when the value is not in that form.
    /// </returns>
    internal static string? ToFieldSelectionMap(string value)
    {
        if (value.Length < 2 || value[0] != '$' || !IsNameStart(value[1]))
        {
            return null;
        }

        var nameEnd = 2;

        while (nameEnd < value.Length && IsNameContinue(value[nameEnd]))
        {
            nameEnd++;
        }

        var selection = value[nameEnd..].Trim();

        if (selection.Length == 0)
        {
            return null;
        }

        // The selection is parsed as the only definition of a document, so that anything after
        // a first selection set makes the value invalid.
        var source = selection[0] == '{'
            ? "query " + selection
            : "query { " + selection + " }";

        SelectionSetNode selectionSet;

        try
        {
            var document = Utf8GraphQLParser.Parse(source);

            if (document.Definitions is not [OperationDefinitionNode operation])
            {
                return null;
            }

            selectionSet = operation.SelectionSet;
        }
        catch (SyntaxException)
        {
            return null;
        }

        var paths = new List<string>();

        return TryCollectPaths(selectionSet, value[..nameEnd], paths)
            ? string.Join(" | ", paths)
            : null;
    }

    private static bool TryCollectPaths(
        SelectionSetNode selectionSet,
        string prefix,
        List<string> paths)
    {
        switch (selectionSet.Selections)
        {
            case [FieldNode field]:
                return TryCollectFieldPath(field, prefix, paths);

            case [InlineFragmentNode, ..]:
                foreach (var selection in selectionSet.Selections)
                {
                    if (selection is not InlineFragmentNode
                        {
                            TypeCondition: { } typeCondition,
                            Directives.Count: 0,
                            SelectionSet.Selections: [FieldNode]
                        } fragment
                        || !TryCollectPaths(
                            fragment.SelectionSet,
                            $"{prefix}<{typeCondition.Name.Value}>",
                            paths))
                    {
                        return false;
                    }
                }

                return true;

            default:
                return false;
        }
    }

    private static bool TryCollectFieldPath(
        FieldNode field,
        string prefix,
        List<string> paths)
    {
        if (field.Alias is not null || field.Directives.Count > 0)
        {
            return false;
        }

        var path = $"{prefix}.{TransformRequiresToRequire.FormatFieldSelection(field)}";

        if (field.SelectionSet is not null)
        {
            return TryCollectPaths(field.SelectionSet, path, paths);
        }

        paths.Add(path);
        return true;
    }

    private static bool IsNameStart(char c)
        => c is '_' or (>= 'a' and <= 'z') or (>= 'A' and <= 'Z');

    private static bool IsNameContinue(char c)
        => IsNameStart(c) || c is >= '0' and <= '9';
}
