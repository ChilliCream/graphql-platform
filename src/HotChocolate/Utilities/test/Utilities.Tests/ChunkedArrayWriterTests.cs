using System.Buffers;
using HotChocolate.Buffers;

namespace HotChocolate.Utilities;

public sealed class ChunkedArrayWriterTests
{
    [Theory]
    [InlineData(JsonMemory.BufferSize - 20, 40)]
    [InlineData(JsonMemory.BufferSize, 40)]
    [InlineData(JsonMemory.BufferSize - 20, JsonMemory.BufferSize + 40)]
    public void WriteAt_Should_OverwriteAdvancedBytes_When_RangeCrossesChunks(
        int location,
        int patchLength)
    {
        // Arrange
        using var writer = new ChunkedArrayWriter();
        var length = location + patchLength + 17;
        var expected = new byte[length];
        WritePattern(expected, seed: 11);
        expected.CopyTo(writer.GetSpan(length));
        writer.Advance(length);

        var patch = new byte[patchLength];
        WritePattern(patch, seed: 41);
        patch.CopyTo(expected.AsSpan(location));
        var position = writer.Position;

        // Act
        writer.WriteAt(location, patch);
        var actual = new byte[length];
        writer.CopyTo(actual, 0, actual.Length);

        // Assert
        Assert.Equal(position, writer.Position);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Position_Should_ReportFlatByteCount_When_ChunkIsExactlyFull()
    {
        // Arrange
        // After an Advance that exactly fills a chunk the offset rests at the chunk
        // size until the next GetSpan rolls over; two full chunks park the writer on
        // an odd chunk index, where a bitwise position encoding loses the carry.
        using var writer = new ChunkedArrayWriter();
        writer.GetSpan(JsonMemory.BufferSize);
        writer.Advance(JsonMemory.BufferSize);
        var afterFirstChunk = writer.Position;
        writer.GetSpan(JsonMemory.BufferSize);
        writer.Advance(JsonMemory.BufferSize);

        // Act
        var afterSecondChunk = writer.Position;

        // Assert
        Assert.Equal(JsonMemory.BufferSize, afterFirstChunk);
        Assert.Equal(2 * JsonMemory.BufferSize, afterSecondChunk);
        Assert.Equal(2 * JsonMemory.BufferSize, writer.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Position_Should_AddressBytesWrittenAfterIt_When_TakenAtExactChunkBoundary(
        bool fillThroughScratch)
    {
        // Arrange
        // Fill two chunks so the writer rests at an odd chunk index with a full offset,
        // either by advancing exact chunk sizes or by a request that overflows the
        // remaining space and lands on the boundary through the scratch buffer.
        using var writer = new ChunkedArrayWriter();
        writer.GetSpan(JsonMemory.BufferSize);
        writer.Advance(JsonMemory.BufferSize);

        if (fillThroughScratch)
        {
            writer.GetSpan(JsonMemory.BufferSize - 16);
            writer.Advance(JsonMemory.BufferSize - 16);
            writer.GetSpan(32);
            writer.Advance(16);
        }
        else
        {
            writer.GetSpan(JsonMemory.BufferSize);
            writer.Advance(JsonMemory.BufferSize);
        }

        var payload = new byte[64];
        WritePattern(payload, seed: 23);

        // Act
        var location = writer.Position;
        payload.CopyTo(writer.GetSpan(payload.Length));
        writer.Advance(payload.Length);
        var actual = new byte[payload.Length];
        writer.CopyTo(actual, location, payload.Length);

        // Assert
        Assert.Equal(2 * JsonMemory.BufferSize, location);
        Assert.Equal(payload, actual);
    }

    [Fact]
    public void WriteAt_Should_AllowEmptyPatch_When_LocationEqualsLength()
    {
        // Arrange
        using var writer = new ChunkedArrayWriter();
        writer.Advance(7);

        // Act
        writer.WriteAt(writer.Length, []);

        // Assert
        Assert.Equal(7, writer.Position);
    }

    [Fact]
    public void WriteAt_Should_RejectRange_When_RangeWasNotAdvanced()
    {
        // Arrange
        using var writer = new ChunkedArrayWriter();
        writer.Advance(8);

        // Act
        var negative = Record.Exception(() => writer.WriteAt(-1, [1]));
        var pastEnd = Record.Exception(() => writer.WriteAt(9, []));
        var overlapsEnd = Record.Exception(() => writer.WriteAt(7, [1, 2]));

        // Assert
        Assert.IsType<ArgumentOutOfRangeException>(negative);
        Assert.IsType<ArgumentOutOfRangeException>(pastEnd);
        Assert.IsType<ArgumentException>(overlapsEnd);
    }

    [Fact]
    public void WriteAt_Should_UseCurrentAdvancedRange_When_WriterWasReset()
    {
        // Arrange
        using var writer = new ChunkedArrayWriter();
        writer.Advance(16);
        writer.Reset();

        // Act
        var exception = Record.Exception(() => writer.WriteAt(0, [1]));

        // Assert
        Assert.IsType<ArgumentException>(exception);
    }

    [Fact]
    public void WriteAt_Should_RejectPatch_When_WriterIsDisposed()
    {
        // Arrange
        var writer = new ChunkedArrayWriter();
        writer.Advance(1);
        writer.Dispose();

        // Act
        var exception = Record.Exception(() => writer.WriteAt(0, [1]));

        // Assert
        Assert.IsType<ObjectDisposedException>(exception);
    }

    [Fact]
    public void GetSpan_Should_RoundTripScratchBytes_When_RequestSpansChunksAndScratchGrows()
    {
        // Arrange
        var writer = new ChunkedArrayWriter();
        const int prefixLength = JsonMemory.BufferSize - 16;
        var prefix = writer.GetSpan(prefixLength);
        prefix[..prefixLength].Fill(0x5A);
        writer.Advance(prefixLength);

        const int firstScratchSize = 64;
        var firstScratch = writer.GetSpan(firstScratchSize);
        WritePattern(firstScratch[..firstScratchSize], seed: 17);
        writer.Advance(firstScratchSize);

        var expected = new byte[JsonMemory.BufferSize + 97];
        WritePattern(expected, seed: 29);

        // Act
        var location = writer.Position;
        var secondScratch = writer.GetSpan(expected.Length);
        expected.CopyTo(secondScratch);
        writer.Advance(expected.Length);

        var actual = new byte[expected.Length];
        writer.CopyTo(actual, location, actual.Length);
        var exception = Record.Exception(writer.Dispose);

        // Assert
        Assert.Equal(expected, actual);
        Assert.Null(exception);
    }

    [Fact]
    public void GetSequence_Should_ReturnWrittenBytes_When_RangeSpansChunks()
    {
        // Arrange
        using var writer = new ChunkedArrayWriter();
        writer.GetSpan(JsonMemory.BufferSize - 4);
        writer.Advance(JsonMemory.BufferSize - 4);
        var start = writer.Position;
        "abcdefghij"u8.CopyTo(writer.GetSpan(10));
        writer.Advance(10);

        // Act
        var sequence = writer.GetSequence(start, 10);

        // Assert
        Assert.False(sequence.IsSingleSegment);
        Assert.Equal("abcdefghij"u8.ToArray(), sequence.ToArray());
    }

    private static void WritePattern(Span<byte> span, int seed)
    {
        for (var i = 0; i < span.Length; i++)
        {
            span[i] = (byte)((seed + (i * 31)) & 0xFF);
        }
    }
}
