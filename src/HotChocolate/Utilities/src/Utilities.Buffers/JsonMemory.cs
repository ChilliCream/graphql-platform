using System.Buffers;
#if NET10_0_OR_GREATER
using System.Runtime.InteropServices;
#endif
using static HotChocolate.Buffers.JsonMemoryEventSource;

namespace HotChocolate.Buffers;

/// <summary>
/// Manages the memory for storing JSON data.
/// </summary>
internal static class JsonMemory
{
    public const int BufferSize = 1 << 17;

    private static FixedSizeArrayPool s_pool =
        new FixedSizeArrayPool(
            FixedSizeArrayPoolKinds.JsonMemory,
            arraySize: BufferSize,
            [
                128,
                192,
                288,
                432,
                648,
                972,
                1458,
                2187,
                3281,
                4921,
                7381,
                11072,
                16608,
                24911,
                37367,
                56050,
                84076,
                126113,
                189170,
                283755,
                425633
            ],
            trimInterval: TimeSpan.FromMinutes(1),
            preAllocate: false);
    private static readonly ArrayPool<byte[]> s_chunkPool = ArrayPool<byte[]>.Shared;

    public static void Reconfigure(Func<FixedSizeArrayPool> factory)
    {
#if NET10_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(factory);
#else
        if (factory is null)
        {
            throw new ArgumentNullException(nameof(factory));
        }
#endif

        var oldPool = Interlocked.Exchange(
            ref s_pool,
            factory() ?? throw new InvalidOperationException("The factory must create a valid pool."));
        oldPool.Dispose();
        Log.ReconfiguredPool();
    }

    public static byte[] Rent(JsonMemoryKind kind)
    {
        var buffer = s_pool.Rent();
        Log.BufferRented(kind, bufferCount: 1);
        return buffer;
    }

    public static byte[][] RentRange(JsonMemoryKind kind, int requiredChunks)
    {
        var chunks = s_chunkPool.Rent(requiredChunks);

        for (var i = 0; i < requiredChunks; i++)
        {
            chunks[i] = s_pool.Rent();
        }

        Log.BufferReturned(kind, requiredChunks);
        return chunks;
    }

    public static void Return(JsonMemoryKind kind, byte[] chunk)
    {
        s_pool.Return(chunk);
        Log.BufferReturned(kind, 1);
    }

    public static void Return(JsonMemoryKind kind, byte[][] chunks, int usedChunks)
    {
#if NET10_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(chunks);
#else
        if (chunks is null)
        {
            throw new ArgumentNullException(nameof(chunks));
        }
#endif

        foreach (var chunk in chunks.AsSpan(0, usedChunks))
        {
            s_pool.Return(chunk);
        }

        Log.BufferReturned(kind, usedChunks);
    }

    public static void Return(JsonMemoryKind kind, List<byte[]> chunks)
    {
#if NET10_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(chunks);

        foreach (var chunk in CollectionsMarshal.AsSpan(chunks))
        {
            s_pool.Return(chunk);
        }
#else
        if (chunks is null)
        {
            throw new ArgumentNullException(nameof(chunks));
        }

        foreach (var chunk in chunks)
        {
            s_pool.Return(chunk);
        }
#endif

        Log.BufferReturned(kind, chunks.Count);
    }

    public static void Abandon(JsonMemoryKind kind, int count)
    {
        // The arrays are intentionally not returned to the pool: they may still be in use by
        // abandoned work, so they must not be handed to another renter. We only correct the
        // outstanding-buffer accounting and let the arrays be collected once their holders release
        // them.
        s_pool.Abandon(count);
        Log.BufferAbandoned(kind, count);
    }
}
