using System.Text.Json;
using static HotChocolate.Fusion.Text.Json.SourceResultDocument;

namespace HotChocolate.Fusion.Text.Json;

public sealed class SourceResultDocumentReadOnlyMetaDbTests
{
    [Fact]
    public void GetChunkRows_Should_ReadTheRowsOfGet_When_RowsSpanSeveralChunks()
    {
        // arrange
        var rowCount = Cursor.RowsPerChunkFor(0) + Cursor.RowsPerChunkFor(1) + 10;
        var metaDb = FillAndFreeze(rowCount, out var cursors);

        // act
        var viaGet = new List<(int Location, int SizeOrLength)>();
        var viaChunkRows = new List<(int Location, int SizeOrLength)>();

        foreach (var cursor in cursors)
        {
            var row = metaDb.Get(cursor);
            viaGet.Add((row.Location, row.SizeOrLength));

            row = metaDb.GetChunkRows(cursor.Chunk)[cursor.Row];
            viaChunkRows.Add((row.Location, row.SizeOrLength));
        }

        // assert
        Assert.Equal(viaGet, viaChunkRows);
        Assert.Equal(Enumerable.Range(0, rowCount).Select(i => (i, i * 2)), viaChunkRows);
    }

    [Fact]
    public void GetChunkRows_Should_HoldTheRowsOfTheChunk_When_ChunkIsFull()
    {
        // arrange
        var rowCount = Cursor.RowsPerChunkFor(0) + 1;
        var metaDb = FillAndFreeze(rowCount, out _);

        // act
        var firstChunk = metaDb.GetChunkRows(0);

        // assert
        Assert.Equal(Cursor.RowsPerChunkFor(0), firstChunk.Length);
    }

    private static ReadOnlyMetaDb FillAndFreeze(int rowCount, out List<Cursor> cursors)
    {
        var metaDb = MetaDb.CreateForEstimatedRows(CommonTestExtensions.CreateArena(), rowCount);
        var writer = new MetaDb.RowWriter(ref metaDb);
        cursors = [];

        for (var i = 0; i < rowCount; i++)
        {
            cursors.Add(writer.NextCursor);
            writer.Append(ref metaDb, JsonTokenType.Number, i, i * 2, 1, false);
        }

        writer.Complete(ref metaDb);
        return metaDb.Freeze();
    }
}
