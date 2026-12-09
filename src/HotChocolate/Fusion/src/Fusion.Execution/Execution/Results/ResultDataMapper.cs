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
    /// Returns <c>true</c> if the value was written successfully, <c>false</c> if the
    /// value could not be resolved (undefined/null for required paths) or a null value
    /// landed in a non-null position of the declared requirement type. A selection that
    /// <see cref="Map"/> reports as absent is written as <c>null</c>.
    /// </summary>
    public static bool TryMap(
        CompositeResultElement result,
        IValueSelectionNode valueSelection,
        ITypeNode type,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        JsonWriter writer)
    {
        switch (MapCore(result, valueSelection, type, schema, contextRoots, internalAlias, writer, false))
        {
            case ResultMapOutcome.Written:
                return true;

            case ResultMapOutcome.Absent:
                writer.WriteNullValue();
                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// Maps a value selection from the composite result and writes it directly as JSON.
    /// A context path that names no element of <paramref name="contextRoots"/> cannot be
    /// resolved. A nullable <paramref name="type"/> whose selection reaches no value, because
    /// no alternative of the selection accepts the type of the element that sets a typed
    /// context reference or because a segment before the last one is <c>null</c>, is reported
    /// as absent and nothing is written. A non-null <paramref name="type"/> in that case cannot
    /// be resolved.
    /// </summary>
    public static ResultMapOutcome Map(
        CompositeResultElement result,
        IValueSelectionNode valueSelection,
        ITypeNode type,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        JsonWriter writer)
        => MapCore(result, valueSelection, type, schema, contextRoots, internalAlias, writer, true);

    private static ResultMapOutcome MapCore(
        CompositeResultElement result,
        IValueSelectionNode valueSelection,
        ITypeNode type,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        JsonWriter writer,
        bool omitTypeMismatch)
    {
        if (!contextRoots.IsEmpty && !Applies(valueSelection, schema, contextRoots))
        {
            return IsNonNullPosition(type) ? ResultMapOutcome.Missing : ResultMapOutcome.Absent;
        }

        return Visit(valueSelection, result, type, schema, contextRoots, internalAlias, writer, omitTypeMismatch);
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

    private static ResultMapOutcome Visit(
        IValueSelectionNode node,
        CompositeResultElement result,
        ITypeNode? type,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        JsonWriter writer,
        bool omitTypeMismatch)
    {
        switch (node)
        {
            case ChoiceValueSelectionNode choice:
                return VisitChoice(choice, result, type, schema, contextRoots, internalAlias, writer, omitTypeMismatch);

            case PathNode path:
                return VisitPath(path, result, type, schema, contextRoots, internalAlias, writer, omitTypeMismatch);

            case ObjectValueSelectionNode objectValue:
                return VisitObject(objectValue, result, schema, contextRoots, internalAlias, writer, omitTypeMismatch);

            case PathObjectValueSelectionNode pathObject:
                return VisitPathObject(pathObject, result, type, schema, contextRoots, internalAlias, writer, omitTypeMismatch);

            case PathListValueSelectionNode pathList:
                return VisitPathList(pathList, result, type, schema, contextRoots, internalAlias, writer, omitTypeMismatch);

            default:
                throw new NotSupportedException("Unknown value selection node type.");
        }
    }

    private static ResultMapOutcome VisitChoice(
        ChoiceValueSelectionNode node,
        CompositeResultElement result,
        ITypeNode? type,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        JsonWriter writer,
        bool omitTypeMismatch)
    {
        var sawAbsent = false;
        var sawMissing = false;

        foreach (var branch in node.Branches)
        {
            var outcome = Visit(branch, result, type, schema, contextRoots, internalAlias, writer, omitTypeMismatch);

            if (outcome is ResultMapOutcome.Written)
            {
                return outcome;
            }

            sawAbsent |= outcome is ResultMapOutcome.Absent;
            sawMissing |= outcome is ResultMapOutcome.Missing;
        }

        return sawAbsent && !sawMissing ? ResultMapOutcome.Absent : ResultMapOutcome.Missing;
    }

    private static ResultMapOutcome VisitPath(
        PathNode node,
        CompositeResultElement result,
        ITypeNode? type,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        JsonWriter writer,
        bool omitTypeMismatch)
    {
        var resolved = ResolvePath(schema, contextRoots, result, node, internalAlias, out var intermediateNull, out var typeMismatch);
        if (typeMismatch)
        {
            return !omitTypeMismatch || contextRoots.IsEmpty || IsNonNullPosition(type)
                ? ResultMapOutcome.Missing
                : ResultMapOutcome.Absent;
        }

        var valueKind = resolved.ValueKind;

        if (valueKind is JsonValueKind.Undefined)
        {
            return ResultMapOutcome.Missing;
        }

        if (valueKind is JsonValueKind.Null)
        {
            return WriteNull(type, intermediateNull && omitTypeMismatch, writer);
        }

        if (valueKind is JsonValueKind.Array)
        {
            return TryWriteLeafArray(resolved, GetElementType(type), writer)
                ? ResultMapOutcome.Written
                : ResultMapOutcome.Missing;
        }

        WriteLeafValue(resolved, valueKind, writer);
        return ResultMapOutcome.Written;
    }

    private static ResultMapOutcome WriteNull(ITypeNode? type, bool intermediateNull, JsonWriter writer)
    {
        if (IsNonNullPosition(type))
        {
            return ResultMapOutcome.Missing;
        }

        if (intermediateNull)
        {
            return ResultMapOutcome.Absent;
        }

        writer.WriteNullValue();
        return ResultMapOutcome.Written;
    }

    private static bool TryWriteLeafArray(
        CompositeResultElement array,
        ITypeNode? elementType,
        JsonWriter writer)
    {
        writer.WriteStartArray();

        foreach (var item in array.EnumerateArray())
        {
            var itemKind = item.ValueKind;

            if (itemKind is JsonValueKind.Null)
            {
                if (IsNonNullPosition(elementType))
                {
                    return false;
                }

                writer.WriteNullValue();
            }
            else if (itemKind is JsonValueKind.Array)
            {
                if (!TryWriteLeafArray(item, GetElementType(elementType), writer))
                {
                    return false;
                }
            }
            else
            {
                WriteLeafValue(item, itemKind, writer);
            }
        }

        writer.WriteEndArray();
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

    private static ResultMapOutcome VisitObject(
        ObjectValueSelectionNode node,
        CompositeResultElement result,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        JsonWriter writer,
        bool omitTypeMismatch)
    {
        if (result.ValueKind is not JsonValueKind.Object)
        {
            throw new InvalidOperationException("Only object results are supported.");
        }

        writer.WriteStartObject();

        foreach (var field in node.Fields)
        {
            var fieldInternalAlias =
                internalAlias is not null && node.Fields.Length == 1
                    ? internalAlias
                    : null;

            writer.WritePropertyName(field.Name.Value);

            ResultMapOutcome outcome;

            if (field.ValueSelection is null)
            {
                var pathNode = new PathNode(new PathSegmentNode(field.Name));
                outcome = VisitPath(pathNode, result, null, schema, contextRoots, fieldInternalAlias, writer, omitTypeMismatch);
            }
            else
            {
                outcome = Visit(field.ValueSelection, result, null, schema, contextRoots, fieldInternalAlias, writer, omitTypeMismatch);
            }

            if (outcome is ResultMapOutcome.Missing)
            {
                return ResultMapOutcome.Missing;
            }

            if (outcome is ResultMapOutcome.Absent)
            {
                writer.WriteNullValue();
            }
        }

        writer.WriteEndObject();
        return ResultMapOutcome.Written;
    }

    private static ResultMapOutcome VisitPathObject(
        PathObjectValueSelectionNode node,
        CompositeResultElement result,
        ITypeNode? type,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        JsonWriter writer,
        bool omitTypeMismatch)
    {
        var resolved = ResolvePath(schema, contextRoots, result, node.Path, internalAlias, out var intermediateNull, out var typeMismatch);
        if (typeMismatch)
        {
            return !omitTypeMismatch || contextRoots.IsEmpty || IsNonNullPosition(type)
                ? ResultMapOutcome.Missing
                : ResultMapOutcome.Absent;
        }

        var valueKind = resolved.ValueKind;

        if (valueKind is JsonValueKind.Undefined)
        {
            return ResultMapOutcome.Missing;
        }

        if (valueKind is JsonValueKind.Null)
        {
            return WriteNull(type, intermediateNull && omitTypeMismatch, writer);
        }

        if (valueKind is not JsonValueKind.Object)
        {
            throw new InvalidOperationException("Only object results are supported.");
        }

        return VisitObject(node.ObjectValueSelection, resolved, schema, contextRoots, internalAlias: null, writer: writer, omitTypeMismatch);
    }

    private static ResultMapOutcome VisitPathList(
        PathListValueSelectionNode node,
        CompositeResultElement result,
        ITypeNode? type,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        JsonWriter writer,
        bool omitTypeMismatch)
    {
        var resolved = ResolvePath(schema, contextRoots, result, node.Path, internalAlias, out var intermediateNull, out var typeMismatch);
        if (typeMismatch)
        {
            return !omitTypeMismatch || contextRoots.IsEmpty || IsNonNullPosition(type)
                ? ResultMapOutcome.Missing
                : ResultMapOutcome.Absent;
        }

        var valueKind = resolved.ValueKind;

        switch (valueKind)
        {
            case JsonValueKind.Null:
                return WriteNull(type, intermediateNull && omitTypeMismatch, writer);

            case JsonValueKind.Array:
                return VisitList(node.ListValueSelection, resolved, GetElementType(type), schema, contextRoots, writer, omitTypeMismatch)
                    ? ResultMapOutcome.Written
                    : ResultMapOutcome.Missing;

            default:
                return ResultMapOutcome.Missing;
        }
    }

    private static bool VisitList(
        ListValueSelectionNode node,
        CompositeResultElement result,
        ITypeNode? elementType,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        JsonWriter writer,
        bool omitTypeMismatch)
    {
        if (result.ValueKind is not JsonValueKind.Array)
        {
            return false;
        }

        writer.WriteStartArray();

        foreach (var item in result.EnumerateArray())
        {
            if (item.ValueKind is JsonValueKind.Null)
            {
                if (IsNonNullPosition(elementType))
                {
                    return false;
                }

                writer.WriteNullValue();
                continue;
            }

            var outcome = Visit(node.ElementSelection, item, elementType, schema, contextRoots, internalAlias: null, writer: writer, omitTypeMismatch);

            if (outcome is ResultMapOutcome.Missing)
            {
                return false;
            }

            if (outcome is ResultMapOutcome.Absent)
            {
                writer.WriteNullValue();
            }
        }

        writer.WriteEndArray();
        return true;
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

    private static CompositeResultElement ResolvePath(
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        CompositeResultElement result,
        PathNode path,
        string? internalAlias,
        out bool intermediateNull,
        out bool typeMismatch)
    {
        intermediateNull = false;
        typeMismatch = false;

        if (path.ContextName is not null)
        {
            // A context path starts at the element that sets the context. That element is
            // not the entity the requirement is anchored at, so an internal alias of the
            // requirement does not apply to it.
            if (!TryGetContextRoot(contextRoots, path.ContextName.Value, out result))
            {
                return default;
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
                typeMismatch = true;
                return default;
            }
        }

        var currentSegment = path.PathSegment;
        var currentResult = result;
        var currentValueKind = result.ValueKind;
        var currentFieldName = internalAlias ?? currentSegment.FieldName.Value;

        while (currentSegment is not null && currentValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined)
        {
            if (!currentResult.TryGetProperty(currentFieldName, out var fieldResult))
            {
                return default;
            }

            var fieldResultValueKind = fieldResult.ValueKind;

            if (fieldResultValueKind is JsonValueKind.Null)
            {
                intermediateNull = currentSegment.PathSegment is not null;
                return fieldResult;
            }

            if (currentSegment.TypeName is not null)
            {
                if (fieldResultValueKind is not JsonValueKind.Object)
                {
                    throw new InvalidSelectionMapPathException(path);
                }

                currentResult = fieldResult;
                currentValueKind = fieldResultValueKind;

                var type = schema.Types.GetType<IOutputTypeDefinition>(currentSegment.TypeName.Value);

                if (!type.IsAssignableFrom(currentResult.AssertSelectionSet().Type))
                {
                    typeMismatch = true;
                    return default;
                }

                currentSegment = currentSegment.PathSegment;
                if (currentSegment is not null)
                {
                    currentFieldName = currentSegment.FieldName.Value;
                }
                continue;
            }

            if (currentSegment.PathSegment is not null)
            {
                if (fieldResultValueKind is not JsonValueKind.Object)
                {
                    throw new InvalidSelectionMapPathException(path);
                }

                currentResult = fieldResult;
                currentSegment = currentSegment.PathSegment;
                if (currentSegment is not null)
                {
                    currentFieldName = currentSegment.FieldName.Value;
                }
                continue;
            }

            return fieldResult;
        }

        return currentResult;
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

/// <summary>
/// The outcome of mapping the value of a requirement.
/// </summary>
internal enum ResultMapOutcome
{
    /// <summary>
    /// The value was written.
    /// </summary>
    Written,

    /// <summary>
    /// The selection reaches no value of a nullable type and nothing was written.
    /// </summary>
    Absent,

    /// <summary>
    /// The value cannot be resolved.
    /// </summary>
    Missing
}
