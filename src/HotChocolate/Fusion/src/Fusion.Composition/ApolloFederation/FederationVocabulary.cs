using HotChocolate.Language;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.ApolloFederation;

/// <summary>
/// The names under which a subgraph spells a set of Apollo Federation directives and scalars,
/// resolved through the federation <c>@link</c> directives of the schema.
/// </summary>
internal sealed class FederationVocabulary
{
    private const string DefaultNamespace = "federation";

    private readonly string[] _directiveNames;
    private readonly string[] _scalarNames;
    private readonly Dictionary<string, string> _canonicalNames = new(StringComparer.Ordinal);
    private readonly HashSet<string> _resolvedScalarNames = new(StringComparer.Ordinal);

    private FederationVocabulary(string[] directiveNames, string[] scalarNames)
    {
        _directiveNames = directiveNames;
        _scalarNames = scalarNames;
    }

    /// <summary>
    /// Gets every name under which one of the directives is spelled, including the default
    /// names.
    /// </summary>
    public IEnumerable<string> DirectiveNames => _canonicalNames.Keys;

    /// <summary>
    /// Gets the renamed and namespaced names of the scalars. The default names are not part of
    /// it, because a user type may share them.
    /// </summary>
    public IEnumerable<string> ScalarNames => _resolvedScalarNames;

    /// <summary>
    /// Gets the default name of the directive that a name resolves to.
    /// </summary>
    /// <param name="name">
    /// The directive name as it is applied in the schema.
    /// </param>
    /// <param name="canonicalName">
    /// The default name of the directive, when the name resolves to one.
    /// </param>
    /// <returns>
    /// <c>true</c> when the name is a spelling of one of the directives; otherwise, <c>false</c>.
    /// </returns>
    public bool TryGetCanonicalName(string name, out string canonicalName)
        => _canonicalNames.TryGetValue(name, out canonicalName!);

    /// <summary>
    /// Resolves the spelling of the given directives and scalars from the federation
    /// <c>@link</c> directives of the schema: the default names, the <c>{ name, as }</c> renames
    /// and the namespaced names.
    /// </summary>
    /// <param name="schema">
    /// The schema whose <c>@link</c> directives are read.
    /// </param>
    /// <param name="directiveNames">
    /// The default names of the directives, without <c>@</c>.
    /// </param>
    /// <param name="scalarNames">
    /// The default names of the scalars.
    /// </param>
    public static FederationVocabulary Resolve(
        MutableSchemaDefinition schema,
        string[] directiveNames,
        string[] scalarNames)
    {
        var vocabulary = new FederationVocabulary(directiveNames, scalarNames);

        // The unqualified names are listed so that a name which no import remaps resolves to
        // itself.
        foreach (var name in directiveNames)
        {
            vocabulary._canonicalNames[name] = name;
        }

        foreach (var link in schema.Directives[FederationDirectiveNames.Link])
        {
            if (!link.Arguments.TryGetValue("url", out var urlValue)
                || urlValue is not StringValueNode url
                || !url.Value.Contains(
                    FederationSchemaAnalyzer.FederationUrlPrefix,
                    StringComparison.Ordinal))
            {
                continue;
            }

            var ns = link.Arguments.TryGetValue("as", out var asValue)
                && asValue is StringValueNode { Value.Length: > 0 } alias
                    ? alias.Value
                    : DefaultNamespace;

            vocabulary.AddNamespaced(ns);

            if (link.Arguments.TryGetValue("import", out var importValue)
                && importValue is ListValueNode imports)
            {
                foreach (var import in imports.Items)
                {
                    vocabulary.AddImport(import);
                }
            }
        }

        return vocabulary;
    }

    /// <summary>
    /// Removes the definitions of the resolved directives and scalars from the schema. A
    /// definition that is a Fusion built-in and a scalar that a member of the schema still
    /// references stay.
    /// </summary>
    /// <param name="schema">
    /// The schema to remove the definitions from.
    /// </param>
    public void RemoveDefinitions(MutableSchemaDefinition schema)
    {
        // The parser keeps the Fusion definition when a subgraph declares a directive under a
        // Fusion name, so only definitions that are not the Fusion ones are Apollo's.
        foreach (var name in DirectiveNames)
        {
            if (schema.DirectiveDefinitions.TryGetDirective(name, out var definition)
                && !(FusionBuiltIns.SourceSchemaDirectives.TryGetValue(name, out var builtIn)
                    && ReferenceEquals(definition, builtIn)))
            {
                schema.DirectiveDefinitions.Remove(name);
            }
        }

        var referencedTypeNames = RemoveFederationInfrastructure.CollectReferencedTypeNames(schema);

        foreach (var name in ScalarNames)
        {
            if (!referencedTypeNames.Contains(name)
                && schema.Types.TryGetType<MutableScalarTypeDefinition>(name, out _))
            {
                schema.Types.Remove(name);
            }
        }
    }

    private void AddNamespaced(string ns)
    {
        foreach (var name in _directiveNames)
        {
            _canonicalNames[$"{ns}__{name}"] = name;
        }

        foreach (var name in _scalarNames)
        {
            _resolvedScalarNames.Add($"{ns}__{name}");
        }
    }

    private void AddImport(IValueNode import)
    {
        string? name = null;
        string? alias = null;

        switch (import)
        {
            case StringValueNode importName:
                name = importName.Value;
                break;

            case ObjectValueNode importObject:
                foreach (var field in importObject.Fields)
                {
                    if (field.Value is not StringValueNode fieldValue)
                    {
                        continue;
                    }

                    switch (field.Name.Value)
                    {
                        case "name":
                            name = fieldValue.Value;
                            break;

                        case "as":
                            alias = fieldValue.Value;
                            break;
                    }
                }

                break;
        }

        if (name is null)
        {
            return;
        }

        if (name.StartsWith('@'))
        {
            var directiveName = name[1..];

            if (Array.IndexOf(_directiveNames, directiveName) >= 0)
            {
                _canonicalNames[(alias ?? name).TrimStart('@')] = directiveName;
            }

            return;
        }

        if (Array.IndexOf(_scalarNames, name) >= 0)
        {
            _resolvedScalarNames.Add(alias ?? name);
        }
    }
}
