using System.Diagnostics.CodeAnalysis;
using HotChocolate.Fusion.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;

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
    /// <returns>
    /// <c>true</c> when the text is a valid selection map; otherwise, <c>false</c>.
    /// </returns>
    public static bool TryParse(string text, [NotNullWhen(true)] out IValueSelectionNode? selectionMap)
    {
        try
        {
            selectionMap = FieldSelectionMapParser.Parse(text);
            return true;
        }
        catch (FieldSelectionMapSyntaxException)
        {
            selectionMap = null;
            return false;
        }
    }

    /// <summary>
    /// Collects the fields that the output shape of a selection map provides on the given type.
    /// For an abstract type, the fields of its possible types are included.
    /// </summary>
    /// <param name="schema">
    /// The schema that declares the types.
    /// </param>
    /// <param name="selectionMap">
    /// The selection map of a connector.
    /// </param>
    /// <param name="type">
    /// The type that the connected field returns.
    /// </param>
    /// <param name="provided">
    /// The collection that receives each provided field once, in the order it is found.
    /// </param>
    public static void CollectProvidedFields(
        MutableSchemaDefinition schema,
        IValueSelectionNode selectionMap,
        ITypeDefinition type,
        List<MutableOutputFieldDefinition> provided)
    {
        switch (selectionMap)
        {
            case ObjectValueSelectionNode objectSelection:
                foreach (var fieldSelection in objectSelection.Fields)
                {
                    foreach (var declaringType in GetTypesWithFields(schema, type))
                    {
                        if (!declaringType.Fields.TryGetField(fieldSelection.Name.Value, out var field))
                        {
                            continue;
                        }

                        if (!provided.Contains(field))
                        {
                            provided.Add(field);
                        }

                        if (fieldSelection.ValueSelection is { } valueSelection)
                        {
                            CollectProvidedFields(schema, valueSelection, field.Type.AsTypeDefinition(), provided);
                        }
                    }
                }

                break;

            case PathObjectValueSelectionNode pathObjectSelection:
                CollectProvidedFields(schema, pathObjectSelection.ObjectValueSelection, type, provided);
                break;

            case PathListValueSelectionNode pathListSelection:
                CollectProvidedFields(schema, pathListSelection.ListValueSelection, type, provided);
                break;

            case ListValueSelectionNode listSelection:
                CollectProvidedFields(schema, listSelection.ElementSelection, type, provided);
                break;

            case ChoiceValueSelectionNode choiceSelection:
                foreach (var branch in choiceSelection.Branches)
                {
                    CollectProvidedFields(schema, branch, type, provided);
                }

                break;
        }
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
                            new PathSegmentNode(null, fieldSelection.Name, fieldSelection.Arguments, null, null),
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
