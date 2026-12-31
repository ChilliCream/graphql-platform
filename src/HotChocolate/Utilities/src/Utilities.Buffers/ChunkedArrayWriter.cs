using System.Buffers;
using System.Runtime.CompilerServices;
#if NET10_0_OR_GREATER
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
#endif

namespace HotChocolate.Buffers;

/// <summary>
/// An <see cref="IBufferWriter{T}"/> that grows by renting additional fixed-size chunks
/// from <see cref="JsonMemory"/> instead of resizing and copying like <see cref="PooledArrayWriter"/>.
/// Uses cursor-based addressing where a single <see cref="int"/> location maps to a chunk index
/// and offset via shift and mask operations on <see cref="JsonMemory.BufferSize"/>.
/// </summary>
internal sealed class ChunkedArrayWriter : IBufferWriter<byte>, IDisposable
{
    private const int BufferSize = JsonMemory.BufferSize;
    private const int BufferMask = BufferSize - 1;
    private const int BufferShift = 17; // log2(131072) = 17
    private const int DefaultScratchSize = 128;
#if NET10_0_OR_GREATER
    private const int SimdThreshold = 64;
#endif

    private readonly JsonMemoryKind _memoryKind;
    private byte[][] _chunks;
    private int _chunkCount;
    private int _currentChunk;
    private int _currentChunkOffset;
    private byte[] _scratch = [];
    private bool _advanceFromScratch;
    private bool _disposed;

    public ChunkedArrayWriter(JsonMemoryKind memoryKind = JsonMemoryKind.Variables)
    {
        _memoryKind = memoryKind;
        _chunks = ArrayPool<byte[]>.Shared.Rent(4);
        _chunks[0] = JsonMemory.Rent(memoryKind);
        _chunkCount = 1;
    }

    /// <summary>
    /// Gets the current write position as a flat cursor.
    /// </summary>
    public int Position
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_currentChunk << BufferShift) + _currentChunkOffset;
    }

    /// <summary>
    /// Gets the total number of bytes written.
    /// </summary>
    public int Length => Position;

    internal bool IsDisposed => _disposed;

    /// <summary>
    /// Overwrites an already advanced segment without changing the current write position.
    /// Handles segments that span chunk boundaries.
    /// </summary>
    public void WriteAt(int location, ReadOnlySpan<byte> source)
    {
#if NETSTANDARD2_0
        if (_disposed)
        {
            throw new ObjectDisposedException(typeof(ChunkedArrayWriter).FullName);
        }
#else
        ObjectDisposedException.ThrowIf(_disposed, this);
#endif

        if ((uint)location > (uint)Length)
        {
            throw new ArgumentOutOfRangeException(nameof(location));
        }

        if (source.Length > Length - location)
        {
            throw new ArgumentException(
                "The source does not fit within the advanced range.",
                nameof(source));
        }

        var remaining = source;
        var chunkIndex = location >> BufferShift;
        var offsetInChunk = location & BufferMask;

        while (!remaining.IsEmpty)
        {
            var length = Math.Min(remaining.Length, BufferSize - offsetInChunk);
#pragma warning disable IDE0057 // Use range operator -- Not available in netstandard2.0.
            remaining.Slice(0, length).CopyTo(
                _chunks[chunkIndex].AsSpan(offsetInChunk, length));
            remaining = remaining.Slice(length);
#pragma warning restore IDE0057 // Use range operator
            chunkIndex++;
            offsetInChunk = 0;
        }
    }

    /// <inheritdoc />
    public Span<byte> GetSpan(int sizeHint = 0)
    {
        var size = sizeHint < 1 ? DefaultScratchSize : sizeHint;
        var chunk = _chunks[_currentChunk];
        var remaining = BufferSize - _currentChunkOffset;
        _advanceFromScratch = false;

        if (remaining == 0)
        {
            MoveToNextChunk();
            chunk = _chunks[_currentChunk];
            remaining = BufferSize;
        }

        if (size <= remaining)
        {
            return chunk.AsSpan(_currentChunkOffset);
        }

        // The requested size exceeds the remaining space in this chunk.
        // Return a scratch buffer; on Advance we copy into chunks.
        if (size > _scratch.Length)
        {
            ReturnScratch();
            _scratch = ArrayPool<byte>.Shared.Rent(size);
        }

        _advanceFromScratch = true;
        return _scratch.AsSpan(0, size);
    }

    /// <inheritdoc />
    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        var size = sizeHint < 1 ? DefaultScratchSize : sizeHint;
        var chunk = _chunks[_currentChunk];
        var remaining = BufferSize - _currentChunkOffset;
        _advanceFromScratch = false;

        if (remaining == 0)
        {
            MoveToNextChunk();
            chunk = _chunks[_currentChunk];
            remaining = BufferSize;
        }

        if (size <= remaining)
        {
            return chunk.AsMemory(_currentChunkOffset);
        }

        if (size > _scratch.Length)
        {
            ReturnScratch();
            _scratch = ArrayPool<byte>.Shared.Rent(size);
        }

        _advanceFromScratch = true;
        return _scratch.AsMemory(0, size);
    }

    /// <inheritdoc />
    public void Advance(int count)
    {
        if (!_advanceFromScratch)
        {
            _currentChunkOffset += count;
            return;
        }

        _advanceFromScratch = false;
        var source = _scratch.AsSpan(0, count);

        while (source.Length > 0)
        {
            var chunk = _chunks[_currentChunk];
            var remaining = BufferSize - _currentChunkOffset;

            if (remaining == 0)
            {
                MoveToNextChunk();
                chunk = _chunks[_currentChunk];
                remaining = BufferSize;
            }

            var take = Math.Min(source.Length, remaining);
#pragma warning disable IDE0057 // Use range operator -- not supported in .NET Standard 2.0.
            source.Slice(0, take).CopyTo(chunk.AsSpan(_currentChunkOffset, take));
            _currentChunkOffset += take;
            source = source.Slice(take);
#pragma warning restore IDE0057 // Use range operator
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<byte> Read(ref int start, ref int length)
    {
        var chunkIndex = start >> BufferShift;
        var offsetInChunk = start & BufferMask;
        var available = BufferSize - offsetInChunk;

        if (available >= length)
        {
            var span = _chunks[chunkIndex].AsSpan(offsetInChunk, length);
            length = 0;
            return span;
        }

        start = (chunkIndex + 1) << BufferShift;
        length -= available;
        return _chunks[chunkIndex].AsSpan(offsetInChunk, available);
    }

    /// <summary>
    /// Reads as much data as possible from the chunk at the given location, mirroring
    /// <see cref="Read"/> for callers that hand the data to an API that takes memory.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlyMemory<byte> ReadMemory(ref int start, ref int length)
    {
        var chunkIndex = start >> BufferShift;
        var offsetInChunk = start & BufferMask;
        var available = BufferSize - offsetInChunk;

        if (available >= length)
        {
            var memory = _chunks[chunkIndex].AsMemory(offsetInChunk, length);
            length = 0;
            return memory;
        }

        start = (chunkIndex + 1) << BufferShift;
        length -= available;
        return _chunks[chunkIndex].AsMemory(offsetInChunk, available);
    }

    /// <summary>
    /// Gets <paramref name="length"/> written bytes at <paramref name="start"/> as a sequence over
    /// the chunks that hold them.
    /// </summary>
    public ReadOnlySequence<byte> GetSequence(int start, int length)
    {
        var first = ReadMemory(ref start, ref length);

        if (length == 0)
        {
            return new ReadOnlySequence<byte>(first);
        }

        var firstSegment = new MemorySequenceSegment(first);
        var lastSegment = firstSegment;

        do
        {
            lastSegment = lastSegment.Append(ReadMemory(ref start, ref length));
        }
        while (length > 0);

        return new ReadOnlySequence<byte>(firstSegment, 0, lastSegment, lastSegment.Memory.Length);
    }

    /// <summary>
    /// Compares an external span against a written segment at the specified location.
    /// Handles segments that span chunk boundaries.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool SequenceEqual(ReadOnlySpan<byte> span, int location, int length)
    {
        if (span.Length != length)
        {
            return false;
        }

        if (length == 0)
        {
            return true;
        }

        var chunkIndex = location >> BufferShift;
        var offsetInChunk = location & BufferMask;
        var availableInChunk = BufferSize - offsetInChunk;

        // Fast path: segment is entirely within one chunk.
        if (availableInChunk >= length)
        {
            return span.SequenceEqual(
                _chunks[chunkIndex].AsSpan(offsetInChunk, length));
        }

        return SequenceEqualMultiChunk(span, chunkIndex, offsetInChunk, length);
    }

    private bool SequenceEqualMultiChunk(
        ReadOnlySpan<byte> span,
        int chunkIndex,
        int offsetInChunk,
        int remaining)
    {
        var spanOffset = 0;

        while (remaining > 0)
        {
            var available = BufferSize - offsetInChunk;
            var toCompare = Math.Min(remaining, available);

            if (!span.Slice(spanOffset, toCompare).SequenceEqual(
                    _chunks[chunkIndex].AsSpan(offsetInChunk, toCompare)))
            {
                return false;
            }

            spanOffset += toCompare;
            remaining -= toCompare;
            chunkIndex++;
            offsetInChunk = 0;
        }

        return true;
    }

    /// <summary>
    /// Compares two written segments for equality.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool SequenceEqual(int locationA, int locationB, int length)
    {
        if (locationA == locationB)
        {
            return true;
        }

        if (length == 0)
        {
            return true;
        }

        var chunkA = locationA >> BufferShift;
        var offsetA = locationA & BufferMask;
        var availA = BufferSize - offsetA;
        var chunkB = locationB >> BufferShift;
        var offsetB = locationB & BufferMask;
        var availB = BufferSize - offsetB;

        // Fast path: both segments within their respective single chunks.
        if (availA >= length && availB >= length)
        {
            return _chunks[chunkA].AsSpan(offsetA, length).SequenceEqual(
                _chunks[chunkB].AsSpan(offsetB, length));
        }

        return SequenceEqualMultiChunkTwoSegments(chunkA, offsetA, chunkB, offsetB, length);
    }

    private bool SequenceEqualMultiChunkTwoSegments(
        int chunkA, int offsetA,
        int chunkB, int offsetB,
        int remaining)
    {
        while (remaining > 0)
        {
            var availA = BufferSize - offsetA;
            var availB = BufferSize - offsetB;
            var toCompare = Math.Min(remaining, Math.Min(availA, availB));

            if (!_chunks[chunkA].AsSpan(offsetA, toCompare).SequenceEqual(
                    _chunks[chunkB].AsSpan(offsetB, toCompare)))
            {
                return false;
            }

            remaining -= toCompare;
            offsetA += toCompare;
            offsetB += toCompare;

            if (offsetA >= BufferSize)
            {
                chunkA++;
                offsetA = 0;
            }

            if (offsetB >= BufferSize)
            {
                chunkB++;
                offsetB = 0;
            }
        }

        return true;
    }

    /// <summary>
    /// Computes a hash code for a written segment using <c>hash * 31 + b</c>.
    /// Handles segments that span chunk boundaries.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetHashCode(int location, int length)
    {
        if (length == 0)
        {
            return 0;
        }

        var chunkIndex = location >> BufferShift;
        var offsetInChunk = location & BufferMask;
        var availableInChunk = BufferSize - offsetInChunk;

        // Fast path: segment is entirely within one chunk.
        if (availableInChunk >= length)
        {
            return (int)(ComputeHashCore(
                0u, _chunks[chunkIndex].AsSpan(offsetInChunk, length)) & 0x7FFFFFFF);
        }

        return GetHashCodeMultiChunk(chunkIndex, offsetInChunk, length);
    }

    private int GetHashCodeMultiChunk(int chunkIndex, int offsetInChunk, int remaining)
    {
        var hash = 0u;

        while (remaining > 0)
        {
            var toHash = Math.Min(remaining, BufferSize - offsetInChunk);
            hash = ComputeHashCore(hash, _chunks[chunkIndex].AsSpan(offsetInChunk, toHash));
            remaining -= toHash;
            chunkIndex++;
            offsetInChunk = 0;
        }

        return (int)(hash & 0x7FFFFFFF);
    }

    /// <summary>
    /// Continues <paramref name="hash"/> with <paramref name="bytes"/> using <c>hash * 31 + b</c>,
    /// so hashing a sequence piecewise gives the same result as hashing it at once.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint ComputeHashCore(uint hash, ReadOnlySpan<byte> bytes)
    {
#if NET10_0_OR_GREATER
        if (bytes.Length >= SimdThreshold)
        {
            return ComputeHashSimd(hash, bytes);
        }
#endif
        unchecked
        {
            foreach (var b in bytes)
            {
                hash = (hash * 31) + b;
            }
        }

        return hash;
    }

#if NET10_0_OR_GREATER
    private static uint ComputeHashSimd(uint hash, ReadOnlySpan<byte> bytes)
    {
        unchecked
        {
            const uint pow31_1 = 31;
            const uint pow31_2 = 31 * 31;
            const uint pow31_3 = 31 * 31 * 31;
            const uint pow31_4 = 31 * 31 * 31 * 31;
            const uint pow31_5 = pow31_4 * 31;
            const uint pow31_6 = pow31_5 * 31;
            const uint pow31_7 = pow31_6 * 31;
            const uint pow31_8 = pow31_7 * 31;

            ref var src = ref MemoryMarshal.GetReference(bytes);
            var i = 0;

            if (Vector256.IsHardwareAccelerated && bytes.Length >= 64)
            {
                var acc = Vector256<uint>.Zero;
                var mul = Vector256.Create(pow31_8);
                var simdEnd = bytes.Length & ~7;

                for (; i < simdEnd; i += 8)
                {
                    var raw = Vector128.CreateScalarUnsafe(
                        Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref src, i))).AsByte();
                    var (loShort, _) = Vector128.Widen(raw);
                    var (lo32, hi32) = Vector128.Widen(loShort);
                    var wide = Vector256.Create(lo32, hi32);

                    acc = (acc * mul) + wide;
                }

                var finalPow = Vector256.Create(
                    pow31_7, pow31_6, pow31_5, pow31_4,
                    pow31_3, pow31_2, pow31_1, 1u);
                acc *= finalPow;

                var sum128 = acc.GetLower() + acc.GetUpper();
                var t = sum128 + Vector128.Shuffle(sum128, Vector128.Create(2u, 3u, 0u, 1u));
                var simdResult = (t + Vector128.Shuffle(t, Vector128.Create(1u, 0u, 3u, 2u))).ToScalar();

                hash = (hash * Pow31(simdEnd)) + simdResult;
            }

            if (Vector128.IsHardwareAccelerated && bytes.Length - i >= 4)
            {
                var acc = Vector128<uint>.Zero;
                var mul = Vector128.Create(pow31_4);
                var simdEnd = i + ((bytes.Length - i) & ~3);
                var simdStart = i;

                for (; i < simdEnd; i += 4)
                {
                    var raw = Vector128.CreateScalarUnsafe(
                        Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref src, i))).AsByte();
                    var (loShort, _) = Vector128.Widen(raw);
                    var (wide, _) = Vector128.Widen(loShort);

                    acc = (acc * mul) + wide;
                }

                var finalPow = Vector128.Create(pow31_3, pow31_2, pow31_1, 1u);
                acc *= finalPow;

                var t = acc + Vector128.Shuffle(acc, Vector128.Create(2u, 3u, 0u, 1u));
                var simdResult = (t + Vector128.Shuffle(t, Vector128.Create(1u, 0u, 3u, 2u))).ToScalar();

                hash = (hash * Pow31(simdEnd - simdStart)) + simdResult;
            }

            // Scalar tail for remaining bytes.
            for (; i < bytes.Length; i++)
            {
                hash = (hash * 31) + Unsafe.Add(ref src, i);
            }

            return hash;
        }
    }

    private static uint Pow31(int n)
    {
        unchecked
        {
            var result = 1u;
            var b = 31u;

            while (n > 0)
            {
                if ((n & 1) != 0)
                {
                    result *= b;
                }

                b *= b;
                n >>= 1;
            }

            return result;
        }
    }
#endif

    /// <summary>
    /// Writes a previously written segment to the specified target buffer writer.
    /// Handles segments that span chunk boundaries.
    /// </summary>
    public void WriteTo(IBufferWriter<byte> target, int location, int length)
    {
#if NET10_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(target);
#else
        if (target is null)
        {
            throw new ArgumentNullException(nameof(target));
        }
#endif

        var remaining = length;
        var chunkIndex = location >> BufferShift;
        var offsetInChunk = location & BufferMask;

        while (remaining > 0)
        {
            var available = BufferSize - offsetInChunk;
            var toCopy = Math.Min(remaining, available);

            var destination = target.GetSpan(toCopy);
            _chunks[chunkIndex].AsSpan(offsetInChunk, toCopy).CopyTo(destination);
            target.Advance(toCopy);

            remaining -= toCopy;
            chunkIndex++;
            offsetInChunk = 0;
        }
    }

    /// <summary>
    /// Copies a written segment to the specified destination span.
    /// Handles segments that span chunk boundaries.
    /// </summary>
    public void CopyTo(Span<byte> destination, int location, int length)
    {
        if (destination.Length < length)
        {
            throw new ArgumentException("Destination span is too small.", nameof(destination));
        }

        var remaining = length;
        var chunkIndex = location >> BufferShift;
        var offsetInChunk = location & BufferMask;
        var destOffset = 0;

        while (remaining > 0)
        {
            var available = BufferSize - offsetInChunk;
            var toCopy = Math.Min(remaining, available);

            _chunks[chunkIndex].AsSpan(offsetInChunk, toCopy).CopyTo(destination.Slice(destOffset, toCopy));

            destOffset += toCopy;
            remaining -= toCopy;
            chunkIndex++;
            offsetInChunk = 0;
        }
    }

    /// <summary>
    /// Reads as much data as possible from the current chunk at the given location.
    /// If all requested data fits in one chunk, returns <c>true</c> and <paramref name="span"/>
    /// contains the complete segment. If the data crosses a chunk boundary, returns <c>false</c>,
    /// <paramref name="span"/> contains the portion from the first chunk, and
    /// <paramref name="remaining"/> / <paramref name="nextLocation"/> indicate where to continue.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryRead(
        int location,
        int length,
        out ReadOnlySpan<byte> span,
        out int remaining,
        out int nextLocation)
    {
        var chunkIndex = location >> BufferShift;
        var offsetInChunk = location & BufferMask;
        var available = BufferSize - offsetInChunk;

        if (available >= length)
        {
            span = _chunks[chunkIndex].AsSpan(offsetInChunk, length);
            remaining = 0;
            nextLocation = location + length;
            return true;
        }

        span = _chunks[chunkIndex].AsSpan(offsetInChunk, available);
        remaining = length - available;
        nextLocation = (chunkIndex + 1) << BufferShift;
        return false;
    }

    /// <summary>
    /// Resets the write position to a specific location.
    /// Used for rewinding after a duplicate is detected during dedup.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ResetTo(int position)
    {
        _currentChunk = position >> BufferShift;
        _currentChunkOffset = position & BufferMask;
        _advanceFromScratch = false;
    }

    /// <summary>
    /// Resets the write position to the beginning.
    /// All rented chunks are kept for reuse.
    /// </summary>
    public void Reset()
    {
        _currentChunk = 0;
        _currentChunkOffset = 0;
        _advanceFromScratch = false;
    }

    /// <summary>
    /// Transfers ownership of all data chunks to the caller and resets the writer.
    /// Returns the chunk array, the number of used chunks, and the byte count
    /// in the last chunk — ready to pass directly to
    /// <c>SourceResultDocument.Parse(dataChunks, lastLength, usedChunks, pooledMemory: true)</c>.
    /// After this call the writer is disposed and must not be used again.
    /// </summary>
    public (byte[][] DataChunks, int UsedChunks, int LastLength) DrainChunks()
    {
#if NETSTANDARD2_0
        if (_disposed)
        {
            throw new ObjectDisposedException(typeof(ChunkedArrayWriter).FullName!);
        }
#else
        ObjectDisposedException.ThrowIf(_disposed, this);
#endif

        int usedChunks;
        int lastLength;

        if (_currentChunkOffset > 0)
        {
            usedChunks = _currentChunk + 1;
            lastLength = _currentChunkOffset;
        }
        else if (_currentChunk > 0)
        {
            // Moved to a new chunk but nothing written to it — return unused chunk.
            usedChunks = _currentChunk;
            lastLength = BufferSize;
            JsonMemory.Return(_memoryKind, _chunks[_currentChunk]);
            _chunks[_currentChunk] = null!;
        }
        else
        {
            // Nothing written at all.
            usedChunks = 0;
            lastLength = 0;
        }

        // Return any pre-allocated chunks beyond the used range.
        for (var i = usedChunks; i < _chunkCount; i++)
        {
            // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
            if (_chunks[i] is not null)
            {
                JsonMemory.Return(_memoryKind, _chunks[i]);
                _chunks[i] = null!;
            }
        }

        var chunks = _chunks;

        // Reset state — writer is now effectively disposed.
        _chunks = [];
        _chunkCount = 0;
        _currentChunk = 0;
        _currentChunkOffset = 0;
        _advanceFromScratch = false;
        ReturnScratch();
        _disposed = true;

        return (chunks, usedChunks, lastLength);
    }

    /// <summary>
    /// Returns excess chunks beyond the first one.
    /// Call this when the owning store is returned to a pool.
    /// </summary>
    public void Clean()
    {
        for (var i = 1; i < _chunkCount; i++)
        {
            JsonMemory.Return(_memoryKind, _chunks[i]);
            _chunks[i] = null!;
        }

        _chunkCount = Math.Min(_chunkCount, 1);
        _currentChunk = 0;
        _currentChunkOffset = 0;
        _advanceFromScratch = false;
    }

    /// <summary>
    /// Returns all rented chunks and the chunk array to their pools.
    /// </summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            for (var i = 0; i < _chunkCount; i++)
            {
                JsonMemory.Return(_memoryKind, _chunks[i]);
                _chunks[i] = null!;
            }

            ArrayPool<byte[]>.Shared.Return(_chunks, clearArray: true);
            _chunkCount = 0;
            _currentChunk = 0;
            _currentChunkOffset = 0;
            _advanceFromScratch = false;
            ReturnScratch();
            _disposed = true;
        }
    }

    private void ReturnScratch()
    {
        if (_scratch.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(_scratch);
            _scratch = [];
        }
    }

    private void MoveToNextChunk()
    {
        _currentChunk++;
        _currentChunkOffset = 0;

        if (_currentChunk >= _chunks.Length)
        {
            var newChunks = ArrayPool<byte[]>.Shared.Rent(_chunks.Length * 2);
            Array.Copy(_chunks, newChunks, _chunkCount);
            ArrayPool<byte[]>.Shared.Return(_chunks, clearArray: true);
            _chunks = newChunks;
        }

        if (_currentChunk >= _chunkCount)
        {
            _chunks[_currentChunk] = JsonMemory.Rent(_memoryKind);
            _chunkCount = _currentChunk + 1;
        }
    }
}
