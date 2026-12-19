using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Rewriters;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using BooleanValueNode = HotChocolate.Fusion.Language.BooleanValueNode;
using ListValueNode = HotChocolate.Fusion.Language.ListValueNode;
using ObjectValueNode = HotChocolate.Fusion.Language.ObjectValueNode;
using StringValueNode = HotChocolate.Fusion.Language.StringValueNode;

namespace HotChocolate.Fusion.Connectors;

/// <summary>
/// Resolves the fields of an authored connector schema that a field selection map provides or
/// reads.
/// </summary>
internal static class ConnectorSelectionReader
{
    /// <summary>
    /// Tries to parse the text of a field selection map.
    /// </summary>
    /// <param name="text">
    /// The field selection map text.
    /// </param>
    /// <param name="selectionMap">
    /// The parsed selection map when the text is valid.
    /// </param>
    /// <param name="error">
    /// The parser error when the text is not valid.
    /// </param>
    /// <returns>
    /// <c>true</c> when the text is a valid selection map; otherwise, <c>false</c>.
    /// </returns>
    public static bool TryParse(
        string text,
        [NotNullWhen(true)] out IValueSelectionNode? selectionMap,
        [NotNullWhen(false)] out ConnectorSelectionError? error)
    {
        try
        {
            selectionMap = FieldSelectionMapParser.Parse(text);
            error = null;
            return true;
        }
        catch (FieldSelectionMapSyntaxException ex)
        {
            selectionMap = null;
            error = new ConnectorSelectionError(ex.Message, ex.Position, ex.Line, ex.Column);
            return false;
        }
    }

    /// <summary>
    /// Parses the selection of a connector and lists the fields that its output shape provides
    /// on the type the connected field returns. For an abstract type, the fields of its possible
    /// types are included.
    /// </summary>
    /// <param name="schema">
    /// The schema that declares the types.
    /// </param>
    /// <param name="text">
    /// The selection text of the connector.
    /// </param>
    /// <param name="type">
    /// The type that the connected field returns.
    /// </param>
    /// <returns>
    /// The provided fields in the order they are found, or the parser error when the text is not
    /// a valid selection map.
    /// </returns>
    public static ConnectorSelectionResult ReadProvidedFields(
        MutableSchemaDefinition schema,
        string text,
        ITypeDefinition type)
    {
        if (!TryParse(text, out var selectionMap, out var error))
        {
            return new ConnectorSelectionResult([], error);
        }

        return new ConnectorSelectionResult(ReadProvidedFields(schema, selectionMap, type), null);
    }

    /// <summary>
    /// Lists the fields provided by a parsed connector selection.
    /// </summary>
    public static ImmutableArray<ConnectorProvidedField> ReadProvidedFields(
        MutableSchemaDefinition schema,
        IValueSelectionNode selectionMap,
        ITypeDefinition type)
    {
        var provided = new List<ConnectorProvidedField>();
        CollectProvidedFields(schema, selectionMap, type, null, provided);
        return [.. provided];
    }

    /// <summary>
    /// Collects the fields that a <c>@require</c> or <c>@is</c> map reads, at any depth,
    /// starting at the given type. Reads of the router context are ignored.
    /// </summary>
    /// <param name="schema">
    /// The schema that declares the types.
    /// </param>
    /// <param name="selectionMap">
    /// The selection map of the directive.
    /// </param>
    /// <param name="type">
    /// The type that the map reads from.
    /// </param>
    /// <param name="read">
    /// The set that receives the fields that the map reads.
    /// </param>
    public static void CollectReadFields(
        MutableSchemaDefinition schema,
        IValueSelectionNode selectionMap,
        ITypeDefinition type,
        HashSet<MutableOutputFieldDefinition> read)
    {
        switch (selectionMap)
        {
            case PathNode path:
                CollectPath(schema, path, type, read);
                break;

            case PathObjectValueSelectionNode pathObjectSelection:
                if (CollectPath(schema, pathObjectSelection.Path, type, read) is { } objectType)
                {
                    CollectReadFields(schema, pathObjectSelection.ObjectValueSelection, objectType, read);
                }

                break;

            case PathListValueSelectionNode pathListSelection:
                if (CollectPath(schema, pathListSelection.Path, type, read) is { } elementType)
                {
                    CollectReadFields(schema, pathListSelection.ListValueSelection, elementType, read);
                }

                break;

            case ObjectValueSelectionNode objectSelection:
                foreach (var fieldSelection in objectSelection.Fields)
                {
                    if (fieldSelection.ValueSelection is { } valueSelection)
                    {
                        CollectReadFields(schema, valueSelection, type, read);
                    }
                    else
                    {
                        CollectSegment(
                            schema,
                            new PathSegmentNode(
                                null,
                                fieldSelection.Name,
                                fieldSelection.Arguments,
                                null,
                                null,
                                fieldSelection.IsNameQuoted),
                            type,
                            read);
                    }
                }

                break;

            case ListValueSelectionNode listSelection:
                CollectReadFields(schema, listSelection.ElementSelection, type, read);
                break;

            case ChoiceValueSelectionNode choiceSelection:
                foreach (var branch in choiceSelection.Branches)
                {
                    CollectReadFields(schema, branch, type, read);
                }

                break;
        }
    }

    public static void CollectRequirementFields(
        MutableSchemaDefinition schema,
        IValueSelectionNode requirement,
        ITypeDefinition type,
        HashSet<MutableOutputFieldDefinition> read)
    {
        CollectSelectionSet(ValueSelectionToSelectionSetRewriter.Rewrite([requirement]), type);

        void CollectSelectionSet(SelectionSetNode selectionSet, ITypeDefinition currentType)
        {
            foreach (var selection in selectionSet.Selections)
            {
                switch (selection)
                {
                    case FieldNode fieldNode
                        when currentType is MutableComplexTypeDefinition complexType
                        && complexType.Fields.TryGetField(fieldNode.Name.Value, out var field):
                        read.Add(field);

                        if (fieldNode.SelectionSet is { } nested)
                        {
                            CollectSelectionSet(nested, field.Type.AsTypeDefinition());
                        }

                        break;

                    case InlineFragmentNode { TypeCondition: null } fragment:
                        CollectSelectionSet(fragment.SelectionSet, currentType);
                        break;

                    case InlineFragmentNode { TypeCondition: { } condition } fragment
                        when schema.Types.TryGetType(condition.Name.Value, out var castType):
                        CollectSelectionSet(fragment.SelectionSet, castType);
                        break;
                }
            }
        }
    }

    private static void CollectProvidedFields(
        MutableSchemaDefinition schema,
        IValueSelectionNode selectionMap,
        ITypeDefinition type,
        ConnectorProvidedField? parent,
        List<ConnectorProvidedField> provided)
    {
        switch (selectionMap)
        {
            case ObjectValueSelectionNode objectSelection:
                foreach (var fieldSelection in objectSelection.Fields)
                {
                    CollectProvidedField(fieldSelection.Name.Value, fieldSelection.ValueSelection);
                }

                break;

            case { } when FindOrderedMerge(selectionMap) is { } merge:
                foreach (var argument in merge.Arguments)
                {
                    if (argument is FunctionArgumentObjectNode { Fields: [var field] })
                    {
                        CollectProvidedField(
                            field.Name.Value, GetContributionSelection(field.Value));
                    }
                    else if (argument is FunctionArgumentListNode spread
                        && spread.Items is [IValueSelectionNode, LiteralValueSelectionNode hint]
                        && hint.Value is ListValueNode keys
                        && keys.Items.All(key => key is StringValueNode))
                    {
                        foreach (var key in keys.Items.Cast<StringValueNode>())
                        {
                            CollectProvidedField(key.Value, null);
                        }
                    }
                }

                break;

            case FunctionCallNode
            {
                Name.Value: "fusion__apollo_merge",
                Receiver: LiteralValueSelectionNode { Value: BooleanValueNode }
            } perKeyMerge:
                foreach (var argument in perKeyMerge.Arguments)
                {
                    if (GetContributionSelection(argument) is { } contribution)
                    {
                        CollectProvidedFields(schema, contribution, type, parent, provided);
                    }
                }

                break;

            // Only reserved functions wrap an object that composition itself generated.
            case { } when IsApolloCall(selectionMap)
                && GetContributionSelection(selectionMap) is { } wrapped
                && !ReferenceEquals(wrapped, selectionMap):
                CollectProvidedFields(schema, wrapped, type, parent, provided);
                break;

            case PathObjectValueSelectionNode pathObjectSelection:
                CollectProvidedFields(schema, pathObjectSelection.ObjectValueSelection, type, parent, provided);
                break;

            case PathListValueSelectionNode pathListSelection:
                CollectProvidedFields(schema, pathListSelection.ListValueSelection, type, parent, provided);
                break;

            case ListValueSelectionNode listSelection:
                CollectProvidedFields(schema, listSelection.ElementSelection, type, parent, provided);
                break;

            case ChoiceValueSelectionNode choiceSelection:
                foreach (var branch in choiceSelection.Branches)
                {
                    CollectProvidedFields(schema, branch, type, parent, provided);
                }

                break;

            case CoalesceValueSelectionNode coalesce:
                foreach (var branch in coalesce.Branches)
                {
                    CollectProvidedFields(schema, branch, type, parent, provided);
                }

                break;

            case FunctionCallObjectValueSelectionNode callObject:
                CollectProvidedFields(
                    schema,
                    callObject.ObjectValueSelection,
                    type,
                    parent,
                    provided);
                break;

            case FunctionCallListValueSelectionNode callList:
                CollectProvidedFields(schema, callList.ListValueSelection, type, parent, provided);
                break;
        }

        void CollectProvidedField(string name, IValueSelectionNode? valueSelection)
        {
            foreach (var declaringType in GetTypesWithFields(schema, type))
            {
                if (!declaringType.Fields.TryGetField(name, out var field))
                {
                    continue;
                }

                var providedField = new ConnectorProvidedField(type, declaringType, field, parent);
                provided.Add(providedField);

                if (valueSelection is not null)
                {
                    CollectProvidedFields(
                        schema,
                        valueSelection,
                        field.Type.AsTypeDefinition(),
                        providedField,
                        provided);
                }
            }
        }
    }

    private static FunctionCallNode? FindOrderedMerge(IValueSelectionNode selection)
        => selection switch
        {
            FunctionCallNode
            {
                Name.Value: "fusion__apollo_merge",
                Receiver: LiteralValueSelectionNode
                { Value: ObjectValueNode { Fields.IsEmpty: true } }
            } merge => merge,
            FunctionCallNode
            {
                Name.Value: "fusion__apollo_project", Arguments: [LambdaNode lambda]
            } => FindOrderedMerge(lambda.Body),
            FunctionCallListValueSelectionNode
            {
                Receiver: FunctionCallNode
                { Name.Value: "fusion__apollo_as_list", Arguments.IsEmpty: true }
            } list => FindOrderedMerge(list.ListValueSelection),
            ListValueSelectionNode list => FindOrderedMerge(list.ElementSelection),
            _ => null
        };

    private static bool IsApolloCall(IValueSelectionNode selection)
        => selection switch
        {
            FunctionCallNode call
                => call.Name.Value.StartsWith("fusion__apollo_", StringComparison.Ordinal),
            FunctionCallObjectValueSelectionNode { Receiver: var receiver }
                => IsApolloCall(receiver),
            FunctionCallListValueSelectionNode { Receiver: var receiver }
                => IsApolloCall(receiver),
            _ => false
        };

    private static IValueSelectionNode? GetContributionSelection(IFunctionArgumentNode value)
        => value switch
        {
            FunctionCallNode
            {
                Name.Value: "fusion__apollo_ungroup",
                Arguments.IsEmpty: true,
                Receiver: FunctionCallListValueSelectionNode
                {
                    Receiver: FunctionCallNode
                    { Name.Value: "fusion__apollo_group", Arguments.IsEmpty: true },
                    ListValueSelection.ElementSelection: ObjectValueSelectionNode
                    {
                        Fields: [{ Name.Value: "value", ValueSelection: { } grouped }]
                    }
                }
            } => GetContributionSelection(grouped),
            FunctionCallNode
            {
                Name.Value: "fusion__apollo_project",
                Arguments: [LambdaNode lambda]
            } => GetContributionSelection(lambda.Body),
            FunctionCallObjectValueSelectionNode obj => obj.ObjectValueSelection,
            FunctionCallListValueSelectionNode list => list.ListValueSelection,
            IValueSelectionNode selection => selection,
            _ => null
        };

    private static ITypeDefinition? CollectPath(
        MutableSchemaDefinition schema,
        PathNode path,
        ITypeDefinition type,
        HashSet<MutableOutputFieldDefinition> read)
    {
        if (path.ContextName is not null)
        {
            return null;
        }

        if (path.TypeName is { } typeName)
        {
            if (!schema.Types.TryGetType(typeName.Value, out var castType))
            {
                return null;
            }

            type = castType;
        }

        return CollectSegment(schema, path.PathSegment, type, read);
    }

    private static ITypeDefinition? CollectSegment(
        MutableSchemaDefinition schema,
        PathSegmentNode segment,
        ITypeDefinition type,
        HashSet<MutableOutputFieldDefinition> read)
    {
        if (type is not MutableComplexTypeDefinition complexType
            || !complexType.Fields.TryGetField(segment.FieldName.Value, out var field))
        {
            return null;
        }

        read.Add(field);

        var fieldType = field.Type.AsTypeDefinition();

        if (segment.TypeName is { } typeName)
        {
            if (!schema.Types.TryGetType(typeName.Value, out var castType))
            {
                return null;
            }

            fieldType = castType;
        }

        return segment.PathSegment is { } next
            ? CollectSegment(schema, next, fieldType, read)
            : fieldType;
    }

    private static IEnumerable<MutableComplexTypeDefinition> GetTypesWithFields(
        MutableSchemaDefinition schema,
        ITypeDefinition type)
    {
        switch (type)
        {
            case MutableObjectTypeDefinition objectType:
                yield return objectType;
                break;

            case MutableInterfaceTypeDefinition interfaceType:
                yield return interfaceType;

                foreach (var implementingType in schema.Types.OfType<MutableComplexTypeDefinition>())
                {
                    if (implementingType.IsImplementing(interfaceType.Name))
                    {
                        yield return implementingType;
                    }
                }

                break;

            case MutableUnionTypeDefinition unionType:
                foreach (var memberType in unionType.Types)
                {
                    yield return memberType;
                }

                break;
        }
    }
}
