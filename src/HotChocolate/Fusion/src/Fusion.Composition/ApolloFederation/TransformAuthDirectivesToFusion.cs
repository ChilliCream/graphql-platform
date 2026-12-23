using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.ApolloFederation;

/// <summary>
/// Rewrites the Apollo Federation <c>@authenticated</c>, <c>@requiresScopes</c> and
/// <c>@policy</c> directives, including renamed and namespaced spellings resolved through
/// <c>@link</c>, into the Fusion source schema directives with <c>[[String!]!]</c> arguments.
/// </summary>
internal static class TransformAuthDirectivesToFusion
{
    private static readonly string[] s_directiveNames =
    [
        FederationDirectiveNames.Authenticated,
        FederationDirectiveNames.RequiresScopes,
        FederationDirectiveNames.Policy
    ];

    private static readonly string[] s_scalarNames =
    [
        FederationTypeNames.Scope,
        FederationTypeNames.Policy
    ];

    /// <summary>
    /// Applies the authorization directive transformation on the schema.
    /// </summary>
    /// <param name="schema">
    /// The mutable schema definition to transform in place.
    /// </param>
    public static void Apply(MutableSchemaDefinition schema)
    {
        var vocabulary = FederationVocabulary.Resolve(schema, s_directiveNames, s_scalarNames);

        foreach (var type in schema.Types)
        {
            switch (type)
            {
                case MutableComplexTypeDefinition complexType:
                    Rewrite(complexType.Directives, vocabulary);

                    foreach (var field in complexType.Fields)
                    {
                        Rewrite(field.Directives, vocabulary);
                    }

                    break;

                case MutableEnumTypeDefinition enumType:
                    Rewrite(enumType.Directives, vocabulary);
                    break;

                case MutableScalarTypeDefinition scalarType:
                    Rewrite(scalarType.Directives, vocabulary);
                    break;
            }
        }

        vocabulary.RemoveDefinitions(schema);
    }

    private static void Rewrite(DirectiveCollection directives, FederationVocabulary vocabulary)
    {
        if (directives.Count == 0)
        {
            return;
        }

        foreach (var directive in directives.AsEnumerable().ToList())
        {
            if (!vocabulary.TryGetCanonicalName(directive.Name, out var fusionName))
            {
                continue;
            }

            var definition = FusionBuiltIns.SourceSchemaDirectives[fusionName];

            directives.Replace(
                directive,
                fusionName switch
                {
                    FederationDirectiveNames.RequiresScopes => CreateGroupedDirective(
                        definition,
                        directive,
                        WellKnownArgumentNames.Scopes),
                    FederationDirectiveNames.Policy => CreateGroupedDirective(
                        definition,
                        directive,
                        WellKnownArgumentNames.Policies),
                    _ => new Directive(definition)
                });
        }
    }

    private static Directive CreateGroupedDirective(
        MutableDirectiveDefinition definition,
        Directive source,
        string argumentName)
    {
        // A missing argument is left missing, the source schema validation reports it.
        return source.Arguments.TryGetValue(argumentName, out var value)
            ? new Directive(
                definition,
                new ArgumentAssignment(argumentName, ToGroups(value)))
            : new Directive(definition);
    }

    // GraphQL input coercion permits a single value wherever a list is expected. Values that
    // cannot be read as strings are kept as written, the source schema validation reports them.
    private static IValueNode ToGroups(IValueNode value)
    {
        return value switch
        {
            StringValueNode => new ListValueNode(new ListValueNode(value)),
            ListValueNode list => ToGroups(list) ?? value,
            _ => value
        };
    }

    private static ListValueNode? ToGroups(ListValueNode list)
    {
        var groups = new List<IValueNode>(list.Items.Count);

        foreach (var item in list.Items)
        {
            switch (item)
            {
                case StringValueNode:
                    groups.Add(new ListValueNode(item));
                    break;

                case ListValueNode group when group.Items.All(static i => i is StringValueNode):
                    groups.Add(group);
                    break;

                default:
                    return null;
            }
        }

        return new ListValueNode(groups);
    }
}
