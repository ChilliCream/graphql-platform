using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Transport.Formatters;

namespace HotChocolate.Fusion.Execution.Clients;

internal static class OperationResultSerializer
{
    // TODO : At the moment the source schema and the gateway use different arenas and things
    // need to be reparsed and copied. If the in-memory model gets some traction we should
    // consider sharing arenas, and remove the need to copy and reparse.
    public static SourceResultDocument SerializeToDocument(
        IMemoryArena arena,
        OperationResult operationResult,
        JsonResultFormatter formatter)
    {
        // Format the result directly into the document's own gap-free arena segments, then parse
        // those bytes in place without an intermediate staging buffer or extra copy.
        using var writer = new ArenaBufferWriter(arena);
        formatter.Format(operationResult, writer);
        return SourceResultDocument.ParseFilled(
            arena,
            writer.Segments,
            writer.UsedChunks,
            writer.LastLength);
    }
}
