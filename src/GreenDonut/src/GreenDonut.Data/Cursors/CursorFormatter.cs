using System.Buffers;
using System.Buffers.Text;
using System.Text;

namespace GreenDonut.Data.Cursors;

/// <summary>
/// A helper class to format a cursor for an entity.
/// </summary>
public static class CursorFormatter
{
    /// <summary>
    /// Formats a cursor for an entity.
    /// </summary>
    /// <param name="entity">
    /// The entity for which the cursor should be formatted.
    /// </param>
    /// <param name="keys">
    /// The keys that make up the cursor.
    /// </param>
    /// <param name="pageInfo">
    /// The page information for this cursor.
    /// </param>
    /// <typeparam name="T">
    /// The type of the entity.
    /// </typeparam>
    /// <returns>
    /// Returns a cursor for the entity.
    /// </returns>
    /// <remarks>
    /// A cursor whose keys contain no backslash is identical to the cursors of earlier versions.
    /// A cursor with a backslash in a key is marked with a version and is rejected by earlier versions.
    /// </remarks>
    /// <exception cref="ArgumentNullException">
    /// If <paramref name="entity"/> or <paramref name="keys"/> is <c>null</c>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// If the number of keys is zero.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// If a key cannot be formatted.
    /// </exception>
    public static string Format<T>(T entity, CursorKey[] keys, CursorPageInfo pageInfo = default)
    {
        if (entity == null)
        {
            throw new ArgumentNullException(nameof(entity));
        }

        ArgumentNullException.ThrowIfNull(keys);

        if (keys.Length == 0)
        {
            throw new ArgumentException("The number of keys must be greater than zero.", nameof(keys));
        }

        Span<byte> span = stackalloc byte[256];
        byte[]? poolArray = null;
        var totalWritten = 0;
        var first = true;
        var versioned = false;

        if (pageInfo.TotalCount == 0)
        {
            span[totalWritten++] = (byte)'{';
            span[totalWritten++] = (byte)'}';
        }
        else
        {
            WriteCharacter('{', ref span, ref poolArray, ref totalWritten);
            WriteNumber(pageInfo.Offset, ref span, ref poolArray, ref totalWritten);
            WriteCharacter('|', ref span, ref poolArray, ref totalWritten);
            WriteNumber(pageInfo.PageIndex, ref span, ref poolArray, ref totalWritten);
            WriteCharacter('|', ref span, ref poolArray, ref totalWritten);
            WriteNumber(pageInfo.TotalCount, ref span, ref poolArray, ref totalWritten);
            WriteCharacter('}', ref span, ref poolArray, ref totalWritten);
        }

        foreach (var key in keys)
        {
            if (!first)
            {
                WriteCharacter(':', ref span, ref poolArray, ref totalWritten);
            }
            else
            {
                first = false;
            }

            // A serializer does not report the size it needs, so the buffer doubles until the key fits.
            int written;
            while (!key.TryFormat(entity, span[totalWritten..], out written))
            {
                ExpandBuffer(ref poolArray, ref span, totalWritten, span.Length);
            }

            // A cursor stays in the original format as long as no key contains a backslash.
            versioned = versioned || CursorKeySerializerHelper.ContainsBackslash(span.Slice(totalWritten, written));
            totalWritten += written;
        }

        if (versioned)
        {
            // The marker goes right behind the opening brace of the page information.
            var marker = pageInfo.TotalCount == 0 ? "v1"u8 : "v1|"u8;

            if (totalWritten + marker.Length > span.Length)
            {
                ExpandBuffer(ref poolArray, ref span, totalWritten, marker.Length);
            }

            span[1..totalWritten].CopyTo(span[(1 + marker.Length)..]);
            marker.CopyTo(span[1..]);
            totalWritten += marker.Length;
        }

        var maxNeededSpace = Base64.GetMaxEncodedToUtf8Length(totalWritten);

        if (maxNeededSpace > span.Length)
        {
            ExpandBuffer(ref poolArray, ref span, totalWritten, maxNeededSpace - totalWritten);
        }

        if (Base64.EncodeToUtf8InPlace(span, totalWritten, out var bytesWritten) != OperationStatus.Done)
        {
            throw new InvalidOperationException("The input is not a valid UTF-8 string.");
        }

        var result = Encoding.UTF8.GetString(span[..bytesWritten]);

        if (poolArray != null)
        {
            ArrayPool<byte>.Shared.Return(poolArray);
        }

        return result;

        static void WriteCharacter(char c, ref Span<byte> span, ref byte[]? poolArray, ref int totalWritten)
        {
            if (totalWritten + 1 > span.Length)
            {
                ExpandBuffer(ref poolArray, ref span, totalWritten, 1);
            }
            span[totalWritten++] = (byte)c;
        }

        static void WriteNumber(int number, ref Span<byte> span, ref byte[]? poolArray, ref int totalWritten)
        {
            if (!Utf8Formatter.TryFormat(number, span[totalWritten..], out var written))
            {
                ExpandBuffer(ref poolArray, ref span, totalWritten, span.Length);

                if (!Utf8Formatter.TryFormat(number, span[totalWritten..], out written))
                {
                    throw new InvalidOperationException();
                }
            }

            totalWritten += written;
        }
    }

    private static void ExpandBuffer(
        ref byte[]? poolArray,
        ref Span<byte> span,
        int currentLength,
        int additionalLength)
    {
        var newSize = (long)span.Length * 2;
        var requiredSize = (long)currentLength + additionalLength;

        while (newSize < requiredSize)
        {
            newSize *= 2;
        }

        if (newSize > Array.MaxLength)
        {
            throw new InvalidOperationException("The cursor exceeds the maximum size.");
        }

        var newPoolArray = ArrayPool<byte>.Shared.Rent((int)newSize);
        span[..currentLength].CopyTo(newPoolArray);

        if (poolArray != null)
        {
            ArrayPool<byte>.Shared.Return(poolArray);
        }

        poolArray = newPoolArray;
        span = new Span<byte>(poolArray);
    }
}
