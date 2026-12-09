using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Types;
using HotChocolate.Fusion.Types.Metadata;
using HotChocolate.Language;
using HotChocolate.Types;
using IFieldSelectionMapSyntaxNode = HotChocolate.Fusion.Language.IFieldSelectionMapSyntaxNode;
using PathNode = HotChocolate.Fusion.Language.PathNode;

namespace HotChocolate.Fusion.Execution.ApolloFederation;

/// <summary>
/// Rewrites a Fusion planner lookup query into an Apollo Federation
/// <c>_entities</c> query.
/// <para>
/// The Fusion planner emits a single root lookup field (e.g.
/// <c>productById(id: $__fusion_1_id)</c>). This rewriter resolves the lookup
/// against the composite schema, lifts the lookup field's selection set into an
/// <c>... on &lt;EntityType&gt;</c> inline fragment, and strips the key and
/// <c>@require</c> arguments whose values move into the representation objects at
/// execution time. An argument whose requirement reads a context is a field argument of
/// the source schema and stays in the selection.
/// </para>
/// </summary>
internal static class LookupEntityQueryRewriter
{
    private const string EntitiesFieldName = "_entities";
    private const string RepresentationsArgumentName = "representations";

    /// <summary>
    /// Rewrites a lookup operation into an Apollo Federation <c>_entities</c> query.
    /// </summary>
    /// <param name="schema">The composite schema definition.</param>
    /// <param name="schemaName">The name of the Apollo Federation source schema.</param>
    /// <param name="operation">The planner lookup operation.</param>
    /// <returns>
    /// The rewritten operation together with the entity type name, the original
    /// root lookup field, and the name of the representations variable.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the operation does not contain a root lookup field or no lookup
    /// matches the root field in the given source schema.
    /// </exception>
    public static RewrittenOperation Rewrite(
        FusionSchemaDefinition schema,
        string schemaName,
        OperationSourceText operation)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentException.ThrowIfNullOrEmpty(schemaName);

        var document = Utf8GraphQLParser.Parse(operation.Value.Span, ParserOptions.Trusted);
        var operationDefinition = GetOperationDefinition(document);
        var lookupField = GetLookupField(operationDefinition);
        var lookup = ResolveLookup(schema, schemaName, lookupField);
        var entityTypeName = lookup.FieldType.Name;
        var entityType = schema.Types.GetType<FusionComplexTypeDefinition>(entityTypeName);

        // Lift the lookup field's selection set into the inline fragment, stripping
        // the variable-bound '@require' arguments at any nesting depth.
        var strippedSelections = StripRequireArguments(
            schema,
            schemaName,
            entityType,
            lookupField.SelectionSet);

        // When the target schema exposes the entity as an @interfaceObject stand-in it holds no
        // concrete implementing types, so a concrete type condition (e.g. `... on Admin`) would
        // reference a type the schema does not define. The stand-in resolves its contributed fields
        // uniformly for the interface, so such conditions are flattened to the interface level.
        if (entityType is FusionInterfaceTypeDefinition entityInterface
            && entityInterface.Sources.TryGetMember(schemaName, out var entitySource)
            && entitySource.IsInterfaceObject)
        {
            strippedSelections = FlattenConcreteTypeConditions(strippedSelections);
        }

        var representationsVariableName = CreateRepresentationsVariableName(operationDefinition);
        var entitiesDocument = BuildEntitiesDocument(
            entityTypeName,
            strippedSelections,
            operationDefinition.VariableDefinitions,
            representationsVariableName);

        return new RewrittenOperation(
            OperationSourceText.Create(operation.Name, operation.Type, entitiesDocument),
            entityTypeName,
            lookupField,
            representationsVariableName);
    }

    /// <summary>
    /// Gets the name of the variable that the <c>_entities</c> field of a rewritten operation
    /// reads the representations from.
    /// </summary>
    /// <param name="operation">An operation that <see cref="Rewrite"/> produced.</param>
    /// <returns>The name of the representations variable.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the operation has no <c>_entities</c> field that reads the representations
    /// from a variable.
    /// </exception>
    public static string GetRepresentationsVariableName(OperationSourceText operation)
    {
        var document = Utf8GraphQLParser.Parse(operation.Value.Span, ParserOptions.Trusted);
        var operationDefinition = GetOperationDefinition(document);

        if (operationDefinition.SelectionSet.Selections is
            [FieldNode { Name.Value: EntitiesFieldName } entitiesField])
        {
            foreach (var argument in entitiesField.Arguments)
            {
                if (argument is { Name.Value: RepresentationsArgumentName }
                    && argument.Value is VariableNode variable)
                {
                    return variable.Name.Value;
                }
            }
        }

        throw ThrowHelper.ApolloRepresentationsVariableMissing();
    }

    /// <summary>
    /// Flattens the inline fragments of a stand-in's lookup selection into the interface level.
    /// A stand-in schema defines no concrete implementing types, so a concrete type condition would
    /// reference an unknown type; the contributed fields it wraps are resolved uniformly for the
    /// interface. Fields are de-duplicated by response name.
    /// </summary>
    private static SelectionSetNode FlattenConcreteTypeConditions(SelectionSetNode selectionSet)
    {
        var flattened = new List<ISelectionNode>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        FlattenInto(selectionSet, flattened, seen);
        return new SelectionSetNode(flattened);
    }

    private static void FlattenInto(
        SelectionSetNode selectionSet,
        List<ISelectionNode> target,
        HashSet<string> seen)
    {
        foreach (var selection in selectionSet.Selections)
        {
            switch (selection)
            {
                case FieldNode field:
                    if (seen.Add(field.Alias?.Value ?? field.Name.Value))
                    {
                        target.Add(field);
                    }

                    break;

                case InlineFragmentNode fragment:
                    FlattenInto(fragment.SelectionSet, target, seen);
                    break;
            }
        }
    }

    private static FieldNode GetLookupField(OperationDefinitionNode operationDefinition)
    {
        var selections = operationDefinition.SelectionSet.Selections;

        if (selections.Count == 0 || selections[0] is not FieldNode lookupField)
        {
            throw new InvalidOperationException(
                "The lookup operation does not contain a root lookup field.");
        }

        return lookupField;
    }

    private static Lookup ResolveLookup(
        FusionSchemaDefinition schema,
        string schemaName,
        FieldNode lookupField)
    {
        Lookup? exactMatch = null;
        Lookup? fallback = null;

        foreach (var type in schema.Types.AsEnumerable(allowInaccessibleFields: true))
        {
            // Interface entity types are considered too: an @interfaceObject covering lookup
            // returns the interface itself and is recorded on the interface's source metadata.
            if (type is not FusionComplexTypeDefinition complexType
                || !complexType.IsEntityType
                || !complexType.Sources.TryGetMember(schemaName, out var sourceComplexType))
            {
                continue;
            }

            foreach (var lookup in sourceComplexType.Lookups)
            {
                if (!string.Equals(lookup.FieldName, lookupField.Name.Value, StringComparison.Ordinal))
                {
                    continue;
                }

                if (ArgumentNamesMatch(lookup, lookupField))
                {
                    // Prefer a public lookup whose argument set matches the root field.
                    if (!lookup.IsInternal)
                    {
                        return lookup;
                    }

                    exactMatch ??= lookup;
                }

                fallback ??= lookup;
            }
        }

        var resolved = exactMatch ?? fallback;

        if (resolved is null)
        {
            throw new InvalidOperationException(
                $"No lookup matching the root field '{lookupField.Name.Value}' was found "
                + $"in the source schema '{schemaName}'.");
        }

        return resolved;
    }

    private static bool ArgumentNamesMatch(Lookup lookup, FieldNode lookupField)
    {
        if (lookup.Arguments.Length != lookupField.Arguments.Count)
        {
            return false;
        }

        foreach (var argument in lookupField.Arguments)
        {
            var found = false;

            foreach (var lookupArgument in lookup.Arguments)
            {
                if (string.Equals(lookupArgument.Name, argument.Name.Value, StringComparison.Ordinal))
                {
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Returns the selection set with every variable-bound <c>@require</c> argument that is
    /// part of the representation removed at any nesting depth.
    /// </summary>
    private static SelectionSetNode StripRequireArguments(
        FusionSchemaDefinition schema,
        string schemaName,
        FusionComplexTypeDefinition? type,
        SelectionSetNode? selectionSet)
    {
        if (selectionSet is null)
        {
            return new SelectionSetNode([]);
        }

        var selections = selectionSet.Selections;
        List<ISelectionNode>? rewritten = null;

        for (var i = 0; i < selections.Count; i++)
        {
            var selection = selections[i];

            if (selection is InlineFragmentNode inlineFragment)
            {
                var rewrittenFragment = StripInlineFragment(
                    schema,
                    schemaName,
                    type,
                    inlineFragment);

                if (rewrittenFragment is null)
                {
                    rewritten?.Add(selection);
                    continue;
                }

                rewritten ??= CopyUpTo(selections, i);
                rewritten.Add(rewrittenFragment);
                continue;
            }

            if (selection is not FieldNode fieldNode
                || type is null
                || !type.Fields.TryGetField(
                    fieldNode.Name.Value,
                    allowInaccessibleFields: true,
                    out var field))
            {
                rewritten?.Add(selection);
                continue;
            }

            var retained = StripFieldArguments(schemaName, field, fieldNode);
            var rewrittenChild = StripChildSelections(schema, schemaName, field, fieldNode);

            if (retained is null && rewrittenChild is null)
            {
                rewritten?.Add(selection);
                continue;
            }

            rewritten ??= CopyUpTo(selections, i);

            var newField = fieldNode;

            if (retained is not null)
            {
                newField = newField.WithArguments(retained);
            }

            if (rewrittenChild is not null)
            {
                newField = newField.WithSelectionSet(rewrittenChild);
            }

            rewritten.Add(newField);
        }

        return rewritten is null ? selectionSet : new SelectionSetNode(rewritten);
    }

    /// <summary>
    /// Returns the retained arguments of a field with the variable-bound
    /// <c>@require</c> arguments removed, or <c>null</c> when nothing was stripped.
    /// </summary>
    private static List<ArgumentNode>? StripFieldArguments(
        string schemaName,
        FusionOutputFieldDefinition field,
        FieldNode fieldNode)
    {
        var arguments = fieldNode.Arguments;

        if (arguments.Count == 0)
        {
            return null;
        }

        var requireArguments = GetRequireArguments(schemaName, field);

        if (requireArguments is null)
        {
            return null;
        }

        List<ArgumentNode>? retained = null;

        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];

            if (argument.Value is VariableNode
                && requireArguments.Contains(argument.Name.Value))
            {
                retained ??= CopyUpTo(arguments, i);
                continue;
            }

            retained?.Add(argument);
        }

        return retained;
    }

    /// <summary>
    /// Recurses into an inline fragment so that <c>@require</c> arguments inside it
    /// are stripped too. The fragment's type condition supplies the type context of
    /// its selections. Returns <c>null</c> when the fragment is unchanged.
    /// </summary>
    private static InlineFragmentNode? StripInlineFragment(
        FusionSchemaDefinition schema,
        string schemaName,
        FusionComplexTypeDefinition? type,
        InlineFragmentNode inlineFragment)
    {
        var fragmentType = type;

        if (inlineFragment.TypeCondition is { } typeCondition
            && schema.Types.TryGetType<FusionComplexTypeDefinition>(
                typeCondition.Name.Value,
                allowInaccessibleFields: true,
                out var conditionType))
        {
            fragmentType = conditionType;
        }

        var rewrittenSelections = StripRequireArguments(
            schema,
            schemaName,
            fragmentType,
            inlineFragment.SelectionSet);

        return ReferenceEquals(rewrittenSelections, inlineFragment.SelectionSet)
            ? null
            : inlineFragment.WithSelectionSet(rewrittenSelections);
    }

    /// <summary>
    /// Recurses into a field's selection set so that nested <c>@require</c> arguments
    /// are stripped too. Returns <c>null</c> when the child selection set is unchanged.
    /// </summary>
    private static SelectionSetNode? StripChildSelections(
        FusionSchemaDefinition schema,
        string schemaName,
        FusionOutputFieldDefinition field,
        FieldNode fieldNode)
    {
        if (fieldNode.SelectionSet is not { } childSelectionSet)
        {
            return null;
        }

        // The child type is unresolved for union types; the walk still descends
        // because inline fragments within supply their own type contexts.
        schema.Types.TryGetType<FusionComplexTypeDefinition>(
            field.Type.NamedType().Name,
            allowInaccessibleFields: true,
            out var childType);

        var rewrittenChild = StripRequireArguments(
            schema,
            schemaName,
            childType,
            childSelectionSet);

        return ReferenceEquals(rewrittenChild, childSelectionSet) ? null : rewrittenChild;
    }

    /// <summary>
    /// Returns the names of the field's arguments that carry a <c>@require</c> selection
    /// without a context path in the given source schema, or <c>null</c> when the field has none.
    /// </summary>
    private static HashSet<string>? GetRequireArguments(
        string schemaName,
        FusionOutputFieldDefinition field)
    {
        if (!field.Sources.TryGetMember(schemaName, out var sourceField)
            || sourceField.Requirements is not { } requirements)
        {
            return null;
        }

        HashSet<string>? requireArguments = null;

        for (var i = 0; i < requirements.Arguments.Length; i++)
        {
            if (requirements.Fields[i] is not { } map || HasContextPath(map))
            {
                continue;
            }

            requireArguments ??= [with(StringComparer.Ordinal)];
            requireArguments.Add(requirements.Arguments[i].Name);
        }

        return requireArguments;
    }

    private static bool HasContextPath(IFieldSelectionMapSyntaxNode node)
    {
        if (node is PathNode { ContextName: not null })
        {
            return true;
        }

        foreach (var child in node.GetNodes())
        {
            if (HasContextPath(child))
            {
                return true;
            }
        }

        return false;
    }

    private static string CreateRepresentationsVariableName(
        OperationDefinitionNode operationDefinition)
    {
        var variableNames = new HashSet<string>(StringComparer.Ordinal);
        CollectVariables(operationDefinition, variableNames);

        var name = RepresentationsArgumentName;

        for (var i = 1; variableNames.Contains(name); i++)
        {
            name = $"{RepresentationsArgumentName}_{i}";
        }

        return name;
    }

    private static DocumentNode BuildEntitiesDocument(
        string entityTypeName,
        SelectionSetNode selectionSet,
        IReadOnlyList<VariableDefinitionNode> availableVariableDefinitions,
        string representationsVariableName)
    {
        var representationsVarDef = new VariableDefinitionNode(
            location: null,
            new VariableNode(representationsVariableName),
            description: null,
            type: new NonNullTypeNode(
                new ListTypeNode(
                    new NonNullTypeNode(
                        new NamedTypeNode("_Any")))),
            defaultValue: null,
            directives: []);

        var inlineFragment = new InlineFragmentNode(
            location: null,
            typeCondition: new NamedTypeNode(entityTypeName),
            directives: [],
            selectionSet: selectionSet);

        var entitiesField = new FieldNode(
            location: null,
            new NameNode(EntitiesFieldName),
            alias: null,
            directives: [],
            arguments:
            [
                new ArgumentNode(
                    RepresentationsArgumentName,
                    new VariableNode(representationsVariableName))
            ],
            selectionSet: new SelectionSetNode([inlineFragment]));

        var operationDefinition = new OperationDefinitionNode(
            location: null,
            name: null,
            description: null,
            operation: OperationType.Query,
            variableDefinitions: BuildVariableDefinitions(
                selectionSet,
                availableVariableDefinitions,
                representationsVarDef),
            directives: [],
            selectionSet: new SelectionSetNode([entitiesField]));

        return new DocumentNode([operationDefinition]);
    }

    private static List<VariableDefinitionNode> BuildVariableDefinitions(
        SelectionSetNode selectionSet,
        IReadOnlyList<VariableDefinitionNode> availableVariableDefinitions,
        VariableDefinitionNode representationsVarDef)
    {
        if (availableVariableDefinitions.Count == 0)
        {
            return [representationsVarDef];
        }

        var usedVariables = new HashSet<string>(StringComparer.Ordinal);
        CollectVariables(selectionSet, usedVariables);

        if (usedVariables.Count == 0)
        {
            return [representationsVarDef];
        }

        var variableDefinitions = new List<VariableDefinitionNode> { representationsVarDef };

        foreach (var variableDefinition in availableVariableDefinitions)
        {
            if (usedVariables.Contains(variableDefinition.Variable.Name.Value))
            {
                variableDefinitions.Add(variableDefinition);
            }
        }

        return variableDefinitions;
    }

    private static void CollectVariables(ISyntaxNode node, HashSet<string> variables)
    {
        if (node is VariableNode variable)
        {
            variables.Add(variable.Name.Value);
            return;
        }

        foreach (var child in node.GetNodes())
        {
            CollectVariables(child, variables);
        }
    }

    private static OperationDefinitionNode GetOperationDefinition(DocumentNode document)
    {
        for (var i = 0; i < document.Definitions.Count; i++)
        {
            if (document.Definitions[i] is OperationDefinitionNode operation)
            {
                return operation;
            }
        }

        throw new InvalidOperationException("The document does not contain an operation definition.");
    }

    private static List<T> CopyUpTo<T>(IReadOnlyList<T> source, int count)
    {
        var list = new List<T>(source.Count);

        for (var i = 0; i < count; i++)
        {
            list.Add(source[i]);
        }

        return list;
    }
}
