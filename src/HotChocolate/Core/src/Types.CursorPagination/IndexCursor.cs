using System.Buffers.Text;
using System.Text;

namespace HotChocolate.Types.Pagination;

internal static class IndexCursor
{
    /// <summary>
    /// The maximum number of characters of an index cursor,
    /// the Base64 form of the longest <see cref="int"/>.
    /// </summary>
    public const int MaxLength = 16;

    private const int MaxUtf8ByteCount = MaxLength * 3;

    private static readonly Encoding s_utf8 = Encoding.UTF8;

    public static unsafe string Format(Span<byte> buffer)
    {
        fixed (byte* bytePtr = buffer)
        {
            return s_utf8.GetString(bytePtr, buffer.Length);
        }
    }

    public static bool TryParse(string cursor, out int index)
    {
        if (string.IsNullOrWhiteSpace(cursor) || cursor.Length > MaxLength)
        {
            index = -1;
            return false;
        }

        Span<byte> buffer = stackalloc byte[MaxUtf8ByteCount];
        var count = s_utf8.GetBytes(cursor, buffer);
        Base64.DecodeFromUtf8InPlace(buffer[..count], out var written);

        if (Utf8Parser.TryParse(buffer[..written], out index, out _))
        {
            return true;
        }

        index = -1;
        return false;
    }
}
