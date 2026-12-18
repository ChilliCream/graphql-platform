using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HotChocolate.Text.Json;

namespace HotChocolate.Fusion.Text.Json;

public sealed partial class SourceResultDocument
{
    internal bool TryGetNamedPropertyValue(
        Cursor objectCursor,
        ReadOnlySpan<char> propertyName,
        out SourceResultElement value)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);

        var row = _parsedData.Get(objectCursor);

        CheckExpectedType(JsonTokenType.StartObject, row.TokenType);

        // Only one row means it was EndObject.
        if (row.NumberOfRows == 1)
        {
            value = default;
            return false;
        }

        var maxBytes = s_utf8Encoding.GetMaxByteCount(propertyName.Length);

        if (maxBytes < JsonConstants.StackallocByteThreshold)
        {
            Span<byte> utf8Name = stackalloc byte[JsonConstants.StackallocByteThreshold];
            var len = s_utf8Encoding.GetBytes(propertyName, utf8Name);
            utf8Name = utf8Name[..len];

            return TryGetNamedPropertyValueCore(
                objectCursor,
                objectCursor + (row.NumberOfRows - 1), // endId (EndObject row)
                utf8Name,
                out value);
        }

        // Unescaping the property name will make the string shorter (or the same)
        // So the first viable candidate is one whose length in bytes matches, or
        // exceeds, our length in chars.
        //
        // The maximal escaping seems to be 6 -> 1 ("\u0030" => "0"), but just transcode
        // and switch once one viable long property is found.

        var minBytes = propertyName.Length;

        // Move to the row before the EndObject
        var endCursor = objectCursor + (row.NumberOfRows - 1);
        var candidateCursor = endCursor - 1;

        while (candidateCursor > objectCursor)
        {
            var passedCursor = candidateCursor;
            var candidateRow = _parsedData.Get(candidateCursor);
            Debug.Assert(candidateRow.TokenType != JsonTokenType.PropertyName);

            // Move before the value
            candidateCursor -= candidateRow.IsSimpleValue ? 1 : candidateRow.NumberOfRows;
            candidateRow = _parsedData.Get(candidateCursor);
            Debug.Assert(candidateRow.TokenType == JsonTokenType.PropertyName);

            if (candidateRow.SizeOrLength >= minBytes)
            {
                var tmpUtf8 = ArrayPool<byte>.Shared.Rent(maxBytes);
                Span<byte> utf8Name = default;

                try
                {
                    var len = s_utf8Encoding.GetBytes(propertyName, tmpUtf8);
                    utf8Name = tmpUtf8.AsSpan(0, len);

                    return TryGetNamedPropertyValueCore(
                        objectCursor + 1,
                        passedCursor + 1,
                        utf8Name,
                        out value);
                }
                finally
                {
                    utf8Name.Clear();
                    ArrayPool<byte>.Shared.Return(tmpUtf8);
                }
            }

            // Move to previous value
            candidateCursor -= 1;
        }

        // None of the property names were within the range that the UTF-8 encoding would have been.
        value = default;
        return false;
    }

    internal bool TryGetNamedPropertyValue(
        Cursor objectCursor,
        ReadOnlySpan<byte> propertyName,
        out SourceResultElement value)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);

        var row = _parsedData.Get(objectCursor);

        CheckExpectedType(JsonTokenType.StartObject, row.TokenType);

        // Only one row means it was EndObject.
        if (row.NumberOfRows == 1)
        {
            value = default;
            return false;
        }

        var startCursor = objectCursor + 1;
        if (row.SizeOrLength == 1)
        {
            if (MatchesPropertyName(_parsedData.Get(startCursor), propertyName))
            {
                value = new SourceResultElement(this, startCursor + 1);
                return true;
            }

            value = default;
            return false;
        }

        var endCursor = objectCursor + (row.NumberOfRows - 1);

        return TryGetNamedPropertyValueCore(
            startCursor,
            endCursor,
            propertyName,
            out value);
    }

    private bool TryGetNamedPropertyValueCore(
        Cursor startCursor,
        Cursor endCursor,
        ReadOnlySpan<byte> propertyName,
        out SourceResultElement value)
    {
        // Move to the row before the EndObject
        var cursor = endCursor - 1;

        while (cursor > startCursor)
        {
            var row = _parsedData.Get(cursor);
            Debug.Assert(row.TokenType != JsonTokenType.PropertyName);

            // Move before the value
            cursor -= row.IsSimpleValue ? 1 : row.NumberOfRows;

            row = _parsedData.Get(cursor);
            Debug.Assert(row.TokenType == JsonTokenType.PropertyName);

            if (MatchesPropertyName(row, propertyName))
            {
                value = new SourceResultElement(this, cursor + 1);
                return true;
            }

            // Move to the previous value (name row is at 'id', previous value ends at id - 1)
            cursor -= 1;
        }

        value = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool MatchesPropertyName(DbRow row, ReadOnlySpan<byte> propertyName)
    {
        var length = row.SizeOrLength - 2;

        if (!row.HasComplexChildren)
        {
            return length == propertyName.Length
                && ReadRawValue(row, includeQuotes: false).SequenceEqual(propertyName);
        }

        return length > propertyName.Length
            && MatchesEscapedName(ReadRawValue(row, includeQuotes: false), propertyName);
    }

    private static bool MatchesEscapedName(ReadOnlySpan<byte> name, ReadOnlySpan<byte> propertyName)
    {
        var index = name.IndexOf(JsonConstants.BackSlash);
        Debug.Assert(index >= 0);

        return index < propertyName.Length
            && name[..index].SequenceEqual(propertyName[..index])
            && (name.Length - index) / JsonConstants.MaxExpansionFactorWhileEscaping <= propertyName.Length - index
            && JsonReaderHelper.UnescapeAndCompare(name[index..], propertyName[index..]);
    }
}
