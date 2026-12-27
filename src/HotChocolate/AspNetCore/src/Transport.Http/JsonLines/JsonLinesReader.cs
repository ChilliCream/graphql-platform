#if FUSION
using System.Buffers;
using System.Runtime.CompilerServices;
using HotChocolate.Buffers;
using HotChocolate.Fusion.Text.Json;
#else
using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HotChocolate.Buffers;
#endif

#if FUSION
namespace HotChocolate.Fusion.Transport.Http;
#else
namespace HotChocolate.Transport.Http;
#endif

#if FUSION
/// <summary>
/// Reads the JSON Lines response of a source schema. Every line of the response is a record that holds
/// one GraphQL result, and the reader returns each record as a parsed document.
/// </summary>
internal sealed class JsonLinesReader(
    HttpResponseMessage message,
    IMemoryArenaSource arenaSource,
    TimeSpan readTimeout,
    TimeProvider timeProvider,
    SourceResultShapeSelector shapes)
    : IAsyncEnumerable<SourceResultDocument>
{
    /// <summary>
    /// The longest record that a document keeps in one piece of memory. A longer record is spread over
    /// several chunks.
    /// </summary>
    private const int MaxSingleSpanRecordLength = 16 * 1024;

    /// <summary>
    /// The normal size of the scratch buffer, the pooled buffer that the response is read into. The
    /// buffer doubles when a record does not fit.
    /// </summary>
    private const int ScratchBufferLength = 16 * 1024;

    public async IAsyncEnumerator<SourceResultDocument> GetAsyncEnumerator(
        CancellationToken cancellationToken = default)
    {
        var responseStream = await message.Content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        var stream = readTimeout == Timeout.InfiniteTimeSpan
            ? responseStream
            : new ReadTimeoutStream(responseStream, readTimeout, timeProvider);
        await using var streamDisposal = stream.ConfigureAwait(false);

        // An arena is the memory that parsed documents live in. A batch response keeps all its results
        // in the arena of one request, while a subscription gives every event an arena of its own.
        var sharesArena = arenaSource is IFixedMemoryArenaSource;

        // A read can stop in the middle of a record. The first pending bytes of the scratch buffer are
        // that unfinished record, and the next read is placed behind them.
        byte[]? scratch = null;
        var pending = 0;

        // True when the reader should not hold the scratch buffer while it waits for data. A source
        // schema can take long to send its first bytes, and a subscription can pause between events.
        var waitsWithoutBuffer = true;

        try
        {
            // Each round reads once, returns the records that are complete and keeps the rest of an
            // unfinished record for the next round.
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // The buffer is empty. It goes back to the pool when the reader is about to wait for data,
                // or when a long record made it grow, so the next read starts with the normal size.
                if (pending == 0
                    && scratch is not null
                    && (waitsWithoutBuffer || scratch.Length > ScratchBufferLength))
                {
                    ArrayPool<byte>.Shared.Return(scratch);
                    scratch = null;
                }

                if (pending == 0 && waitsWithoutBuffer)
                {
                    // This read asks for zero bytes. It takes nothing and returns once the response has
                    // data or has ended, so a response that is not sending yet holds no buffer.
                    await stream.ReadAsync(Memory<byte>.Empty, cancellationToken).ConfigureAwait(false);
                }

                // After its first bytes a batch response is read directly, and the reader keeps its buffer
                // until the response ends. A subscription waits again each time its buffer is empty.
                waitsWithoutBuffer = !sharesArena;
                scratch ??= ArrayPool<byte>.Shared.Rent(ScratchBufferLength);

                if (pending == scratch.Length)
                {
                    // The buffer is full and the record has not ended yet, so the buffer doubles.
                    if (scratch.Length > Array.MaxLength / 2)
                    {
                        throw ThrowHelper.SourceResultDocumentTooLarge();
                    }

                    var grown = ArrayPool<byte>.Shared.Rent(scratch.Length * 2);
                    scratch.AsSpan(0, pending).CopyTo(grown);
                    ArrayPool<byte>.Shared.Return(scratch);
                    scratch = grown;
                }

                var bytesRead = await stream
                    .ReadAsync(scratch.AsMemory(pending), cancellationToken)
                    .ConfigureAwait(false);

                if (bytesRead == 0)
                {
                    // The response has ended. Bytes that are left are a last record without a line feed.
                    if (!IsWhitespaceOnly(scratch.AsSpan(0, pending)))
                    {
                        var finalDocument = CopyAndParse(
                            arenaSource.GetNextArena(),
                            scratch.AsSpan(0, pending),
                            shapes);
                        yield return finalDocument;
                    }

                    yield break;
                }

                var length = pending + bytesRead;

                // Only the new bytes are searched, the pending bytes are known to hold no line feed.
                var lastNewline = scratch.AsSpan(pending, bytesRead).LastIndexOf((byte)'\n');

                if (lastNewline < 0)
                {
                    // The record has not ended yet. Its bytes stay in the buffer for the next read.
                    pending = length;
                    continue;
                }

                // The buffer holds complete records up to this position. Behind it starts a record that
                // the next read continues.
                var completeEnd = pending + lastNewline + 1;

                // A batch response with at most 16 kB of complete records: they are copied into the arena
                // in one step and each record is parsed where it lies. Anything else takes the path below.
                if (sharesArena && completeEnd <= MaxSingleSpanRecordLength)
                {
                    // Blank lines in front are left out, so a read of only blank lines copies nothing.
                    var blockStart = SkipBlankLines(scratch.AsSpan(0, completeEnd));
                    var arena = arenaSource.GetNextArena();
                    var block = default(MemorySegment);

                    if (blockStart < completeEnd)
                    {
                        block = arena.Rent(completeEnd - blockStart);
                        scratch.AsSpan(blockStart, completeEnd - blockStart).CopyTo(block.Span);
                    }

                    // The start of the next record moves to the front of the buffer.
                    pending = length - completeEnd;
                    scratch.AsSpan(completeEnd, pending).CopyTo(scratch);

                    var lineStart = 0;

                    while (lineStart < block.Length)
                    {
                        var lineEnd = lineStart + block.Span[lineStart..].IndexOf((byte)'\n');

                        if (!IsWhitespaceOnly(block.Span[lineStart..lineEnd]))
                        {
                            var document = ParseInPlace(arena, block, lineStart, lineEnd - lineStart, shapes);
                            yield return document;
                        }

                        lineStart = lineEnd + 1;
                    }

                    continue;
                }

                // Every record is copied on its own into the arena of its document. The first line feed
                // is in the new bytes, so the search for it starts behind the pending bytes.
                var recordStart = 0;
                var searchStart = pending;

                while (recordStart < completeEnd)
                {
                    var recordEnd = searchStart
                        + scratch.AsSpan(searchStart, completeEnd - searchStart).IndexOf((byte)'\n');

                    if (!IsWhitespaceOnly(scratch.AsSpan(recordStart, recordEnd - recordStart)))
                    {
                        var document = CopyAndParse(
                            arenaSource.GetNextArena(),
                            scratch.AsSpan(recordStart, recordEnd - recordStart),
                            shapes);
                        yield return document;
                    }

                    recordStart = recordEnd + 1;
                    searchStart = recordStart;
                }

                // The start of the next record moves to the front of the buffer.
                pending = length - completeEnd;
                scratch.AsSpan(completeEnd, pending).CopyTo(scratch);
            }
        }
        finally
        {
            if (scratch is not null)
            {
                ArrayPool<byte>.Shared.Return(scratch);
            }
        }
    }

    /// <summary>
    /// Parses a record that already lies in the arena, without copying it.
    /// </summary>
    private static SourceResultDocument ParseInPlace(
        IMemoryArena arena,
        MemorySegment block,
        int start,
        int length,
        SourceResultShapeSelector shapes)
    {
        var segments = arena.RentSegmentTable(1);
        var record = segments[0] = new MemorySegment(block.Buffer, block.Offset + start, length);

        return SourceResultDocument.ParseFilled(
            arena,
            segments,
            usedChunks: 1,
            lastLength: length,
            shapes.GetShape(record.Span));
    }

    /// <summary>
    /// Copies a record into the arena and parses the copy.
    /// </summary>
    private static SourceResultDocument CopyAndParse(
        IMemoryArena arena,
        ReadOnlySpan<byte> record,
        SourceResultShapeSelector shapes)
    {
        var length = record.Length;
        var shape = shapes.GetShape(record);

        if (length > 0 && length <= MaxSingleSpanRecordLength)
        {
            // A short record is kept in one piece.
            var buffer = arena.Rent(length);
            record.CopyTo(buffer.Span);

            var segments = arena.RentSegmentTable(1);
            segments[0] = buffer;

            return SourceResultDocument.ParseFilled(
                arena,
                segments,
                usedChunks: 1,
                lastLength: length,
                shape);
        }

        // A long record is spread over chunks that grow in size (1 kB, 2 kB, 4 kB and so on). This is
        // the layout a document expects, because it finds a value by its chunk and its position there.
        var chunks = arena.RentSegmentTable(64);
        var chunkIndex = 0;
        var chunkSize = SourceResultDocument.GetDataChunkSize(chunkIndex);
        var current = chunks[chunkIndex] = arena.Rent(chunkSize);
        var currentChunkPosition = 0;
        var recordOffset = 0;

        while (recordOffset < length)
        {
            var spaceInCurrentChunk = chunkSize - currentChunkPosition;
            var bytesToCopy = Math.Min(spaceInCurrentChunk, length - recordOffset);

            record.Slice(recordOffset, bytesToCopy).CopyTo(current.Span[currentChunkPosition..]);
            currentChunkPosition += bytesToCopy;
            recordOffset += bytesToCopy;

            if (currentChunkPosition == chunkSize)
            {
                // The chunk is full, so the copy goes on in the next chunk.
                if (chunkIndex + 1 >= SourceResultDocument.DataMaxChunks)
                {
                    throw ThrowHelper.SourceResultDocumentTooLarge();
                }

                if (chunkIndex + 1 >= chunks.Length)
                {
                    arena.GrowSegmentTable(ref chunks);
                }

                chunkIndex++;
                chunkSize = SourceResultDocument.GetDataChunkSize(chunkIndex);
                current = chunks[chunkIndex] = arena.Rent(chunkSize);
                currentChunkPosition = 0;
            }
        }

        return SourceResultDocument.ParseFilled(
            arena,
            chunks,
            usedChunks: chunkIndex + 1,
            lastLength: currentChunkPosition,
            shape);
    }

    /// <summary>
    /// Gets the position of the first line that holds more than whitespace, or the length of
    /// <paramref name="span"/> when every line is blank.
    /// </summary>
    private static int SkipBlankLines(ReadOnlySpan<byte> span)
    {
        var lineStart = 0;

        for (var i = 0; i < span.Length; i++)
        {
            var b = span[i];

            if (b == (byte)'\n')
            {
                lineStart = i + 1;
            }
            else if (b != (byte)' ' && b != (byte)'\t' && b != (byte)'\r')
            {
                return lineStart;
            }
        }

        return span.Length;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsWhitespaceOnly(ReadOnlySpan<byte> span)
    {
        foreach (var b in span)
        {
            if (b != (byte)' ' && b != (byte)'\t' && b != (byte)'\r')
            {
                return false;
            }
        }
        return true;
    }
}
#else
internal sealed class JsonLinesReader(
    HttpResponseMessage message,
    TimeSpan readTimeout,
    TimeProvider timeProvider)
    : IAsyncEnumerable<OperationResult>
{
    private static readonly StreamPipeReaderOptions s_options = new(
        pool: MemoryPool<byte>.Shared,
        bufferSize: 16 * 1024,
        minimumReadSize: 1,
        leaveOpen: true,
        useZeroByteReads: true);

    public async IAsyncEnumerator<OperationResult> GetAsyncEnumerator(
        CancellationToken cancellationToken = default)
    {
        var responseStream = await message.Content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        var stream = readTimeout == Timeout.InfiniteTimeSpan
            ? responseStream
            : new ReadTimeoutStream(responseStream, readTimeout, timeProvider);
        await using var streamDisposal = stream.ConfigureAwait(false);
        var reader = PipeReader.Create(stream, s_options);

        try
        {
            ReadResult result;
            do
            {
                result = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                if (result.IsCanceled)
                {
                    yield break;
                }

                var buffer = result.Buffer;
                var consumed = buffer.Start;
                var examined = buffer.End;

                do
                {
                    var position = buffer.PositionOf((byte)'\n');
                    if (position is null)
                    {
                        // Mark what we've examined but not consumed
                        examined = buffer.End;
                        break;
                    }

                    var line = buffer.Slice(0, position.Value);

                    // Skip empty lines
                    if (!IsEmptyLine(line))
                    {
                        var document = ParseDocument(line);
                        yield return OperationResult.Parse(document);
                    }

                    // Move past the processed line
                    var nextPosition = buffer.GetPosition(1, position.Value);
                    consumed = nextPosition;
                    buffer = buffer.Slice(nextPosition);
                } while (!buffer.IsEmpty);

                // The body has ended, so the bytes after the last line feed are the last record.
                if (result.IsCompleted && !IsEmptyLine(buffer))
                {
                    var document = ParseDocument(buffer);
                    yield return OperationResult.Parse(document);
                    consumed = buffer.End;
                }

                // Tell the reader how much we've consumed and examined
                reader.AdvanceTo(consumed, examined);
            } while (!result.IsCompleted);
        }
        finally
        {
            await reader.CompleteAsync().ConfigureAwait(false);
        }
    }

    private static JsonDocumentOwner ParseDocument(ReadOnlySequence<byte> lineBuffer)
    {
        var requiredSize = (int)lineBuffer.Length;
        var buffer = new PooledArrayWriter(requiredSize);
        lineBuffer.CopyTo(buffer.GetSpan(requiredSize));
        buffer.Advance(requiredSize);
        return new JsonDocumentOwner(JsonDocument.Parse(buffer.WrittenMemory), buffer);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsEmptyLine(ReadOnlySequence<byte> lineBuffer)
    {
        if (lineBuffer.IsEmpty)
        {
            return true;
        }

        if (lineBuffer.IsSingleSegment)
        {
            var span = lineBuffer.First.Span;
            return IsWhitespaceOnly(span);
        }

        var position = lineBuffer.Start;
        while (lineBuffer.TryGet(ref position, out var memory))
        {
            if (!IsWhitespaceOnly(memory.Span))
            {
                return false;
            }
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsWhitespaceOnly(ReadOnlySpan<byte> span)
    {
        foreach (var b in span)
        {
            if (b != (byte)' ' && b != (byte)'\t' && b != (byte)'\r')
            {
                return false;
            }
        }
        return true;
    }
}
#endif
