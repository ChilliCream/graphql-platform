using System.Buffers;
using GreenDonut.Data.Cursors.Serializers;

namespace GreenDonut.Data.Cursors;

internal static class CursorKeySerializerHelper
{
    private const byte Escape = (byte)'\\';
    private const byte Separator = (byte)':';

    public static ReadOnlySpan<byte> Null => @"\null"u8;
    public static ReadOnlySpan<byte> EscapedNull => @"\\null"u8;

    public static ReadOnlySpan<byte> EscapedColon => @"\:"u8;

    /// <summary>
    /// Parses a key that was written by <see cref="TryFormat"/>. A backslash escapes a backslash or a colon,
    /// and the bytes <c>\null</c> are the null key.
    /// </summary>
    public static object? Parse(ReadOnlySpan<byte> formattedKey, ICursorKeySerializer serializer)
    {
        if (formattedKey.SequenceEqual(Null))
        {
            return null;
        }

        var start = formattedKey.IndexOf(Escape);

        if (start == -1)
        {
            return serializer.Parse(formattedKey);
        }

        return Unescape(formattedKey, start, serializer, strict: true);
    }

    /// <summary>
    /// Parses a key that was written before backslashes were escaped. Only <c>\:</c> is an escape sequence,
    /// every other backslash belongs to the key.
    /// </summary>
    public static object? ParseLegacy(ReadOnlySpan<byte> formattedKey, ICursorKeySerializer serializer)
    {
        if (formattedKey.SequenceEqual(Null))
        {
            return null;
        }

        var start = formattedKey.IndexOf(EscapedColon);

        if (start == -1)
        {
            return serializer.Parse(formattedKey);
        }

        return Unescape(formattedKey, start, serializer, strict: false);
    }

    /// <summary>
    /// Returns <c>true</c> if a key written by <see cref="TryFormat"/> contains an escaped backslash.
    /// </summary>
    public static bool ContainsBackslash(ReadOnlySpan<byte> formattedKey)
    {
        for (var i = 0; i < formattedKey.Length - 1; i++)
        {
            if (formattedKey[i] == Escape)
            {
                if (formattedKey[i + 1] == Escape)
                {
                    return true;
                }

                i++;
            }
        }

        return false;
    }

    public static bool TryFormat(object? key, ICursorKeySerializer serializer, Span<byte> buffer, out int written)
    {
        if (key is null)
        {
            var success = Null.TryCopyTo(buffer);
            written = success ? Null.Length : 0;
            return success;
        }

        if (!serializer.TryFormat(key, buffer, out written))
        {
            return false;
        }

        return EscapeInPlace(buffer, written, out written);
    }

    private static object? Unescape(
        ReadOnlySpan<byte> formattedKey,
        int start,
        ICursorKeySerializer serializer,
        bool strict)
    {
        byte[]? rented = null;
        var buffer = formattedKey.Length <= 256
            ? stackalloc byte[formattedKey.Length]
            : rented = ArrayPool<byte>.Shared.Rent(formattedKey.Length);

        try
        {
            formattedKey[..start].CopyTo(buffer);

            var i = start;
            var j = start;

            while (j < formattedKey.Length)
            {
                var c = formattedKey[j++];

                if (c == Escape)
                {
                    if (j < formattedKey.Length
                        && (formattedKey[j] == Separator || (strict && formattedKey[j] == Escape)))
                    {
                        buffer[i++] = formattedKey[j++];
                        continue;
                    }

                    if (strict)
                    {
                        throw new FormatException("The cursor value contains an invalid escape sequence.");
                    }
                }

                buffer[i++] = c;
            }

            return serializer.Parse(buffer[..i]);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    private static bool EscapeInPlace(Span<byte> buffer, int length, out int written)
    {
        var escapes = buffer[..length].Count(Separator) + buffer[..length].Count(Escape);

        if (escapes > buffer.Length - length)
        {
            written = 0;
            return false;
        }

        // Escaping only grows the key, so it is done in place from the end.
        var i = length + escapes;
        var j = length;

        while (i > j)
        {
            var c = buffer[--j];
            buffer[--i] = c;

            if (c is Separator or Escape)
            {
                buffer[--i] = Escape;
            }
        }

        written = length + escapes;

        return true;
    }
}
