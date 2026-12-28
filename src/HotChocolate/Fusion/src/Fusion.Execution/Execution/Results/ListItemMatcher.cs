using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Text.Json;

namespace HotChocolate.Fusion.Execution.Results;

/// <summary>
/// Matches the items of a list that is written a second time to the items written already, by the key of their
/// type. A key is a lookup whose requirements are plain fields, each read from any selection of the field.
/// </summary>
internal static class ListItemMatcher
{
    private static readonly ConditionalWeakTable<SelectionSet, Selection[][][]> s_keys = [];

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

    public static Selection[][][] GetKeys(FusionSchemaDefinition schema, SelectionSet selectionSet)
        => s_keys.GetOrAdd(selectionSet, static (set, schema) => CreateKeys(schema, set), schema);

    /// <summary>
    /// Gets whether the target item and the source item have the same value for <paramref name="key"/>, or both
    /// have none, and whether both items have a complete key.
    /// </summary>
    public static bool HasSameKey(
        CompositeObjectContext targetItem,
        SourceResultElementSnapshot sourceItem,
        Selection[][] key,
        ResultSelectionSet? resultSelectionSet,
        out bool hasKeys)
    {
        var hasTargetKey = true;
        var hasSourceKey = true;
        var isEqual = true;

        foreach (var field in key)
        {
            var hasTargetValue = TryGetValue(targetItem, field, out var targetValue);
            var hasSourceValue = TryGetValue(sourceItem, field, resultSelectionSet, out var sourceValue);
            hasTargetKey &= hasTargetValue;
            hasSourceKey &= hasSourceValue;
            isEqual &= !(hasTargetValue && hasSourceValue) || KeyValuesEqual(targetValue, sourceValue);
        }

        hasKeys = hasTargetKey && hasSourceKey;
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
            var sourceItems = source.EnumerateElementSnapshots();

            while (sourceItems.MoveNext())
            {
                if (completion.GetItemSelectionSet(sourceItems.Current, selection, isOpaque) is { } selectionSet
                    && keys.TryAdd(selectionSet, null))
                {
                    keys[selectionSet] = FindSharedKey(selectionSet, source);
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

                ref var link = ref heads[bucket];

                while (link >= 0)
                {
                    var j = link;
                    if (ReferenceEquals(GetSelectionSet(target[j], out var targetItem), selectionSet)
                        && HasSameKey(targetItem, sourceItems.Current, key, resultSelectionSet, out _))
                    {
                        link = next[j];
                        next[j] = -2;
                        targetOrder[i] = j;
                        break;
                    }

                    link = ref next[j];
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

        Selection[][]? FindSharedKey(SelectionSet selectionSet, SourceResultElementSnapshot sourceList)
        {
            foreach (var key in GetKeys(schema, selectionSet))
            {
                var targets = target.EnumerateArray().GetEnumerator();
                var hasTargetKey = false;

                while (!hasTargetKey && targets.MoveNext())
                {
                    hasTargetKey = ReferenceEquals(GetSelectionSet(targets.Current, out var item), selectionSet)
                        && GetBucket(item, selectionSet, key, length) >= 0;
                }

                var sources = sourceList.EnumerateElementSnapshots();

                while (hasTargetKey && sources.MoveNext())
                {
                    var sourceSet = completion.GetItemSelectionSet(sources.Current, selection, isOpaque);
                    if (ReferenceEquals(sourceSet, selectionSet)
                        && GetBucket(sources.Current, selectionSet, key, resultSelectionSet, length) >= 0)
                    {
                        return key;
                    }
                }
            }

            return null;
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

    private static int GetBucket(CompositeObjectContext item, SelectionSet selectionSet, Selection[][] key, int length)
    {
        var hash = new HashCode();
        hash.Add(selectionSet.Id);

        foreach (var field in key)
        {
            if (!TryGetValue(item, field, out var value))
            {
                return -1;
            }

            HashKeyValue(ref hash, value);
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
            if (!TryGetValue(item, field, resultSelectionSet, out var value))
            {
                return -1;
            }

            HashKeyValue(ref hash, value);
        }

        return (int)((uint)hash.ToHashCode() % (uint)length);
    }

    private static bool KeyValuesEqual(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
        => left.SequenceEqual(right)
            || (left[0] == '"' && right[0] == '"' && (IsEscapedString(left) || IsEscapedString(right))
                && ReadString(left).GetString() == ReadString(right).GetString());

    private static Utf8JsonReader ReadString(ReadOnlySpan<byte> value)
    {
        var reader = new Utf8JsonReader(value);
        reader.Read();
        return reader;
    }

    private static bool IsEscapedString(ReadOnlySpan<byte> value)
        => value[0] == '"' && value.Contains((byte)'\\');

    private static void HashKeyValue(ref HashCode hash, ReadOnlySpan<byte> value)
    {
        if (!IsEscapedString(value))
        {
            hash.AddBytes(value);
            return;
        }

        byte[]? rented = null;
        var decoded = value.Length <= JsonConstants.StackallocByteThreshold
            ? stackalloc byte[JsonConstants.StackallocByteThreshold]
            : (rented = ArrayPool<byte>.Shared.Rent(value.Length));

        try
        {
            var written = ReadString(value).CopyString(decoded[1..]);
            decoded[0] = decoded[written + 1] = (byte)'"';
            hash.AddBytes(decoded[..(written + 2)]);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    private static bool TryGetValue(CompositeObjectContext item, Selection[] field, out ReadOnlySpan<byte> value)
    {
        foreach (var selection in field)
        {
            if (item.GetProperty(selection).TryGetLeafValueKey(out _, out value))
            {
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool TryGetValue(
        SourceResultElementSnapshot item,
        Selection[] field,
        ResultSelectionSet? resultSelectionSet,
        out ReadOnlySpan<byte> value)
    {
        foreach (var selection in field)
        {
            if (TryGetProperty(item, selection, resultSelectionSet, out var property)
                && property.ValueKind is JsonValueKind.String or JsonValueKind.Number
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
