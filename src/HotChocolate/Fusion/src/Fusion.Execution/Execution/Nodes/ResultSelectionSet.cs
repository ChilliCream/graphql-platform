using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Execution.Nodes;

/// <summary>
/// A pre-computed lookup structure that mirrors a <see cref="SelectionSetNode"/>
/// for tracking which fields in the result tree belong to an execution node.
/// </summary>
internal sealed partial class ResultSelectionSet
{
    private const string ResponseNameDirective = "fusion__responseName";

    private readonly ResultSelection[] _selections;
    private readonly ResultFragment[] _fragments;
    private readonly string[] _allResponseNames;
    private readonly SourceResponseNameMapping[]? _sourceResponseNameMappings;
    private readonly ResultSelectionLookup _lookup;
    private readonly TypeLookups? _typeLookups;

    private ResultSelectionSet(
        LookupCompiler compiler,
        ResultSelection[] selections,
        bool hasRepeatedFields,
        ResultFragment[] fragments,
        string[] allResponseNames,
        SourceResponseNameMapping[]? sourceResponseNameMappings)
    {
        _selections = selections;
        _fragments = fragments;
        _allResponseNames = allResponseNames;
        _sourceResponseNameMappings = sourceResponseNameMappings;
        HasSourceResponseNameMappings =
            sourceResponseNameMappings is not null
            || fragments.Any(static fragment => fragment.Body.HasSourceResponseNameMappings);

        _lookup = compiler.CreateLookup(selections, hasRepeatedFields, sourceResponseNameMappings);
        if (fragments.Length > 0)
        {
            (_lookup, _typeLookups) = compiler.CompileFragments(this);
        }
    }

    /// <summary>
    /// Gets the union of response names at this level, including all inline fragments.
    /// </summary>
    public ReadOnlySpan<string> ResponseNames => _allResponseNames;

    /// <summary>
    /// Gets the direct field selections at this level, excluding inline fragments.
    /// </summary>
    internal ReadOnlySpan<ResultSelection> Selections => _selections;

    /// <summary>
    /// Gets the inline fragments at this level.
    /// </summary>
    internal ReadOnlySpan<ResultFragment> Fragments => _fragments;

    public bool HasSourceResponseNameMappings { get; }

    /// <summary>
    /// Gets a value indicating whether the objects described by this selection set are opaque
    /// interface values produced by an <c>@interfaceObject</c> stand-in. Such values initialize
    /// interface-typed and only recover their concrete identity through a covering lookup.
    /// </summary>
    public bool ProducesOpaqueElements { get; private set; }

    private void MarkProducesOpaqueElements() => ProducesOpaqueElements = true;

    /// <summary>
    /// Gets whether the default child lookup uses a dictionary.
    /// </summary>
    internal bool UsesDictionaryLookup => _lookup.UsesDictionaryLookup;

    /// <summary>
    /// Gets the children and aliases applicable to the runtime type.
    /// A null type selects only unconditional fields.
    /// </summary>
    public ResultSelectionLookup GetLookup(IComplexTypeDefinition? objectType)
        => _typeLookups is null || objectType is null
            ? _lookup
            : _typeLookups.GetLookup(objectType) ?? _lookup;

    private sealed class TypeLookups
    {
        private readonly (IComplexTypeDefinition Type, ResultSelectionLookup Lookup)[] _entries;
        private readonly Dictionary<IComplexTypeDefinition, ResultSelectionLookup>? _byType;

        public TypeLookups(int concreteCount, AbstractLookups? abstractLookups)
        {
            Abstract = abstractLookups;
            if (concreteCount > 4)
            {
                _byType = [with(concreteCount, ReferenceEqualityComparer.Instance)];
                _entries = [];
            }
            else
            {
                _entries = concreteCount == 0
                    ? []
                    : new (IComplexTypeDefinition, ResultSelectionLookup)[concreteCount];
            }
        }

        public AbstractLookups? Abstract { get; }

        public void Add(int index, IComplexTypeDefinition type, ResultSelectionLookup lookup)
        {
            if (_byType is not null)
            {
                _byType.Add(type, lookup);
            }
            else
            {
                _entries[index] = (type, lookup);
            }
        }

        public IEnumerable<IComplexTypeDefinition> ConcreteTypes
            => _byType is not null
                ? _byType.Keys
                : _entries.Select(static entry => entry.Type);

        public ResultSelectionLookup? GetLookup(IComplexTypeDefinition type)
        {
            foreach (ref readonly var entry in _entries.AsSpan())
            {
                if (ReferenceEquals(type, entry.Type))
                {
                    return entry.Lookup;
                }
            }

            if (_byType is not null && _byType.TryGetValue(type, out var lookup))
            {
                return lookup;
            }

            return Abstract is not null && type is FusionComplexTypeDefinition complex
                ? Abstract.GetLookup(complex.AbstractTypeMembershipId)
                : null;
        }
    }

    public ResultSelectionSet? TryGetChild(string responseName, IComplexTypeDefinition objectType)
        => GetLookup(objectType).TryGetChild(responseName);

    /// <summary>
    /// Gets the first matching child when traversing the plan without a runtime type.
    /// </summary>
    public ResultSelectionSet? TryGetChild(string responseName)
    {
        if (_lookup.TryGetChild(responseName) is { } child)
        {
            return child;
        }

        foreach (var fragment in _fragments)
        {
            if (fragment.Body.TryGetChild(responseName) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    internal bool TryMapResponseName(string responseName, out SourceResponseNameMapping mapping)
    {
        if (_lookup.TryMapResponseName(responseName, out mapping))
        {
            return true;
        }

        foreach (var fragment in _fragments)
        {
            if (fragment.Body.TryMapResponseName(responseName, out mapping))
            {
                return true;
            }
        }

        return false;
    }

    internal ResultSelectionSet? TryGetFragment(string typeName)
    {
        var fragments = _fragments;

        for (var i = 0; i < fragments.Length; i++)
        {
            ref readonly var fragment = ref fragments[i];

            if (string.Equals(fragment.TypeCondition?.Name, typeName, StringComparison.Ordinal))
            {
                return fragment.Body;
            }

            if (fragment.TypeCondition is null
                && fragment.Body.TryGetFragment(typeName) is { } nestedFragment)
            {
                return nestedFragment;
            }
        }

        return null;
    }

    /// <summary>
    /// Reconstructs a <see cref="SelectionSetNode"/> from this selection set.
    /// </summary>
    public SelectionSetNode ToSelectionSetNode()
    {
        var selections = new List<ISelectionNode>();

        foreach (var selection in _selections)
        {
            SourceResponseNameMapping? mapping = null;

            if (_sourceResponseNameMappings is not null)
            {
                for (var i = 0; i < _sourceResponseNameMappings.Length; i++)
                {
                    if (_sourceResponseNameMappings[i].ResponseName.Equals(
                        selection.ResponseName,
                        StringComparison.Ordinal))
                    {
                        mapping = _sourceResponseNameMappings[i];
                        break;
                    }
                }
            }

            if (mapping is { } sourceMapping)
            {
                selections.Add(new FieldNode(
                    new NameNode(sourceMapping.FieldName),
                    new NameNode(sourceMapping.SourceResponseName),
                    [new DirectiveNode(
                        ResponseNameDirective,
                        [new ArgumentNode("name", sourceMapping.ResponseName)])],
                    [],
                    selectionSet: selection.Child?.ToSelectionSetNode()));
            }
            else
            {
                selections.Add(new FieldNode(
                    selection.ResponseName,
                    selectionSet: selection.Child?.ToSelectionSetNode()));
            }
        }

        foreach (var fragment in _fragments)
        {
            selections.Add(new InlineFragmentNode(
                null,
                fragment.TypeCondition is not null
                    ? new NamedTypeNode(fragment.TypeCondition.Name)
                    : null,
                [],
                fragment.Body.ToSelectionSetNode()));
        }

        return new SelectionSetNode(selections);
    }

    /// <summary>
    /// Returns the GraphQL syntax representation of this selection set.
    /// </summary>
    public string ToString(bool indented)
        => ToSelectionSetNode().ToString(indented);

    /// <inheritdoc />
    public override string ToString()
        => ToString(indented: false);

    /// <summary>
    /// Creates a <see cref="ResultSelectionSet"/> from a <see cref="SelectionSetNode"/>.
    /// </summary>
    /// <param name="selectionSet">The AST selection set to build from.</param>
    /// <param name="schema">
    /// Optional schema used to resolve inline fragment type conditions to
    /// <see cref="ITypeDefinition"/> instances. When <c>null</c>, type conditions are not resolved.
    /// </param>
    /// <param name="parentType">
    /// The named type that declares this selection set. When provided together with
    /// <paramref name="sourceSchemaName"/>, it is used to detect fields that return opaque
    /// <c>@interfaceObject</c> stand-in values so the corresponding child set can be marked.
    /// </param>
    /// <param name="sourceSchemaName">
    /// The source schema that resolves this selection set. When it stands in for an interface a
    /// field returns, that field's child set produces opaque interface values.
    /// </param>
    public static ResultSelectionSet Create(
        SelectionSetNode selectionSet,
        ISchemaDefinition? schema = null,
        ITypeDefinition? parentType = null,
        string? sourceSchemaName = null)
        => Create(selectionSet, schema, parentType, sourceSchemaName, sourceAliases: null);

    public static ResultSelectionSet Create(
        SelectionSetNode selectionSet,
        ISchemaDefinition? schema,
        ITypeDefinition? parentType,
        string? sourceSchemaName,
        IReadOnlyDictionary<FieldNode, string>? sourceAliases)
        => Create(
            selectionSet,
            new LookupCompiler(schema),
            parentType,
            sourceSchemaName,
            sourceAliases);

    private static ResultSelectionSet Create(
        SelectionSetNode selectionSet,
        LookupCompiler compiler,
        ITypeDefinition? parentType,
        string? sourceSchemaName,
        IReadOnlyDictionary<FieldNode, string>? sourceAliases)
    {
        var schema = compiler.Schema;
        var directSelections = new List<ResultSelection>();
        var hasRepeatedFields = false;
        var fragments = new List<ResultFragment>();
        var allResponseNames = new HashSet<string>(StringComparer.Ordinal);
        List<SourceResponseNameMapping>? sourceResponseNameMappings = null;

        foreach (var selection in selectionSet.Selections)
        {
            switch (selection)
            {
                case FieldNode field:
                    var name = field.Alias?.Value ?? field.Name.Value;
                    hasRepeatedFields |= !allResponseNames.Add(name);

                    if (sourceAliases is not null
                        && sourceAliases.TryGetValue(field, out var sourceAlias))
                    {
                        sourceResponseNameMappings ??= [];
                        sourceResponseNameMappings.Add(
                            new SourceResponseNameMapping(
                                field.Name.Value,
                                sourceAlias,
                                name));
                    }

                    ResultSelectionSet? child = null;
                    if (field.SelectionSet is { } childSet)
                    {
                        var fieldType = ResolveFieldType(parentType, field.Name.Value);
                        child = Create(
                            childSet,
                            compiler,
                            fieldType,
                            sourceSchemaName,
                            sourceAliases);

                        if (IsOpaqueStandIn(fieldType, sourceSchemaName))
                        {
                            child.MarkProducesOpaqueElements();
                        }
                    }

                    directSelections.Add(new ResultSelection(name, child));
                    break;

                case InlineFragmentNode inlineFragment:
                    ITypeDefinition? typeCondition = null;
                    if (inlineFragment.TypeCondition is not null)
                    {
                        // A fetch can select fragments on inaccessible types.
                        var typeName = inlineFragment.TypeCondition.Name.Value;

                        if (schema is FusionSchemaDefinition fusionSchema)
                        {
                            fusionSchema.Types.TryGetType(
                                typeName,
                                allowInaccessibleFields: true,
                                out typeCondition);
                        }
                        else
                        {
                            schema?.Types.TryGetType(typeName, out typeCondition);
                        }
                    }

                    var body = Create(
                        inlineFragment.SelectionSet,
                        compiler,
                        typeCondition ?? parentType,
                        sourceSchemaName,
                        sourceAliases);

                    fragments.Add(new ResultFragment(typeCondition, body, directSelections.Count));

                    // Add the fragment body's response names to the union.
                    foreach (var responseName in body.ResponseNames)
                    {
                        allResponseNames.Add(responseName);
                    }

                    break;
            }
        }

        var selectionsArray = directSelections.ToArray();
        var fragmentsArray = fragments.ToArray();
        var responseNamesArray = new string[allResponseNames.Count];
        allResponseNames.CopyTo(responseNamesArray);

        return new ResultSelectionSet(
            compiler,
            selectionsArray,
            hasRepeatedFields,
            fragmentsArray,
            responseNamesArray,
            sourceResponseNameMappings?.ToArray());
    }

    public static ResultSelectionSet CreateFromPlan(
        SelectionSetNode selectionSet,
        ISchemaDefinition? schema = null,
        ITypeDefinition? parentType = null,
        string? sourceSchemaName = null)
    {
        Dictionary<FieldNode, string>? sourceAliases = null;
        var normalized = NormalizePlanSelectionSet(selectionSet, ref sourceAliases);
        return Create(normalized, schema, parentType, sourceSchemaName, sourceAliases);
    }

    private static SelectionSetNode NormalizePlanSelectionSet(
        SelectionSetNode selectionSet,
        ref Dictionary<FieldNode, string>? sourceAliases)
    {
        var selections = new ISelectionNode[selectionSet.Selections.Count];

        for (var i = 0; i < selectionSet.Selections.Count; i++)
        {
            switch (selectionSet.Selections[i])
            {
                case FieldNode field:
                    var child = field.SelectionSet is null
                        ? null
                        : NormalizePlanSelectionSet(field.SelectionSet, ref sourceAliases);
                    var responseName = GetMappedResponseName(field);
                    var normalized = new FieldNode(
                        field.Location,
                        field.Name,
                        responseName is null
                            || responseName.Equals(field.Name.Value, StringComparison.Ordinal)
                                ? null
                                : new NameNode(responseName),
                        RemoveResponseNameDirective(field.Directives),
                        field.Arguments,
                        child);

                    if (field.Alias is not null && responseName is not null)
                    {
                        sourceAliases ??= [with(ReferenceEqualityComparer.Instance)];
                        sourceAliases.Add(normalized, field.Alias.Value);
                    }

                    selections[i] = normalized;
                    break;

                case InlineFragmentNode inlineFragment:
                    selections[i] = inlineFragment.WithSelectionSet(
                        NormalizePlanSelectionSet(
                            inlineFragment.SelectionSet,
                            ref sourceAliases));
                    break;

                default:
                    selections[i] = selectionSet.Selections[i];
                    break;
            }
        }

        return new SelectionSetNode(selections);
    }

    private static string? GetMappedResponseName(FieldNode field)
    {
        foreach (var directive in field.Directives)
        {
            if (directive.Name.Value.Equals(ResponseNameDirective, StringComparison.Ordinal)
                && directive.Arguments is
                [
#pragma warning disable IDE0055 // https://github.com/dotnet/roslyn/issues/73251
                    {
                        Name.Value: "name",
                        Value: StringValueNode responseName
                    }
#pragma warning restore IDE0055
                ])
            {
                return responseName.Value;
            }
        }

        return null;
    }

    private static IReadOnlyList<DirectiveNode> RemoveResponseNameDirective(
        IReadOnlyList<DirectiveNode> directives)
    {
        if (directives.Count == 0)
        {
            return directives;
        }

        List<DirectiveNode>? filtered = null;

        for (var i = 0; i < directives.Count; i++)
        {
            var directive = directives[i];
            if (directive.Name.Value.Equals(ResponseNameDirective, StringComparison.Ordinal))
            {
                filtered ??= [with(directives.Count - 1)];
                for (var j = 0; j < i; j++)
                {
                    filtered.Add(directives[j]);
                }
            }
            else
            {
                filtered?.Add(directive);
            }
        }

        return filtered ?? directives;
    }

    private static ITypeDefinition? ResolveFieldType(ITypeDefinition? parentType, string fieldName)
        => parentType is IComplexTypeDefinition complexType
            && complexType.Fields.TryGetField(fieldName, out var field)
            ? field.Type.NamedType()
            : null;

    private static bool IsOpaqueStandIn(ITypeDefinition? namedType, string? sourceSchemaName)
        => sourceSchemaName is not null
            && namedType is FusionInterfaceTypeDefinition interfaceType
            && interfaceType.Sources.TryGetMember(sourceSchemaName, out var source)
            && source.IsInterfaceObject;
}
