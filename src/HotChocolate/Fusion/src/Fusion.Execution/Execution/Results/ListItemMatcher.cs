using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Execution.Results;

/// <summary>
/// Matches the items of a list that is written a second time to the items written already, by the key of their
/// type. A key is a lookup whose requirements are plain fields, each read from any selection of the field.
/// </summary>
internal static class ListItemMatcher
{
    private static readonly ConditionalWeakTable<SelectionSet, Selection[][][]> s_keys = [];

    /// <summary>
    /// Gets the selection set of a target item, or <c>null</c> when the item is not an object.
    /// </summary>
    public static SelectionSet? GetSelectionSet(CompositeResultElement item, out CompositeObjectContext targetItem)
    {
        if (item.ValueKind is JsonValueKind.Object
            && item.TryGetObjectContext(out targetItem)
            && targetItem.HasSelectionProperties)
        {
            return targetItem.SelectionSet;
        }

        targetItem = default;
        return null;
    }

    /// <summary>
    /// Gets the first key of the items of <paramref name="selectionSet"/> whose fields the target item and the
    /// source item both have, or <c>null</c>.
    /// </summary>
    public static Selection[][]? GetSharedKey(
        FusionSchemaDefinition schema,
        SelectionSet selectionSet,
        CompositeObjectContext targetItem,
        SourceResultElementSnapshot sourceItem,
        ResultSelectionSet? resultSelectionSet)
    {
        var keys = s_keys.GetOrAdd(selectionSet, static (set, schema) => CreateKeys(schema, set), schema);

        foreach (var key in keys)
        {
            _ = HasSameKey(targetItem, sourceItem, key, resultSelectionSet, out var hasFields);

            if (hasFields)
            {
                return key;
            }
        }

        return null;
    }

    /// <summary>
    /// Gets whether the target item and the source item have the same value for <paramref name="key"/>, or both
    /// have none, and whether both items have its fields.
    /// </summary>
    public static bool HasSameKey(
        CompositeObjectContext targetItem,
        SourceResultElementSnapshot sourceItem,
        Selection[][] key,
        ResultSelectionSet? resultSelectionSet,
        out bool hasFields)
    {
        var hasTargetKey = true;
        var hasSourceKey = true;
        var isEqual = true;
        hasFields = true;

        foreach (var field in key)
        {
            var hasTargetValue = TryGetValue(targetItem, field, out var hasTargetField, out var targetValue);
            var hasSourceValue = TryGetValue(
                sourceItem, field, resultSelectionSet, out var hasSourceField, out var sourceValue);
            hasTargetKey &= hasTargetValue;
            hasSourceKey &= hasSourceValue;
            hasFields &= hasTargetField && hasSourceField;
            isEqual &= !(hasTargetValue && hasSourceValue) || targetValue.SequenceEqual(sourceValue);
        }

        return hasTargetKey == hasSourceKey && (!hasSourceKey || isEqual);
    }

    /// <summary>
    /// Gets the index of the target item of each source item in a pooled buffer, or <c>null</c> when each
    /// source item goes to the target item at its own index. The n-th source item with a key goes to the n-th
    /// target item with that key, and the items without a partner go to the items left over, in their order.
    /// </summary>
    public static int[]? Match(
        ValueCompletion completion,
        FusionSchemaDefinition schema,
        SourceResultElementSnapshot source,
        CompositeResultElement target,
        Selection selection,
        bool isOpaque,
        ResultSelectionSet? resultSelectionSet)
    {
        var length = target.GetArrayLength();
        var heads = ArrayPool<int>.Shared.Rent(length);
        var next = ArrayPool<int>.Shared.Rent(length);
        var targetOrder = ArrayPool<int>.Shared.Rent(length);
        var keys = new Dictionary<SelectionSet, Selection[][]?>();
        var isMoved = false;

        try
        {
            // The key of an item type is chosen from the first source item and the first target item of the type.
            var sourceItems = source.EnumerateElementSnapshots();

            while (sourceItems.MoveNext())
            {
                if (completion.GetItemSelectionSet(sourceItems.Current, selection, isOpaque) is { } selectionSet
                    && keys.TryAdd(selectionSet, null))
                {
                    for (var j = 0; j < length; j++)
                    {
                        if (ReferenceEquals(GetSelectionSet(target[j], out var targetItem), selectionSet))
                        {
                            keys[selectionSet] =
                                GetSharedKey(schema, selectionSet, targetItem, sourceItems.Current, resultSelectionSet);
                            break;
                        }
                    }
                }
            }

            // The targets are chained by the hash of their selection set and key from the last to the first, so a
            // chain is in list order. A taken target leaves its chain and gets -2 as its next index.
            heads.AsSpan(0, length).Fill(-1);

            for (var j = length - 1; j >= 0; j--)
            {
                next[j] = -1;

                if (GetSelectionSet(target[j], out var targetItem) is { } selectionSet
                    && keys.GetValueOrDefault(selectionSet) is { } key
                    && GetBucket(targetItem, selectionSet, key, length) is var bucket and >= 0)
                {
                    next[j] = heads[bucket];
                    heads[bucket] = j;
                }
            }

            sourceItems = source.EnumerateElementSnapshots();

            for (var i = 0; sourceItems.MoveNext(); i++)
            {
                targetOrder[i] = -1;

                if (completion.GetItemSelectionSet(sourceItems.Current, selection, isOpaque) is not { } selectionSet
                    || keys.GetValueOrDefault(selectionSet) is not { } key
                    || GetBucket(sourceItems.Current, selectionSet, key, resultSelectionSet, length)
                        is not (var bucket and >= 0))
                {
                    continue;
                }

                for (int j = heads[bucket], previous = -1; j >= 0; previous = j, j = next[j])
                {
                    if (ReferenceEquals(GetSelectionSet(target[j], out var targetItem), selectionSet)
                        && HasSameKey(targetItem, sourceItems.Current, key, resultSelectionSet, out _))
                    {
                        if (previous < 0)
                        {
                            heads[bucket] = next[j];
                        }
                        else
                        {
                            next[previous] = next[j];
                        }

                        next[j] = -2;
                        targetOrder[i] = j;
                        break;
                    }
                }
            }

            for (int i = 0, leftOver = 0; i < length; i++)
            {
                if (targetOrder[i] < 0)
                {
                    while (next[leftOver] == -2)
                    {
                        leftOver++;
                    }

                    next[leftOver] = -2;
                    targetOrder[i] = leftOver;
                }

                isMoved |= targetOrder[i] != i;
            }

            return isMoved ? targetOrder : null;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(heads);
            ArrayPool<int>.Shared.Return(next);

            if (!isMoved)
            {
                ArrayPool<int>.Shared.Return(targetOrder);
            }
        }
    }

    private static Selection[][][] CreateKeys(FusionSchemaDefinition schema, SelectionSet selectionSet)
        => [.. schema.GetPossibleLookups(selectionSet.Type)
            .Select(lookup => lookup.Requirements.Selections.Select(r => GetSelections(selectionSet, r)).ToArray())
            .Where(key => key.Length > 0 && key.All(field => field.Length > 0))];

    private static Selection[] GetSelections(SelectionSet selectionSet, ISelectionNode requirement)
        => requirement is FieldNode { SelectionSet: null } field
            ? [.. selectionSet.Selections.ToArray().Where(s => s.Field.Name.Equals(field.Name.Value))]
            : [];

    /// <summary>
    /// Gets the chain of the target item's key, or <c>-1</c> when a field of the key has no value.
    /// </summary>
    private static int GetBucket(CompositeObjectContext item, SelectionSet selectionSet, Selection[][] key, int length)
    {
        var hash = new HashCode();
        hash.Add(selectionSet.Id);

        foreach (var field in key)
        {
            if (!TryGetValue(item, field, out _, out var value))
            {
                return -1;
            }

            hash.AddBytes(value);
        }

        return (int)((uint)hash.ToHashCode() % (uint)length);
    }

    private static int GetBucket(
        SourceResultElementSnapshot item,
        SelectionSet selectionSet,
        Selection[][] key,
        ResultSelectionSet? resultSelectionSet,
        int length)
    {
        var hash = new HashCode();
        hash.Add(selectionSet.Id);

        foreach (var field in key)
        {
            if (!TryGetValue(item, field, resultSelectionSet, out _, out var value))
            {
                return -1;
            }

            hash.AddBytes(value);
        }

        return (int)((uint)hash.ToHashCode() % (uint)length);
    }

    /// <summary>
    /// Gets the first value of <paramref name="field"/> that is a leaf and not <c>null</c>, and whether it is written.
    /// </summary>
    private static bool TryGetValue(
        CompositeObjectContext item,
        Selection[] field,
        out bool hasField,
        out ReadOnlySpan<byte> value)
    {
        hasField = false;

        foreach (var selection in field)
        {
            var property = item.GetProperty(selection);

            if (property.TryGetLeafValueKey(out _, out value))
            {
                hasField = true;
                return true;
            }

            hasField |= property.ValueKind is not JsonValueKind.Undefined;
        }

        value = default;
        return false;
    }

    /// <summary>
    /// Gets the first value of <paramref name="field"/> that is a leaf and not <c>null</c>, and whether it is sent.
    /// </summary>
    private static bool TryGetValue(
        SourceResultElementSnapshot item,
        Selection[] field,
        ResultSelectionSet? resultSelectionSet,
        out bool hasField,
        out ReadOnlySpan<byte> value)
    {
        hasField = false;

        foreach (var selection in field)
        {
            var hasProperty = TryGetProperty(item, selection, resultSelectionSet, out var property);
            hasField |= hasProperty;

            if (hasProperty && property.ValueKind is JsonValueKind.String or JsonValueKind.Number
                or JsonValueKind.True or JsonValueKind.False)
            {
                value = property.GetRawValue();
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool TryGetProperty(
        SourceResultElementSnapshot item,
        Selection selection,
        ResultSelectionSet? resultSelectionSet,
        out SourceResultElementSnapshot property)
    {
        if (resultSelectionSet is { HasSourceResponseNameMappings: true }
            && resultSelectionSet.TryMapResponseName(selection.ResponseName, out var mapping))
        {
            var isMapped = item.TryGetProperty(mapping.SourceResponseName, out var mappedProperty);
            property = isMapped ? mappedProperty.CreateSnapshot() : default;
            return isMapped;
        }

        var properties = item.EnumeratePropertySnapshots();

        while (properties.MoveNext())
        {
            if (properties.Name.SequenceEqual(selection.Utf8ResponseName))
            {
                property = properties.Value;
                return true;
            }
        }

        property = default;
        return false;
    }
}
