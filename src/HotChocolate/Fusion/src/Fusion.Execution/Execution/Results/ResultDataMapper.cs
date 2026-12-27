using System.Text.Json;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Language;
using HotChocolate.Types;
using JsonWriter = HotChocolate.Text.Json.JsonWriter;

namespace HotChocolate.Fusion.Execution.Results;

internal static class ResultDataMapper
{
    /// <summary>
    /// Maps a value selection from the composite result and writes it directly as JSON.
    /// Returns <c>true</c> if the value was written, and <c>false</c> if
    /// <see cref="Map"/> reports anything other than <see cref="RequirementMapResult.Mapped"/>.
    /// </summary>
    public static bool TryMap(
        CompositeResultElement result,
        IValueSelectionNode valueSelection,
        ITypeNode type,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        JsonWriter writer)
        => Map(result, valueSelection, type, schema, contextRoots, internalAlias, writer)
            is RequirementMapResult.Mapped;

    /// <summary>
    /// Maps a value selection from the composite result and writes it to <paramref name="writer"/>, or
    /// only classifies it when <paramref name="writer"/> is <c>null</c>; a nullable <paramref name="type"/>
    /// receives <c>null</c> when no alternative accepts the element that sets a typed context reference.
    /// Whatever was written is incomplete unless the result is <see cref="RequirementMapResult.Mapped"/>,
    /// and the parts are combined as <see cref="Combine"/> does.
    /// </summary>
    public static RequirementMapResult Map(
        CompositeResultElement result,
        IValueSelectionNode valueSelection,
        ITypeNode type,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        JsonWriter? writer)
    {
        if (!contextRoots.IsEmpty && !Applies(valueSelection, schema, contextRoots))
        {
            if (IsNonNullPosition(type))
            {
                return RequirementMapResult.TypeNotApplicable;
            }

            writer?.WriteNullValue();
            return RequirementMapResult.Mapped;
        }

        return Visit(valueSelection, result, type, schema, contextRoots, internalAlias, writer);
    }

    /// <summary>
    /// Combines the results of two parts of one requirement or element. A part that is not applicable
    /// outweighs a part that is <see cref="RequirementMapResult.TypeNotApplicable"/>, which outweighs a
    /// missing value.
    /// </summary>
    public static RequirementMapResult Combine(RequirementMapResult first, RequirementMapResult second)
    {
        if (first is RequirementMapResult.NotApplicable || second is RequirementMapResult.NotApplicable)
        {
            return RequirementMapResult.NotApplicable;
        }

        if (first is RequirementMapResult.TypeNotApplicable || second is RequirementMapResult.TypeNotApplicable)
        {
            return RequirementMapResult.TypeNotApplicable;
        }

        return first is RequirementMapResult.Missing ? first : second;
    }

    private static bool Applies(
        IValueSelectionNode node,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots)
    {
        switch (node)
        {
            case ChoiceValueSelectionNode choice:
                foreach (var branch in choice.Branches)
                {
                    if (Applies(branch, schema, contextRoots))
                    {
                        return true;
                    }
                }

                return false;

            case PathNode path:
                return Applies(path, schema, contextRoots);

            case ObjectValueSelectionNode objectValue:
                return Applies(objectValue, schema, contextRoots);

            case PathObjectValueSelectionNode pathObject:
                return Applies(pathObject.Path, schema, contextRoots)
                    && Applies(pathObject.ObjectValueSelection, schema, contextRoots);

            case PathListValueSelectionNode pathList:
                return Applies(pathList.Path, schema, contextRoots)
                    && Applies(pathList.ListValueSelection.ElementSelection, schema, contextRoots);

            default:
                return true;
        }
    }

    private static bool Applies(
        ObjectValueSelectionNode node,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots)
    {
        foreach (var field in node.Fields)
        {
            if (field.ValueSelection is not null
                && !Applies(field.ValueSelection, schema, contextRoots))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Applies(
        PathNode path,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots)
    {
        if (path.ContextName is null || path.TypeName is null)
        {
            return true;
        }

        if (!TryGetContextRoot(contextRoots, path.ContextName.Value, out var root)
            || root.ValueKind is not JsonValueKind.Object)
        {
            return true;
        }

        var type = schema.Types.GetType<IOutputTypeDefinition>(path.TypeName.Value);
        return type.IsAssignableFrom(root.AssertSelectionSet().Type);
    }

    private static RequirementMapResult Visit(
        IValueSelectionNode node,
        CompositeResultElement result,
        ITypeNode? type,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        JsonWriter? writer)
    {
        switch (node)
        {
            case ChoiceValueSelectionNode choice:
                return VisitChoice(choice, result, type, schema, contextRoots, internalAlias, writer);

            case PathNode path:
                return VisitPath(path, result, type, schema, contextRoots, internalAlias, writer);

            case ObjectValueSelectionNode objectValue:
                return VisitObject(objectValue, result, schema, contextRoots, internalAlias, writer);

            case PathObjectValueSelectionNode pathObject:
                return VisitPathObject(pathObject, result, type, schema, contextRoots, internalAlias, writer);

            case PathListValueSelectionNode pathList:
                return VisitPathList(pathList, result, type, schema, contextRoots, internalAlias, writer);

            default:
                throw new NotSupportedException("Unknown value selection node type.");
        }
    }

    private static RequirementMapResult VisitChoice(
        ChoiceValueSelectionNode node,
        CompositeResultElement result,
        ITypeNode? type,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        JsonWriter? writer)
    {
        // A branch that does not apply leaves the choice to the next one, so the choice is only
        // missing a value when no branch maps and one of them is missing a value. It is only
        // not applicable because of a type condition when every branch is.
        var choiceResult = RequirementMapResult.TypeNotApplicable;

        foreach (var branch in node.Branches)
        {
            var branchResult = Visit(branch, result, type, schema, contextRoots, internalAlias, writer);

            if (branchResult is RequirementMapResult.Mapped)
            {
                return branchResult;
            }

            if (branchResult is RequirementMapResult.Missing
                || (branchResult is RequirementMapResult.NotApplicable
                    && choiceResult is RequirementMapResult.TypeNotApplicable))
            {
                choiceResult = branchResult;
            }
        }

        return choiceResult;
    }

    private static RequirementMapResult VisitPath(
        PathNode node,
        CompositeResultElement result,
        ITypeNode? type,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        JsonWriter? writer)
    {
        var pathResult = ResolvePath(schema, contextRoots, result, node, internalAlias, out var resolved);

        if (pathResult is not RequirementMapResult.Mapped)
        {
            return pathResult;
        }

        var valueKind = resolved.ValueKind;

        if (valueKind is JsonValueKind.Null)
        {
            if (IsNonNullPosition(type))
            {
                return RequirementMapResult.NotApplicable;
            }

            writer?.WriteNullValue();
            return RequirementMapResult.Mapped;
        }

        if (valueKind is JsonValueKind.Array)
        {
            return TryWriteLeafArray(resolved, GetElementType(type), writer)
                ? RequirementMapResult.Mapped
                : RequirementMapResult.NotApplicable;
        }

        if (writer is not null)
        {
            WriteLeafValue(resolved, valueKind, writer);
        }

        return RequirementMapResult.Mapped;
    }

    private static bool TryWriteLeafArray(
        CompositeResultElement array,
        ITypeNode? elementType,
        JsonWriter? writer)
    {
        writer?.WriteStartArray();

        foreach (var item in array.EnumerateArray())
        {
            var itemKind = item.ValueKind;

            if (itemKind is JsonValueKind.Null)
            {
                if (IsNonNullPosition(elementType))
                {
                    return false;
                }

                writer?.WriteNullValue();
            }
            else if (itemKind is JsonValueKind.Array)
            {
                if (!TryWriteLeafArray(item, GetElementType(elementType), writer))
                {
                    return false;
                }
            }
            else if (writer is not null)
            {
                WriteLeafValue(item, itemKind, writer);
            }
        }

        writer?.WriteEndArray();
        return true;
    }

    private static void WriteLeafValue(
        CompositeResultElement value,
        JsonValueKind valueKind,
        JsonWriter writer)
    {
        // A custom scalar can have a JSON object as its runtime value, which
        // only the backing document can serialize.
        if (valueKind is JsonValueKind.Object)
        {
            value.WriteTo(writer);
            return;
        }

        writer.WriteRawValue(value.GetRawValue(includeQuotes: true));
    }

    private static RequirementMapResult VisitObject(
        ObjectValueSelectionNode node,
        CompositeResultElement result,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        JsonWriter? writer)
    {
        if (result.ValueKind is not JsonValueKind.Object)
        {
            throw new InvalidOperationException("Only object results are supported.");
        }

        writer?.WriteStartObject();

        var objectResult = RequirementMapResult.Mapped;

        foreach (var field in node.Fields)
        {
            var fieldInternalAlias =
                internalAlias is not null && node.Fields.Length == 1
                    ? internalAlias
                    : null;

            writer?.WritePropertyName(field.Name.Value);

            RequirementMapResult fieldResult;

            if (field.ValueSelection is null)
            {
                var pathNode = new PathNode(new PathSegmentNode(field.Name));
                fieldResult = VisitPath(pathNode, result, null, schema, contextRoots, fieldInternalAlias, writer);
            }
            else
            {
                fieldResult = Visit(
                    field.ValueSelection,
                    result,
                    null,
                    schema,
                    contextRoots,
                    fieldInternalAlias,
                    writer);
            }

            if (fieldResult is RequirementMapResult.NotApplicable)
            {
                return fieldResult;
            }

            // The remaining fields are only classified, so that a field that is not applicable
            // still rules the object out.
            if (fieldResult is not RequirementMapResult.Mapped)
            {
                objectResult = Combine(objectResult, fieldResult);
                writer = null;
            }
        }

        writer?.WriteEndObject();
        return objectResult;
    }

    private static RequirementMapResult VisitPathObject(
        PathObjectValueSelectionNode node,
        CompositeResultElement result,
        ITypeNode? type,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        JsonWriter? writer)
    {
        var pathResult = ResolvePath(schema, contextRoots, result, node.Path, internalAlias, out var resolved);

        if (pathResult is not RequirementMapResult.Mapped)
        {
            return pathResult;
        }

        var valueKind = resolved.ValueKind;

        if (valueKind is JsonValueKind.Null)
        {
            if (IsNonNullPosition(type))
            {
                return RequirementMapResult.NotApplicable;
            }

            writer?.WriteNullValue();
            return RequirementMapResult.Mapped;
        }

        if (valueKind is not JsonValueKind.Object)
        {
            throw new InvalidOperationException("Only object results are supported.");
        }

        return VisitObject(node.ObjectValueSelection, resolved, schema, contextRoots, internalAlias: null, writer);
    }

    private static RequirementMapResult VisitPathList(
        PathListValueSelectionNode node,
        CompositeResultElement result,
        ITypeNode? type,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        JsonWriter? writer)
    {
        var pathResult = ResolvePath(schema, contextRoots, result, node.Path, internalAlias, out var resolved);

        if (pathResult is not RequirementMapResult.Mapped)
        {
            return pathResult;
        }

        switch (resolved.ValueKind)
        {
            case JsonValueKind.Null:
                if (IsNonNullPosition(type))
                {
                    return RequirementMapResult.NotApplicable;
                }

                writer?.WriteNullValue();
                return RequirementMapResult.Mapped;

            case JsonValueKind.Array:
                return VisitList(node.ListValueSelection, resolved, GetElementType(type), schema, contextRoots, writer);

            default:
                return RequirementMapResult.NotApplicable;
        }
    }

    private static RequirementMapResult VisitList(
        ListValueSelectionNode node,
        CompositeResultElement result,
        ITypeNode? elementType,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        JsonWriter? writer)
    {
        if (result.ValueKind is not JsonValueKind.Array)
        {
            return RequirementMapResult.NotApplicable;
        }

        writer?.WriteStartArray();

        var listResult = RequirementMapResult.Mapped;

        foreach (var item in result.EnumerateArray())
        {
            if (item.ValueKind is JsonValueKind.Null)
            {
                if (IsNonNullPosition(elementType))
                {
                    return RequirementMapResult.NotApplicable;
                }

                writer?.WriteNullValue();
                continue;
            }

            var itemResult = Visit(
                node.ElementSelection,
                item,
                elementType,
                schema,
                contextRoots,
                internalAlias: null,
                writer: writer);

            if (itemResult is RequirementMapResult.NotApplicable)
            {
                return itemResult;
            }

            // The remaining elements are only classified, so that an element that is not
            // applicable still rules the list out.
            if (itemResult is not RequirementMapResult.Mapped)
            {
                listResult = Combine(listResult, itemResult);
                writer = null;
            }
        }

        writer?.WriteEndArray();
        return listResult;
    }

    private static bool IsNonNullPosition(ITypeNode? type)
        => type?.Kind is SyntaxKind.NonNullType;

    private static ITypeNode? GetElementType(ITypeNode? type)
        => type?.IsListType() == true ? type.ElementType() : null;

    private static bool TryGetContextRoot(
        ReadOnlySpan<ContextRootElement> contextRoots,
        string name,
        out CompositeResultElement root)
    {
        foreach (var contextRoot in contextRoots)
        {
            if (contextRoot.Name.Equals(name, StringComparison.Ordinal))
            {
                root = contextRoot.Element;
                return true;
            }
        }

        root = default;
        return false;
    }

    /// <summary>
    /// Resolves <paramref name="path"/> from <paramref name="result"/>. A value that is present but
    /// is not an object where the path goes on is an invalid path and throws.
    /// </summary>
    private static RequirementMapResult ResolvePath(
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        CompositeResultElement result,
        PathNode path,
        string? internalAlias,
        out CompositeResultElement value)
    {
        value = default;

        if (path.ContextName is not null)
        {
            // A context path starts at the element that sets the context. That element is
            // not the entity the requirement is anchored at, so an internal alias of the
            // requirement does not apply to it.
            if (!TryGetContextRoot(contextRoots, path.ContextName.Value, out result))
            {
                return RequirementMapResult.NotApplicable;
            }

            internalAlias = null;
        }

        if (result.ValueKind is not JsonValueKind.Object)
        {
            throw new InvalidOperationException("Only object results are supported.");
        }

        if (path.TypeName is not null)
        {
            var type = schema.Types.GetType<IOutputTypeDefinition>(path.TypeName.Value);

            if (!type.IsAssignableFrom(result.AssertSelectionSet().Type))
            {
                return RequirementMapResult.TypeNotApplicable;
            }
        }

        var currentSegment = path.PathSegment;
        var currentResult = result;
        var currentFieldName = internalAlias ?? currentSegment.FieldName.Value;

        while (true)
        {
            if (!currentResult.TryGetProperty(currentFieldName, out var fieldResult))
            {
                return RequirementMapResult.NotApplicable;
            }

            var fieldResultValueKind = fieldResult.ValueKind;

            // A field that was never written, for instance because its lookup returned no entity,
            // failed or could not be called, has no value for any of the segments below it.
            if (fieldResultValueKind is JsonValueKind.Undefined)
            {
                return fieldResult.IsTypeWithheld
                    ? RequirementMapResult.TypeNotApplicable
                    : RequirementMapResult.Missing;
            }

            if (fieldResultValueKind is JsonValueKind.Null)
            {
                value = fieldResult;
                return RequirementMapResult.Mapped;
            }

            if (currentSegment.TypeName is not null)
            {
                if (fieldResultValueKind is not JsonValueKind.Object)
                {
                    throw new InvalidSelectionMapPathException(path);
                }

                var type = schema.Types.GetType<IOutputTypeDefinition>(currentSegment.TypeName.Value);

                if (!type.IsAssignableFrom(fieldResult.AssertSelectionSet().Type))
                {
                    return RequirementMapResult.TypeNotApplicable;
                }
            }

            if (currentSegment.PathSegment is null)
            {
                value = fieldResult;
                return RequirementMapResult.Mapped;
            }

            if (fieldResultValueKind is not JsonValueKind.Object)
            {
                throw new InvalidSelectionMapPathException(path);
            }

            currentResult = fieldResult;
            currentSegment = currentSegment.PathSegment;
            currentFieldName = currentSegment.FieldName.Value;
        }
    }
}

/// <summary>
/// The element that sets a context name for a requirement.
/// </summary>
/// <param name="Name">
/// The name of the context.
/// </param>
/// <param name="Element">
/// The result element that sets the context.
/// </param>
internal readonly record struct ContextRootElement(string Name, CompositeResultElement Element);
