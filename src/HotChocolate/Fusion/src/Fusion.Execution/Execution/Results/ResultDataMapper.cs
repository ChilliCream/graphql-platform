using System.Text.Json;
using HotChocolate.Fusion.Converters;
using HotChocolate.Fusion.Execution.Nodes;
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
    /// landed in a non-null position of the declared requirement type. A context path
    /// that names no element of <paramref name="contextRoots"/> cannot be resolved.
    /// If no alternative of the selection accepts the type of the element that sets a
    /// typed context reference, a nullable requirement type receives <c>null</c>
    /// and a non-null requirement type cannot be resolved.
    /// </summary>
    public static bool TryMap(
        CompositeResultElement result,
        OperationRequirement requirement,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        JsonWriter writer)
    {
        if (ReferenceEquals(requirement.ReadBindings, OperationRequirement.UnresolvedReadBindings))
        {
            return false;
        }

        var (valueSelection, type) = (requirement.Map, requirement.Type);
        if (!contextRoots.IsEmpty && !Applies(valueSelection, schema, contextRoots))
        {
            if (IsNonNullPosition(type))
            {
                return false;
            }

            writer.WriteNullValue();
            return true;
        }

        return Visit(valueSelection, result, type, schema, contextRoots, requirement.InternalAlias,
            requirement.ReadBindings, writer);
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
            || root.Element.ValueKind is not JsonValueKind.Object)
        {
            return true;
        }

        var type = schema.Types.GetType<IOutputTypeDefinition>(path.TypeName.Value);
        return type.IsAssignableFrom(root.Element.AssertSelectionSet().Type);
    }

    private static bool Visit(
        IValueSelectionNode node,
        CompositeResultElement result,
        ITypeNode? type,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        SelectionSetNode? reads,
        JsonWriter writer)
    {
        switch (node)
        {
            case ChoiceValueSelectionNode choice:
                return VisitChoice(choice, result, type, schema, contextRoots, internalAlias, reads, writer);

            case PathNode path:
                return VisitPath(path, result, type, schema, contextRoots, internalAlias, reads, writer);

            case ObjectValueSelectionNode objectValue:
                return VisitObject(objectValue, result, schema, contextRoots, internalAlias, reads, writer);

            case PathObjectValueSelectionNode pathObject:
                return VisitPathObject(pathObject, result, type, schema, contextRoots, internalAlias, reads, writer);

            case PathListValueSelectionNode pathList:
                return VisitPathList(pathList, result, type, schema, contextRoots, internalAlias, reads, writer);

            default:
                throw new NotSupportedException("Unknown value selection node type.");
        }
    }

    private static bool VisitChoice(
        ChoiceValueSelectionNode node,
        CompositeResultElement result,
        ITypeNode? type,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        SelectionSetNode? reads,
        JsonWriter writer)
    {
        foreach (var branch in node.Branches)
        {
            if (Visit(branch, result, type, schema, contextRoots, internalAlias, reads, writer))
            {
                return true;
            }
        }

        return false;
    }

    private static bool VisitPath(
        PathNode node,
        CompositeResultElement result,
        ITypeNode? type,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        SelectionSetNode? reads,
        JsonWriter writer)
    {
        var resolved = ResolvePath(schema, contextRoots, result, node, internalAlias, ref reads);
        var valueKind = resolved.ValueKind;

        if (valueKind is JsonValueKind.Undefined)
        {
            return false;
        }

        if (valueKind is JsonValueKind.Null)
        {
            if (IsNonNullPosition(type))
            {
                return false;
            }

            writer.WriteNullValue();
            return true;
        }

        if (valueKind is JsonValueKind.Array)
        {
            return TryWriteLeafArray(resolved, GetElementType(type), writer);
        }

        WriteLeafValue(resolved, valueKind, writer);
        return true;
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

    private static bool VisitObject(
        ObjectValueSelectionNode node,
        CompositeResultElement result,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        SelectionSetNode? reads,
        JsonWriter writer)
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

            bool written;

            if (field.ValueSelection is null)
            {
                var pathNode = new PathNode(new PathSegmentNode(null, field.Name, field.Arguments, null, null));
                written = VisitPath(pathNode, result, null, schema, contextRoots, fieldInternalAlias, reads, writer);
            }
            else
            {
                written = Visit(field.ValueSelection, result, null, schema, contextRoots, fieldInternalAlias, reads, writer);
            }

            if (!written)
            {
                return false;
            }
        }

        writer.WriteEndObject();
        return true;
    }

    private static bool VisitPathObject(
        PathObjectValueSelectionNode node,
        CompositeResultElement result,
        ITypeNode? type,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        SelectionSetNode? reads,
        JsonWriter writer)
    {
        var resolved = ResolvePath(schema, contextRoots, result, node.Path, internalAlias, ref reads);
        var valueKind = resolved.ValueKind;

        if (valueKind is JsonValueKind.Undefined)
        {
            return false;
        }

        if (valueKind is JsonValueKind.Null)
        {
            if (IsNonNullPosition(type))
            {
                return false;
            }

            writer.WriteNullValue();
            return true;
        }

        if (valueKind is not JsonValueKind.Object)
        {
            throw new InvalidOperationException("Only object results are supported.");
        }

        return VisitObject(node.ObjectValueSelection, resolved, schema, contextRoots, internalAlias: null, reads, writer);
    }

    private static bool VisitPathList(
        PathListValueSelectionNode node,
        CompositeResultElement result,
        ITypeNode? type,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        string? internalAlias,
        SelectionSetNode? reads,
        JsonWriter writer)
    {
        var resolved = ResolvePath(schema, contextRoots, result, node.Path, internalAlias, ref reads);
        var valueKind = resolved.ValueKind;

        switch (valueKind)
        {
            case JsonValueKind.Undefined:
                return false;

            case JsonValueKind.Null:
                if (IsNonNullPosition(type))
                {
                    return false;
                }

                writer.WriteNullValue();
                return true;

            case JsonValueKind.Array:
                return VisitList(node.ListValueSelection, resolved, GetElementType(type), schema, contextRoots, reads, writer);

            default:
                return false;
        }
    }

    private static bool VisitList(
        ListValueSelectionNode node,
        CompositeResultElement result,
        ITypeNode? elementType,
        ISchemaDefinition schema,
        ReadOnlySpan<ContextRootElement> contextRoots,
        SelectionSetNode? reads,
        JsonWriter writer)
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

            if (!Visit(node.ElementSelection, item, elementType, schema, contextRoots, internalAlias: null, reads, writer))
            {
                return false;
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
        out ContextRootElement root)
    {
        foreach (var contextRoot in contextRoots)
        {
            if (contextRoot.Name.Equals(name, StringComparison.Ordinal))
            {
                root = contextRoot;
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
        ref SelectionSetNode? reads)
    {
        var isContextPath = path.ContextName is not null;
        if (path.ContextName is not null)
        {
            // A context path starts at the element that sets the context. That element is
            // not the entity the requirement is anchored at, so an internal alias of the
            // requirement does not apply to it.
            if (!TryGetContextRoot(contextRoots, path.ContextName.Value, out var root))
            {
                return default;
            }

            result = root.Element;
            reads = root.ReadBindings;
            if (ReferenceEquals(reads, OperationRequirement.UnresolvedReadBindings))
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
                return default;
            }
        }

        var currentSegment = path.PathSegment;
        var currentResult = result;
        var currentValueKind = result.ValueKind;

        while (currentSegment is not null && currentValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined)
        {
            var currentFieldName = internalAlias ?? currentSegment.FieldName.Value;
            if (reads is not null)
            {
                var arguments = FieldSelectionMapValueNodeConverter.Convert(currentSegment.Arguments);
                if (!TryResolveRead(reads, currentSegment.FieldName.Value, arguments,
                    schema, currentResult.AssertSelectionSet().Type, isContextPath, out var read)
                    || read is null)
                {
                    return default;
                }

                currentFieldName = read.Alias?.Value ?? read.Name.Value;
                reads = read.SelectionSet;
            }

            internalAlias = null;
            if (!currentResult.TryGetProperty(currentFieldName, out var fieldResult))
            {
                return default;
            }

            var fieldResultValueKind = fieldResult.ValueKind;

            if (fieldResultValueKind is JsonValueKind.Null)
            {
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
                    return default;
                }

                currentSegment = currentSegment.PathSegment;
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
                continue;
            }

            return fieldResult;
        }

        return currentResult;
    }

    private static bool TryResolveRead(
        SelectionSetNode reads,
        string name,
        IReadOnlyList<HotChocolate.Language.ArgumentNode> arguments,
        ISchemaDefinition schema,
        IComplexTypeDefinition runtimeType,
        bool isContextPath,
        out FieldNode? match)
    {
        match = null;
        foreach (var selection in reads.Selections)
        {
            FieldNode? candidate = null;
            if (selection is FieldNode field)
            {
                if ((field.Name.Value == name && OperationRequirement.HaveSameArguments(arguments, field.Arguments))
                    || (isContextPath && arguments.Count == 0 && field.Alias?.Value == name))
                {
                    candidate = field;
                }
            }
            else if (selection is InlineFragmentNode fragment
                && (fragment.TypeCondition is null || schema.Types
                    .GetType<IOutputTypeDefinition>(fragment.TypeCondition.Name.Value).IsAssignableFrom(runtimeType)))
            {
                if (!TryResolveRead(fragment.SelectionSet, name, arguments, schema, runtimeType, isContextPath, out candidate))
                {
                    return false;
                }
            }

            if (candidate is not null)
            {
                if (match is not null && !SyntaxComparer.BySyntax.Equals(match, candidate))
                {
                    return false;
                }

                match = candidate;
            }
        }

        return true;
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
/// <param name="ReadBindings">
/// The requirement reads bound at this context root.
/// </param>
internal readonly record struct ContextRootElement(
    string Name, CompositeResultElement Element, SelectionSetNode? ReadBindings);
