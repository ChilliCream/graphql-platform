using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Text.Json;
using Microsoft.Extensions.ObjectPool;

namespace HotChocolate.Fusion.Execution.Results;

// Matches second writes by the first shared lookup key of each item type.
internal static class ListItemMatcher
{
    private static readonly ConditionalWeakTable<SelectionSet, Selection[][][]> s_keys = [];

    private static readonly ObjectPool<Dictionary<SelectionSet, Selection[][]?>> s_sharedKeys =
        ObjectPool.Create<Dictionary<SelectionSet, Selection[][]?>>();

    private static SelectionSet? GetSelectionSet(CompositeResultElement item, out CompositeObjectContext targetItem)
    {
        targetItem = default;
        return item.ValueKind is JsonValueKind.Object
            && item.TryGetObjectContext(out targetItem)
            && targetItem.HasSelectionProperties
                ? targetItem.SelectionSet
                : null;
    }

    private static Selection[][][] GetKeys(FusionSchemaDefinition schema, SelectionSet selectionSet)
        => s_keys.GetOrAdd(selectionSet, static (set, schema) =>
            [.. schema.GetPossibleLookups(set.Type)
                .Select(lookup => lookup.Requirements.Selections.Select(r => GetSelections(set, r)).ToArray())
                .Where(key => key.Length > 0 && key.All(field => field.Length > 0))], schema);

    private static bool HasSameKey(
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
            var hasSourceValue = TryGetValue(sourceItem, field, resultSelectionSet, false, out var sourceValue);
            hasTargetKey &= hasTargetValue;
            hasSourceKey &= hasSourceValue;
            isEqual &= !(hasTargetValue && hasSourceValue) || KeyValuesEqual(targetValue, sourceValue);
        }

        hasKeys = hasTargetKey && hasSourceKey;
        return hasTargetKey == hasSourceKey && (!hasSourceKey || isEqual);
    }

    public static int[]? Match(
        ValueCompletion completion,
        FusionSchemaDefinition schema,
        SourceResultElementSnapshot source,
        CompositeResultElement target,
        Selection selection,
        bool isObjectList,
        ResultSelectionSet? resultSelectionSet)
    {
        var isOpaque = resultSelectionSet?.ProducesOpaqueElements ?? false;
        var checkPresence = !isOpaque && resultSelectionSet is not { HasSourceResponseNameMappings: true };
        Dictionary<SelectionSet, Selection[][]?>? keys = null;
        SelectionSet? previous = null;
        Selection[][]? key = null;
        try
        {
            var sources = source.EnumerateElementSnapshots();
            var targets = target.EnumerateArray().GetEnumerator();
            var aligned = true;
            while (sources.MoveNext())
            {
                var item = sources.Current;
                var set = completion.GetItemSelectionSet(item, selection, isOpaque);
                CompositeObjectContext targetItem = default;
                aligned = aligned && targets.MoveNext()
                    && ReferenceEquals(GetSelectionSet(targets.Current, out targetItem), set);
                if (set is null)
                {
                    continue;
                }

                if (!ReferenceEquals(set, previous))
                {
                    if (previous is not null)
                    {
                        (keys ??= s_sharedKeys.Get())[previous] = key;
                    }

                    previous = set;
                    if (keys?.TryGetValue(set, out key) is not true)
                    {
                        var candidates = GetKeys(schema, set);
                        var complete = false;
                        var agrees = aligned && candidates.Length > 0
                            && HasSameKey(targetItem, item, candidates[0], resultSelectionSet, out complete);
                        key = complete ? candidates[0] : FindSharedKey(set, source, item);
                        if (complete)
                        {
                            aligned = agrees;
                            continue;
                        }
                    }

                    if (key is null && isObjectList)
                    {
                        return null;
                    }
                }

                aligned = aligned && (key is null || HasSameKey(targetItem, item, key, resultSelectionSet, out _));
            }

            return aligned ? null : Reorder(source);
        }
        finally
        {
            if (keys is not null)
            {
                keys.Clear();
                s_sharedKeys.Return(keys);
            }
        }

        Selection[][]? GetKey(SelectionSet set) => ReferenceEquals(set, previous) ? key : keys?.GetValueOrDefault(set);

        int[] Reorder(SourceResultElementSnapshot sourceList)
        {
            var length = target.GetArrayLength();
            var heads = ArrayPool<int>.Shared.Rent(length);
            var next = ArrayPool<int>.Shared.Rent(length);
            var targetOrder = ArrayPool<int>.Shared.Rent(length);
            try
            {
                // The targets are chained by the hash of their selection set and key from the last to the first, so a
                // chain is in list order. A taken target leaves its chain and gets -2 as its next index.
                heads.AsSpan(0, length).Fill(-1);

                for (var j = length - 1; j >= 0; j--)
                {
                    next[j] = -1;

                    if (GetSelectionSet(target[j], out var targetItem) is { } selectionSet
                        && GetKey(selectionSet) is { } key
                        && GetBucket(selectionSet, key, length, targetItem, default, null) is var bucket and >= 0)
                    {
                        next[j] = heads[bucket];
                        heads[bucket] = j;
                    }
                }

                var sourceItems = sourceList.EnumerateElementSnapshots();

                for (var i = 0; sourceItems.MoveNext(); i++)
                {
                    targetOrder[i] = -1;

                    if (completion.GetItemSelectionSet(sourceItems.Current, selection, isOpaque) is not { } selectionSet
                        || GetKey(selectionSet) is not { } key
                        || GetBucket(selectionSet, key, length, default, sourceItems.Current, resultSelectionSet)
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
                }

                return targetOrder;
            }
            catch
            {
                ArrayPool<int>.Shared.Return(targetOrder);
                throw;
            }
            finally
            {
                ArrayPool<int>.Shared.Return(heads);
                ArrayPool<int>.Shared.Return(next);
            }
        }

        Selection[][]? FindSharedKey(
            SelectionSet selectionSet, SourceResultElementSnapshot sourceList, SourceResultElementSnapshot firstItem)
        {
            foreach (var key in GetKeys(schema, selectionSet))
            {
                var fieldIndex = 0;
                while (checkPresence && fieldIndex < key.Length
                    && TryGetValue(firstItem, key[fieldIndex], resultSelectionSet, presenceOnly: true, out _))
                {
                    fieldIndex++;
                }

                if (checkPresence && fieldIndex < key.Length)
                {
                    continue;
                }

                var targets = target.EnumerateArray().GetEnumerator();
                var hasTargetKey = false;

                while (!hasTargetKey && targets.MoveNext())
                {
                    hasTargetKey = ReferenceEquals(GetSelectionSet(targets.Current, out var item), selectionSet)
                        && GetBucket(selectionSet, key, 1, item, default, null) >= 0;
                }

                var sources = sourceList.EnumerateElementSnapshots();
                while (hasTargetKey && sources.MoveNext())
                {
                    var sourceSet = completion.GetItemSelectionSet(sources.Current, selection, isOpaque);
                    if (ReferenceEquals(sourceSet, selectionSet)
                        && GetBucket(selectionSet, key, 1, default, sources.Current, resultSelectionSet) >= 0)
                    {
                        return key;
                    }
                }
            }

            return null;
        }
    }

    private static Selection[] GetSelections(SelectionSet selectionSet, ISelectionNode requirement)
        => requirement is FieldNode { SelectionSet: null } field
            ? [.. selectionSet.Selections.ToArray().Where(s => s.Field.Name.Equals(field.Name.Value))]
            : [];

    private static int GetBucket(
        SelectionSet selectionSet, Selection[][] key, int length, CompositeObjectContext target,
        SourceResultElementSnapshot source, ResultSelectionSet? resultSelectionSet)
    {
        var isTarget = target.HasSelectionProperties;
        var hash = new HashCode();
        hash.Add(selectionSet.Id);

        foreach (var field in key)
        {
            if (!(isTarget
                ? TryGetValue(target, field, out var value)
                : TryGetValue(source, field, resultSelectionSet, presenceOnly: false, out value)))
            {
                return -1;
            }

            HashKeyValue(ref hash, value);
        }

        return (int)((uint)hash.ToHashCode() % (uint)length);
    }

    private static bool KeyValuesEqual(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        if (left.SequenceEqual(right))
        {
            return true;
        }

        if (left[0] != '"' || right[0] != '"' || (!IsEscapedString(left) && !IsEscapedString(right)))
        {
            return false;
        }

        var reader = ReadString(left);
        if (!IsEscapedString(right))
        {
            return reader.ValueIsEscaped && reader.ValueTextEquals(right[1..^1]);
        }

        byte[]? rented = null;
        var decoded = right.Length <= JsonConstants.StackallocByteThreshold
            ? stackalloc byte[JsonConstants.StackallocByteThreshold]
            : (rented = ArrayPool<byte>.Shared.Rent(right.Length));
        try
        {
            return reader.ValueTextEquals(decoded[..ReadString(right).CopyString(decoded)]);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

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
        bool presenceOnly,
        out ReadOnlySpan<byte> value)
    {
        foreach (var selection in field)
        {
            if (TryGetProperty(item, selection, resultSelectionSet, out var property)
                && (presenceOnly || property.ValueKind is JsonValueKind.String or JsonValueKind.Number
                    or JsonValueKind.True or JsonValueKind.False))
            {
                value = presenceOnly ? default : property.GetRawValue();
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
