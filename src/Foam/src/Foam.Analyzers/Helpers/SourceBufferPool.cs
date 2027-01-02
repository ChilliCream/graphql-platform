using System.Text;

namespace Foam.Analyzers.Helpers;

/// <summary>
/// Reuses buffers for generated source without retaining oversized files.
/// </summary>
internal static class SourceBufferPool
{
    private const int MaxRetainedCapacity = 128 * 1024;
    private static readonly object s_lock = new();
    private static readonly StringBuilder?[] s_buffers = new StringBuilder[8];
    private static int s_count;

    public static StringBuilder Rent()
    {
        lock (s_lock)
        {
            if (s_count > 0)
            {
                var buffer = s_buffers[--s_count]!;
                s_buffers[s_count] = null;
                return buffer;
            }
        }
        return new StringBuilder();
    }

    public static void Return(StringBuilder buffer)
    {
        if (buffer.Capacity > MaxRetainedCapacity)
        {
            return;
        }

        buffer.Clear();
        lock (s_lock)
        {
            if (s_count < s_buffers.Length)
            {
                s_buffers[s_count++] = buffer;
            }
        }
    }
}
