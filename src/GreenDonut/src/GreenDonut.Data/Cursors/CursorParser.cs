using System.Buffers;
using System.Buffers.Text;
using System.Collections.Immutable;
using System.Text;

namespace GreenDonut.Data.Cursors;

/// <summary>
/// The cursor parser allows to parser the cursor into its key values.
/// </summary>
public static class CursorParser
{
    private const byte Escape = (byte)'\\';
    private const byte Separator = (byte)':';

    /// <summary>
    /// Parses the cursor into its key values.
    /// </summary>
    /// <param name="cursor">
    /// The cursor that should be parsed.
    /// </param>
    /// <param name="keys">
    /// The keys that make up the cursor.
    /// </param>
    /// <returns>
    /// Returns the key values of the cursor.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// If <paramref name="cursor"/> is <c>null</c>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// If the number of keys is zero, the cursor is not valid Base64, it does not contain exactly one value
    /// per key, or it was issued by an earlier version and several key values could have produced it.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// If the page information of the cursor cannot be parsed.
    /// </exception>
    /// <exception cref="FormatException">
    /// If a key value of the cursor cannot be parsed.
    /// </exception>
    public static Cursor Parse(string cursor, ReadOnlySpan<CursorKey> keys)
    {
        ArgumentNullException.ThrowIfNull(cursor);

        if (keys.Length == 0)
        {
            throw new ArgumentException("The number of keys must be greater than zero.", nameof(keys));
        }

        var buffer = ArrayPool<byte>.Shared.Rent(cursor.Length * 4);

        try
        {
            var length = Encoding.UTF8.GetBytes(cursor, buffer);

            if (Base64.DecodeFromUtf8InPlace(buffer.AsSpan(0, length), out var written) != OperationStatus.Done)
            {
                throw new ArgumentException("The cursor is not a valid Base64 string.", nameof(cursor));
            }

            var bufferSpan = buffer.AsSpan(0, written);
            var (offset, page, totalCount) = ParsePageInfo(ref bufferSpan, out var versioned);
            var parsedCursor = new object?[keys.Length];

            if (versioned)
            {
                ParseKeys(bufferSpan, keys, parsedCursor);
            }
            else
            {
                ParseLegacyKeys(bufferSpan, keys, parsedCursor);
            }

            return new Cursor(parsedCursor.ToImmutableArray(), offset, page, totalCount);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    // In a versioned cursor a backslash always escapes the next byte, so a separator is
    // a colon that no backslash escapes.
    private static void ParseKeys(ReadOnlySpan<byte> span, ReadOnlySpan<CursorKey> keys, object?[] parsedCursor)
    {
        var key = 0;
        var start = 0;

        for (var current = 0; current <= span.Length; current++)
        {
            if (current < span.Length && span[current] == Escape)
            {
                if (++current == span.Length)
                {
                    throw new FormatException("The cursor value contains an invalid escape sequence.");
                }

                continue;
            }

            if (current == span.Length || span[current] == Separator)
            {
                if (key == keys.Length)
                {
                    throw MismatchedKeyCount();
                }

                parsedCursor[key] = keys[key].Parse(span[start..current]);
                start = current + 1;
                key++;
            }
        }

        if (key != keys.Length)
        {
            throw MismatchedKeyCount();
        }
    }

    // A cursor of an earlier version escapes colons but not backslashes. A colon behind a backslash is
    // either an escaped colon or a separator that follows a key ending with a backslash. The declared
    // number of keys settles this when all such colons have the same meaning. A cursor that has
    // both readings is rejected, because there is no way to tell which tuple the cursor was issued for.
    private static void ParseLegacyKeys(ReadOnlySpan<byte> span, ReadOnlySpan<CursorKey> keys, object?[] parsedCursor)
    {
        var separators = 0;
        var uncertain = 0;

        for (var current = 0; current < span.Length; current++)
        {
            if (span[current] == Separator)
            {
                if (current > 0 && span[current - 1] == Escape)
                {
                    uncertain++;
                }
                else
                {
                    separators++;
                }
            }
        }

        var uncertainSeparators = keys.Length - 1 - separators;

        if (uncertainSeparators < 0 || uncertainSeparators > uncertain)
        {
            throw MismatchedKeyCount();
        }

        if (uncertainSeparators != 0 && uncertainSeparators != uncertain)
        {
            throw AmbiguousCursor();
        }

        var key = 0;
        var start = 0;

        for (var current = 0; current <= span.Length; current++)
        {
            var isEscapedColon = current < span.Length
                && span[current] == Separator
                && current > 0
                && span[current - 1] == Escape
                && uncertainSeparators == 0;

            if (current < span.Length && (span[current] != Separator || isEscapedColon))
            {
                continue;
            }

            var value = span[start..current];

            if (value.SequenceEqual(CursorKeySerializerHelper.EscapedNull))
            {
                throw AmbiguousCursor();
            }

            parsedCursor[key] = keys[key].ParseLegacy(value);
            start = current + 1;
            key++;
        }
    }

    private static ArgumentException MismatchedKeyCount()
        => new("The number of keys must match the number of values.", "cursor");

    private static ArgumentException AmbiguousCursor()
        => new("The cursor was issued by an earlier version and does not identify its key values.", "cursor");

    private static CursorPageInfo ParsePageInfo(ref Span<byte> span, out bool versioned)
    {
        const byte open = (byte)'{';
        const byte close = (byte)'}';
        const byte separator = (byte)'|';
        const byte version = (byte)'v';

        versioned = false;

        // Validate input: must start with `{` and end with `}`
        if (span.Length < 2 || span[0] != open)
        {
            return default;
        }

        // the page info is empty
        if (span[0] == open && span[1] == close)
        {
            span = span[2..];
            return default;
        }

        // Advance span beyond opening `{`
        span = span[1..];

        if (span[0] == version)
        {
            if (!span.StartsWith("v1"u8))
            {
                throw new InvalidOperationException("The cursor version is not supported.");
            }

            versioned = true;
            span = span[2..];

            if (span.Length > 0 && span[0] == close)
            {
                span = span[1..];
                return default;
            }

            if (span.Length == 0 || span[0] != separator)
            {
                throw new InvalidOperationException("The cursor page info could not be parsed.");
            }

            span = span[1..];
        }

        var separatorIndex = ExpectSeparator(span, separator);
        var part = span[..separatorIndex];
        ParseNumber(part, out var offset, out _);
        var start = separatorIndex + 1;

        separatorIndex = ExpectSeparator(span[start..], separator);
        part = span.Slice(start, separatorIndex);
        ParseNumber(part, out var page, out _);
        start += separatorIndex + 1;

        separatorIndex = ExpectSeparator(span[start..], close);
        part = span.Slice(start, separatorIndex);
        ParseNumber(part, out var totalCount, out _);
        start += separatorIndex + 1;

        // Advance span beyond closing `}`
        span = span[start..];

        return new CursorPageInfo(offset, page, totalCount);

        static void ParseNumber(ReadOnlySpan<byte> span, out int value, out int consumed)
        {
            if (!Utf8Parser.TryParse(span, out value, out consumed))
            {
                throw new InvalidOperationException(
                    "The cursor page info could not be parsed.");
            }
        }

        static int ExpectSeparator(ReadOnlySpan<byte> span, byte separator)
        {
            var index = span.IndexOf(separator);

            if (index == -1)
            {
                throw new InvalidOperationException(
                    "The cursor page info could not be parsed.");
            }

            return index;
        }
    }
}
