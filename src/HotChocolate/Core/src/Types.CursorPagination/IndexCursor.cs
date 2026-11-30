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

    private const int _maxUtf8ByteCount = MaxLength * 3;

    private static readonly Encoding _utf8 = Encoding.UTF8;

    public static unsafe string Format(Span<byte> buffer)
    {
        fixed (byte* bytePtr = buffer)
        {
            return _utf8.GetString(bytePtr, buffer.Length);
        }
    }

    public static unsafe bool TryParse(string cursor, out int index)
    {
        if (string.IsNullOrWhiteSpace(cursor) || cursor.Length > MaxLength)
        {
            index = -1;
            return false;
        }

        Span<byte> buffer = stackalloc byte[_maxUtf8ByteCount];
        int count;

        fixed (char* cPtr = cursor)
        fixed (byte* bytePtr = buffer)
        {
            count = _utf8.GetBytes(cPtr, cursor.Length, bytePtr, buffer.Length);
        }

        Base64.DecodeFromUtf8InPlace(buffer.Slice(0, count), out var written);

        if (Utf8Parser.TryParse(buffer.Slice(0, written), out index, out _))
        {
            return true;
        }

        index = -1;
        return false;
    }
}
