using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Text.Json;

namespace HotChocolate.Fusion.Text.Json;

public sealed partial class CompositeResultDocument : IRawJsonFormatter
{
    public void WriteDataTo(JsonWriter jsonWriter)
    {
        if (HasNullMarkers)
        {
            var formatter = new NullMarkerRawJsonFormatter(this, jsonWriter);
            formatter.Write();
        }
        else if (MinimizedRawJsonFormatter.CanWrite(jsonWriter))
        {
            var formatter = new MinimizedRawJsonFormatter(this, useNameTables: true);
            formatter.Write(jsonWriter);
        }
        else
        {
            var formatter = new RawJsonFormatter(this, jsonWriter);
            formatter.Write();
        }
    }

    internal readonly ref struct RawJsonFormatter(CompositeResultDocument document, JsonWriter writer)
    {
        public void Write()
        {
            var root = Cursor.CreateZero();
            var row = document._metaDb.Get(root);

            if (row.TokenType is ElementTokenType.Null
                || (ElementFlags.Invalidated & row.Flags) == ElementFlags.Invalidated)
            {
                writer.WriteNullValue();
            }
            else
            {
                WriteObject(root, row);
            }
        }

        public void WriteValue(Cursor cursor, DbRow row)
        {
            var tokenType = row.TokenType;

            // Inline reference resolution
            if (tokenType is ElementTokenType.Reference)
            {
                cursor = new Cursor(row.Location);
                row = document._metaDb.Get(cursor);
                tokenType = row.TokenType;
            }

            Debug.Assert(tokenType is not ElementTokenType.Reference);
            Debug.Assert(tokenType is not ElementTokenType.EndObject);
            Debug.Assert(tokenType is not ElementTokenType.EndArray);
            var isSourceResult = (ElementFlags.SourceResult & row.Flags) == ElementFlags.SourceResult;

            switch (tokenType)
            {
                case ElementTokenType.StartObject:
                    if (isSourceResult)
                    {
                        WriteSourceValue(row);
                    }
                    else
                    {
                        WriteObject(cursor, row);
                    }
                    break;

                case ElementTokenType.StartArray:
                    if (isSourceResult)
                    {
                        WriteSourceValue(row);
                    }
                    else
                    {
                        WriteArray(cursor, row);
                    }
                    break;

                case ElementTokenType.None:
                case ElementTokenType.Null:
                    writer.WriteNullValue();
                    break;

                case ElementTokenType.True:
                    writer.WriteBooleanValue(true);
                    break;

                case ElementTokenType.False:
                    writer.WriteBooleanValue(false);
                    break;

                case ElementTokenType.String:
                    if (isSourceResult)
                    {
                        document._sources[row.SourceDocumentId]
                            .WriteRawStringValueTo(writer, row.Location, row.SizeOrLength);
                    }
                    else
                    {
                        writer.WriteStringValue(document.ReadRawValue(row), skipEscaping: true);
                    }
                    break;

                case ElementTokenType.Number:
                    if (isSourceResult)
                    {
                        document._sources[row.SourceDocumentId]
                            .WriteRawNumberValueTo(writer, row.Location, row.SizeOrLength);
                    }
                    else
                    {
                        writer.WriteNumberValue(document.ReadRawValue(row));
                    }
                    break;

                default:
                    throw new NotSupportedException();
            }
        }

        private void WriteSourceValue(DbRow row)
        {
            var sourceDocument = document._sources[row.SourceDocumentId];
            // Reconstruct the source cursor from stored Location (Chunk) and SizeOrLength (Row)
            var sourceCursor = SourceResultDocument.Cursor.From(row.Location, row.SizeOrLength);
            var formatter = new SourceResultDocument.RawJsonFormatter(sourceDocument, writer);
            formatter.WriteValue(sourceCursor);
        }

        private void WriteObject(Cursor start, DbRow startRow)
        {
            Debug.Assert(startRow.TokenType is ElementTokenType.StartObject);

            var remainingRows = startRow.NumberOfRows - 1;
            var operation = document._operation;

            writer.WriteStartObject();

            if (remainingRows == 0)
            {
                writer.WriteEndObject();
                return;
            }

            var reader = document._metaDb.CreateSequentialReader(start + 1);

            while (remainingRows > 0)
            {
                var property = reader.ReadProperty();

                if ((ElementFlags.IsInternal & property.Flags) == ElementFlags.IsInternal
                    || (ElementFlags.IsExcluded & property.Flags) == ElementFlags.IsExcluded)
                {
                    remainingRows -= 2;

                    if (remainingRows > 0)
                    {
                        reader.Advance(1);
                    }

                    continue;
                }

                writer.WritePropertyName(
                    operation
                        .GetSelectionById(property.SelectionId)
                        .Utf8ResponseName);

                WriteValue(reader.Cursor, reader.PeekRow());
                remainingRows -= 2;

                if (remainingRows > 0)
                {
                    reader.Advance(1);
                }
            }

            writer.WriteEndObject();
        }

        private void WriteArray(Cursor start, DbRow startRow)
        {
            Debug.Assert(startRow.TokenType is ElementTokenType.StartArray);

            var remainingRows = startRow.NumberOfRows - 1;

            writer.WriteStartArray();

            if (remainingRows == 0)
            {
                writer.WriteEndArray();
                return;
            }

            var reader = document._metaDb.CreateSequentialReader(start + 1);

            while (remainingRows > 0)
            {
                WriteValue(reader.Cursor, reader.PeekRow());
                remainingRows--;

                if (remainingRows > 0)
                {
                    reader.Advance(1);
                }
            }

            writer.WriteEndArray();
        }
    }

    /// <summary>
    /// Writes the document as minimized JSON directly into the buffer of a
    /// <see cref="JsonWriter"/> that neither indents nor omits nulls.
    /// </summary>
    internal ref struct MinimizedRawJsonFormatter
    {
        private const int NoChunk = -1;
        private const int SourceChunkCacheSize = 16;
        private const int SourceResultFlag = (int)ElementFlags.SourceResult << DbRow.FlagsShift;
        private const int SkippedPropertyFlags =
            (int)(ElementFlags.IsInternal | ElementFlags.IsExcluded) << DbRow.FlagsShift;

        private readonly CompositeResultDocument _document;

        // The selections and selection sets of the operation by ID, or null when the property
        // names of every object are resolved from its property rows.
        private readonly object?[]? _elementsById;

        // The chunk of metadata rows that was read last.
        private ref byte _rowChunk;
        private int _rowChunkIndex;
        private int _rowChunkLength;

        // The chunks of source data that were loaded last. The low bits of a source document ID
        // select the slot, which holds one chunk of one source document.
        private SourceChunkCache _sourceChunks;

        /// <summary>
        /// Initializes a new formatter for <paramref name="document"/>. When
        /// <paramref name="useNameTables"/> is <c>false</c>, the property names of every object
        /// are resolved from its property rows.
        /// </summary>
        public MinimizedRawJsonFormatter(CompositeResultDocument document, bool useNameTables)
        {
            _document = document;
            _elementsById = useNameTables ? document._operation.ElementsById : null;
            _rowChunkIndex = NoChunk;
            _sourceChunks = default;
        }

        public static bool CanWrite(JsonWriter writer)
        {
            var options = writer.Options;

            // Response names are GraphQL names, which these encoders never escape.
            return !options.Indented
                && writer.NullIgnoreCondition is JsonNullIgnoreCondition.None
                && (options.Encoder is null
                    || ReferenceEquals(options.Encoder, JavaScriptEncoder.UnsafeRelaxedJsonEscaping)
                    || ReferenceEquals(options.Encoder, JavaScriptEncoder.Default));
        }

        public void Write(JsonWriter writer)
        {
            Debug.Assert(CanWrite(writer));

            var root = Cursor.CreateZero();
            var row = _document._metaDb.Get(root);

            if (row.TokenType is ElementTokenType.Null
                || (ElementFlags.Invalidated & row.Flags) == ElementFlags.Invalidated)
            {
                writer.WriteNullValue();
                return;
            }

            var maxDepth = writer.Options.MaxDepth == 0 ? 64 : writer.Options.MaxDepth;

            writer.WriteRawValueStart([]);
            var emitter = new MinimizedJsonEmitter(writer.InnerWriter, writer.CurrentDepth, maxDepth);
            WriteObject(ref emitter, ref GetRow(root));
            emitter.Flush();
            writer.WriteRawValueEnd(JsonTokenType.EndObject);
        }

        private void WriteValue(ref MinimizedJsonEmitter emitter, DbRow row)
        {
            var tokenType = row.TokenType;

            Debug.Assert(tokenType is not ElementTokenType.EndObject);
            Debug.Assert(tokenType is not ElementTokenType.EndArray);
            var isSourceResult = (ElementFlags.SourceResult & row.Flags) == ElementFlags.SourceResult;

            switch (tokenType)
            {
                case ElementTokenType.Reference:
                    WriteReferencedValue(ref emitter, new Cursor(row.Location));
                    break;

                // WriteReferencedValue writes the objects and arrays of the document itself.
                case ElementTokenType.StartObject or ElementTokenType.StartArray
                    when isSourceResult:
                    WriteSourceValue(ref emitter, row);
                    break;

                case ElementTokenType.None:
                case ElementTokenType.Null:
                    emitter.WriteRawValue(JsonConstants.NullValue);
                    break;

                case ElementTokenType.True:
                    emitter.WriteRawValue(JsonConstants.TrueValue);
                    break;

                case ElementTokenType.False:
                    emitter.WriteRawValue(JsonConstants.FalseValue);
                    break;

                case ElementTokenType.String:
                    if (isSourceResult)
                    {
                        _document._sources[row.SourceDocumentId]
                            .WriteRawStringValueTo(ref emitter, row.Location, row.SizeOrLength);
                    }
                    else
                    {
                        emitter.WriteStringValue(_document.ReadRawValue(row));
                    }
                    break;

                case ElementTokenType.Number:
                    if (isSourceResult)
                    {
                        _document._sources[row.SourceDocumentId]
                            .WriteRawNumberValueTo(ref emitter, row.Location, row.SizeOrLength);
                    }
                    else
                    {
                        emitter.WriteRawValue(_document.ReadRawValue(row));
                    }
                    break;

                default:
                    throw new NotSupportedException();
            }
        }

        private void WriteSourceValue(ref MinimizedJsonEmitter emitter, DbRow row)
        {
            var sourceDocument = _document._sources[row.SourceDocumentId];
            var sourceCursor = SourceResultDocument.Cursor.From(row.Location, row.SizeOrLength);
            sourceDocument.WriteValueTo(ref emitter, sourceCursor);
        }

        /// <summary>
        /// Writes the object whose first row is at <paramref name="rows"/>. The row must lie in the
        /// chunk that was read last.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void WriteObject(ref MinimizedJsonEmitter emitter, ref byte rows)
        {
            Debug.Assert(
                DbRow.ReadTokenType(ReadInt32(ref rows, DbRow.SourceAndTypeOffset))
                    is ElementTokenType.StartObject);

            var numberOfRows = DbRow.ReadLocationOrRows(
                ReadInt32(ref rows, DbRow.LocationOrRowsOffset));
            var selectionSetId = DbRow.ReadOperationReferenceId(
                ReadInt32(ref rows, DbRow.SelectionAndFlagsOffset));

            // The name table of a selection set describes an object whose rows lie in one chunk
            // and whose row count is the one the object template of the selection set writes.
            // Every other object resolves its property names from its property rows.
            if (_elementsById?[selectionSetId] is not SelectionSet { PropertyNames: { } names }
                || PropertyNameTable.GetRowCount(names) != numberOfRows
                || !IsWithinRowChunk(ref rows, numberOfRows))
            {
                WriteObjectSequential(ref emitter, GetCursor(ref rows), numberOfRows);
                return;
            }

            emitter.WriteStartObject();

            ref var entry = ref Unsafe.Add(
                ref MemoryMarshal.GetArrayDataReference(names),
                PropertyNameTable.HeaderSize);
            ref var propertyRow = ref Unsafe.Add(ref rows, DbRow.Size);
            ref var end = ref Unsafe.Add(ref rows, numberOfRows * DbRow.Size);

            for (;
                Unsafe.IsAddressLessThan(ref propertyRow, ref end);
                propertyRow = ref Unsafe.Add(ref propertyRow, 2 * DbRow.Size),
                entry = ref Unsafe.Add(ref entry, PropertyNameTable.EntrySize))
            {
                ref var valueRow = ref Unsafe.Add(ref propertyRow, DbRow.Size);
                var selectionAndFlags = ReadInt32(ref propertyRow, DbRow.SelectionAndFlagsOffset);
                var nameLength = ReadInt32(ref entry, PropertyNameTable.LengthOffset);

                // A property row that still holds what the object template wrote names the
                // selection of its table entry, and an entry only has a name token when that
                // selection is neither internal nor excluded.
                if (selectionAndFlags == ReadInt32(ref entry, 0) && nameLength != 0)
                {
                    ref var token = ref Unsafe.Add(ref entry, PropertyNameTable.TokenOffset);
                    ref var value = ref GetValueBlocks(ref valueRow, out var valueLength);

                    if (!Unsafe.IsNullRef(ref value)
                        && emitter.TryWriteSeparatedProperty(
                            ref token,
                            nameLength,
                            ref value,
                            valueLength))
                    {
                        continue;
                    }

                    emitter.WriteSeparatedPropertyName(ref token, nameLength);
                }
                else if (!TryWritePropertyName(ref emitter, selectionAndFlags))
                {
                    continue;
                }

                if (DbRow.ReadTokenType(ReadInt32(ref valueRow, DbRow.SourceAndTypeOffset))
                    is ElementTokenType.Reference)
                {
                    var location = DbRow.ReadLocationOrRows(
                        ReadInt32(ref valueRow, DbRow.LocationOrRowsOffset));
                    WriteReferencedValue(ref emitter, new Cursor(location));
                    continue;
                }

                WritePropertyValue(ref emitter, ref valueRow);
            }

            emitter.WriteEndObject();
        }

        /// <summary>
        /// Writes the name of the property whose property row holds
        /// <paramref name="selectionAndFlags"/>.
        /// </summary>
        /// <returns>
        /// <c>false</c> if the property is internal or excluded and nothing was written;
        /// otherwise, <c>true</c>.
        /// </returns>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private readonly bool TryWritePropertyName(ref MinimizedJsonEmitter emitter, int selectionAndFlags)
        {
            if ((selectionAndFlags & SkippedPropertyFlags) != 0)
            {
                return false;
            }

            var selection = _document._operation.GetSelectionById(
                DbRow.ReadOperationReferenceId(selectionAndFlags));
            emitter.WritePropertyName(
                selection.PaddedUtf8JsonPropertyName,
                selection.Utf8JsonPropertyNameLength);
            return true;
        }

        /// <summary>
        /// Writes the value in the row at <paramref name="valueRow"/>.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void WritePropertyValue(ref MinimizedJsonEmitter emitter, ref byte valueRow)
            => WriteElementValue(ref emitter, Unsafe.ReadUnaligned<DbRow>(ref valueRow));

        /// <summary>
        /// Gets a reference to the raw JSON of the leaf value in the row at
        /// <paramref name="valueRow"/> when that JSON is written as it is, is at most
        /// <see cref="MinimizedJsonEmitter.MaxBlockValueLength"/> bytes long and the complete
        /// blocks that cover it are readable; otherwise, a null reference.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private ref byte GetValueBlocks(ref byte valueRow, out int length)
        {
            var sourceAndType = ReadInt32(ref valueRow, DbRow.SourceAndTypeOffset);
            var tokenType = DbRow.ReadTokenType(sourceAndType);

            if (tokenType is ElementTokenType.String or ElementTokenType.Number)
            {
                var size = DbRow.ReadSizeOrLength(ReadInt32(ref valueRow, DbRow.SizeOffset));

                if ((ReadInt32(ref valueRow, DbRow.SelectionAndFlagsOffset) & SourceResultFlag) != 0
                    && size is > 0 and <= MinimizedJsonEmitter.MaxBlockValueLength)
                {
                    var location = DbRow.ReadLocationOrRows(ReadInt32(ref valueRow, DbRow.LocationOrRowsOffset));
                    var sourceDocumentId = DbRow.ReadSourceDocumentId(sourceAndType);
                    var roundedSize = MinimizedJsonEmitter.RoundUpToBlocks(size);
                    ref var chunk =
                        ref _sourceChunks[sourceDocumentId & (SourceChunkCacheSize - 1)];

                    if (chunk.Contains(sourceDocumentId, location, roundedSize)
                        || LoadSourceChunk(sourceDocumentId, location, roundedSize))
                    {
                        ref var value = ref chunk.GetReference(location, out _);

                        // A string that does not start with a quote is written with added quotes.
                        if (tokenType is ElementTokenType.Number || value == JsonConstants.Quote)
                        {
                            length = size;
                            return ref value;
                        }
                    }
                }
            }
            else if (tokenType is ElementTokenType.True)
            {
                length = JsonConstants.TrueValue.Length;
                return ref MinimizedJsonEmitter.TrueBlock;
            }
            else if (tokenType is ElementTokenType.False)
            {
                length = JsonConstants.FalseValue.Length;
                return ref MinimizedJsonEmitter.FalseBlock;
            }
            else if (tokenType is ElementTokenType.Null or ElementTokenType.None)
            {
                length = JsonConstants.NullValue.Length;
                return ref MinimizedJsonEmitter.NullBlock;
            }

            length = 0;
            return ref Unsafe.NullRef<byte>();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void WriteObjectSequential(ref MinimizedJsonEmitter emitter, Cursor start, int numberOfRows)
        {
            var remainingRows = numberOfRows - 1;

            emitter.WriteStartObject();

            if (remainingRows > 0)
            {
                var operation = _document._operation;
                var reader = _document._metaDb.CreateSequentialReader(start + 1);

                while (true)
                {
                    var property = reader.ReadProperty();

                    if ((property.Flags & (ElementFlags.IsInternal | ElementFlags.IsExcluded)) == ElementFlags.None)
                    {
                        var selection = operation.GetSelectionById(property.SelectionId);
                        emitter.WritePropertyName(
                            selection.PaddedUtf8JsonPropertyName,
                            selection.Utf8JsonPropertyNameLength);

                        WriteElementValue(ref emitter, reader.PeekRow());
                    }

                    remainingRows -= 2;

                    if (remainingRows <= 0)
                    {
                        break;
                    }

                    reader.Advance(1);
                }
            }

            emitter.WriteEndObject();
        }

        /// <summary>
        /// Writes the array whose first row is at <paramref name="rows"/>. The row must lie in the
        /// chunk that was read last.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void WriteArray(ref MinimizedJsonEmitter emitter, ref byte rows)
        {
            Debug.Assert(
                DbRow.ReadTokenType(ReadInt32(ref rows, DbRow.SourceAndTypeOffset))
                    is ElementTokenType.StartArray);

            var numberOfRows = DbRow.ReadLocationOrRows(
                ReadInt32(ref rows, DbRow.LocationOrRowsOffset));

            if (!IsWithinRowChunk(ref rows, numberOfRows))
            {
                WriteArraySequential(ref emitter, GetCursor(ref rows), numberOfRows);
                return;
            }

            emitter.WriteStartArray();

            for (var i = 1; i < numberOfRows; i++)
            {
                WriteElementValue(
                    ref emitter,
                    Unsafe.ReadUnaligned<DbRow>(ref Unsafe.Add(ref rows, i * DbRow.Size)));
            }

            emitter.WriteEndArray();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void WriteArraySequential(ref MinimizedJsonEmitter emitter, Cursor start, int numberOfRows)
        {
            var remainingRows = numberOfRows - 1;

            emitter.WriteStartArray();

            if (remainingRows > 0)
            {
                var reader = _document._metaDb.CreateSequentialReader(start + 1);

                while (true)
                {
                    WriteElementValue(ref emitter, reader.PeekRow());

                    if (--remainingRows == 0)
                    {
                        break;
                    }

                    reader.Advance(1);
                }
            }

            emitter.WriteEndArray();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void WriteElementValue(ref MinimizedJsonEmitter emitter, DbRow row)
        {
            switch (row.TokenType)
            {
                case ElementTokenType.Reference:
                    WriteReferencedValue(ref emitter, new Cursor(row.Location));
                    break;

                case ElementTokenType.String
                    when (ElementFlags.SourceResult & row.Flags) == ElementFlags.SourceResult:
                    if (TryGetSourceValue(row, out var stringValue))
                    {
                        emitter.WriteStringValue(stringValue, row.SizeOrLength);
                    }
                    else
                    {
                        _document._sources[row.SourceDocumentId]
                            .WriteRawStringValueTo(ref emitter, row.Location, row.SizeOrLength);
                    }
                    break;

                case ElementTokenType.Number
                    when (ElementFlags.SourceResult & row.Flags) == ElementFlags.SourceResult:
                    if (TryGetSourceValue(row, out var numberValue))
                    {
                        emitter.WriteRawValue(numberValue, row.SizeOrLength);
                    }
                    else
                    {
                        _document._sources[row.SourceDocumentId]
                            .WriteRawNumberValueTo(ref emitter, row.Location, row.SizeOrLength);
                    }
                    break;

                case ElementTokenType.True:
                    emitter.WriteRawValue(JsonConstants.TrueValue);
                    break;

                case ElementTokenType.False:
                    emitter.WriteRawValue(JsonConstants.FalseValue);
                    break;

                case ElementTokenType.None:
                case ElementTokenType.Null:
                    emitter.WriteRawValue(JsonConstants.NullValue);
                    break;

                default:
                    WriteValue(ref emitter, row);
                    break;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void WriteReferencedValue(ref MinimizedJsonEmitter emitter, Cursor cursor)
        {
            ref var row = ref GetRow(cursor);

            if ((ReadInt32(ref row, DbRow.SelectionAndFlagsOffset) & SourceResultFlag) == 0)
            {
                switch (DbRow.ReadTokenType(ReadInt32(ref row, DbRow.SourceAndTypeOffset)))
                {
                    case ElementTokenType.StartObject:
                        WriteObject(ref emitter, ref row);
                        return;

                    case ElementTokenType.StartArray:
                        WriteArray(ref emitter, ref row);
                        return;
                }
            }

            WriteValue(ref emitter, Unsafe.ReadUnaligned<DbRow>(ref row));
        }

        /// <summary>
        /// Gets a reference to the row at <paramref name="cursor"/>, whose chunk becomes the one
        /// that was read last.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private ref byte GetRow(Cursor cursor)
        {
            var chunkIndex = cursor.Chunk;

            if (chunkIndex != _rowChunkIndex)
            {
                LoadRowChunk(chunkIndex);
            }

            return ref Unsafe.Add(ref _rowChunk, cursor.ByteOffset);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void LoadRowChunk(int chunkIndex)
        {
            _rowChunk = ref _document._metaDb.GetChunk(chunkIndex, out _rowChunkLength);
            _rowChunkIndex = chunkIndex;
        }

        /// <summary>
        /// Gets the cursor of the row at <paramref name="row"/>, which must lie in the chunk that
        /// was read last.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private readonly Cursor GetCursor(ref byte row)
            => Cursor.FromByteOffset(
                _rowChunkIndex,
                (int)Unsafe.ByteOffset(ref _rowChunk, ref row));

        /// <summary>
        /// Determines whether the <paramref name="numberOfRows"/> rows at <paramref name="row"/>
        /// lie in the chunk that was read last. The first of them must lie in it.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private readonly bool IsWithinRowChunk(ref byte row, int numberOfRows)
            => (long)numberOfRows * DbRow.Size
                <= _rowChunkLength - Unsafe.ByteOffset(ref _rowChunk, ref row);

        /// <summary>
        /// Gets the data from the location of the source value in <paramref name="row"/> to
        /// the end of its chunk when the value has at least one byte and lies within that chunk.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool TryGetSourceValue(DbRow row, out ReadOnlySpan<byte> buffer)
        {
            var location = row.Location;
            var size = row.SizeOrLength;
            var sourceDocumentId = row.SourceDocumentId;
            ref var chunk = ref _sourceChunks[sourceDocumentId & (SourceChunkCacheSize - 1)];

            if (size > 0
                && (chunk.Contains(sourceDocumentId, location, size)
                    || LoadSourceChunk(sourceDocumentId, location, size)))
            {
                ref var value = ref chunk.GetReference(location, out var availableBytes);
                buffer = MemoryMarshal.CreateReadOnlySpan(ref value, availableBytes);
                return true;
            }

            buffer = default;
            return false;
        }

        /// <summary>
        /// Loads the chunk that holds <paramref name="location"/> into the slot of its source
        /// document.
        /// </summary>
        /// <returns>
        /// <c>true</c> if the <paramref name="length"/> bytes at <paramref name="location"/> lie
        /// in that chunk; otherwise, <c>false</c>.
        /// </returns>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool LoadSourceChunk(int sourceDocumentId, int location, int length)
        {
            var chunkIndex = SourceResultDocument.GetDataChunkIndex(location);
            var chunk = new CachedSourceChunk(
                sourceDocumentId,
                SourceResultDocument.EncodeDataLocation(chunkIndex, offset: 0),
                _document._sources[sourceDocumentId].GetDataSegment(chunkIndex));
            _sourceChunks[sourceDocumentId & (SourceChunkCacheSize - 1)] = chunk;
            return chunk.Contains(sourceDocumentId, location, length);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int ReadInt32(ref byte row, int offset)
            => Unsafe.ReadUnaligned<int>(ref Unsafe.Add(ref row, offset));

        [InlineArray(SourceChunkCacheSize)]
        private struct SourceChunkCache
        {
            private CachedSourceChunk _element0;
        }

        /// <summary>
        /// A chunk of the data of a source document. The default value contains no location.
        /// </summary>
        private readonly struct CachedSourceChunk
        {
            private readonly int _sourceDocumentId;
            private readonly int _startLocation;
            private readonly MemorySegment _data;

            public CachedSourceChunk(int sourceDocumentId, int startLocation, MemorySegment data)
            {
                _sourceDocumentId = sourceDocumentId;
                _startLocation = startLocation;
                _data = data;
            }

            /// <summary>
            /// Determines whether the <paramref name="length"/> bytes at
            /// <paramref name="location"/> in the source document
            /// <paramref name="sourceDocumentId"/> lie in this chunk. The length must be greater
            /// than zero.
            /// </summary>
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool Contains(int sourceDocumentId, int location, int length)
            {
                Debug.Assert(length > 0);

                // The offset of a location in a later chunk is not less than the length of this
                // chunk, and the negative offset of a location in an earlier chunk becomes a
                // number greater than every length.
                var offset = (uint)(location - _startLocation);
                return _sourceDocumentId == sourceDocumentId
                    && (ulong)offset + (uint)length <= (uint)_data.Length;
            }

            /// <summary>
            /// Gets a reference to the byte at <paramref name="location"/>, which must lie in this
            /// chunk. <paramref name="availableBytes"/> is the number of bytes from that byte to
            /// the end of the chunk.
            /// </summary>
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public ref byte GetReference(int location, out int availableBytes)
            {
                var offset = location - _startLocation;
                availableBytes = _data.Length - offset;
                return ref Unsafe.Add(
                    ref MemoryMarshal.GetArrayDataReference(_data.Buffer),
                    _data.Offset + offset);
            }
        }
    }

    internal readonly ref struct NullMarkerRawJsonFormatter(
        CompositeResultDocument document,
        JsonWriter writer)
    {
        public void Write()
        {
            var root = Cursor.CreateZero();
            var row = document._metaDb.Get(root);

            if (row.IsNullMarker
                || row.TokenType is ElementTokenType.Null
                || (ElementFlags.Invalidated & row.Flags) is ElementFlags.Invalidated)
            {
                writer.WriteNullValue();
            }
            else
            {
                WriteObject(root, row);
            }
        }

        public void WriteValue(Cursor cursor, DbRow row)
        {
            if (row.IsNullMarker)
            {
                writer.WriteNullValue();
                return;
            }

            var tokenType = row.TokenType;

            // The null marker belongs to this logical value/reference. Resolve only after
            // checking it so another path that references the same object remains unaffected.
            if (tokenType is ElementTokenType.Reference)
            {
                cursor = new Cursor(row.Location);
                row = document._metaDb.Get(cursor);
                tokenType = row.TokenType;
            }

            Debug.Assert(tokenType is not ElementTokenType.Reference);
            Debug.Assert(tokenType is not ElementTokenType.EndObject);
            Debug.Assert(tokenType is not ElementTokenType.EndArray);
            var isSourceResult = (ElementFlags.SourceResult & row.Flags) is ElementFlags.SourceResult;

            switch (tokenType)
            {
                case ElementTokenType.StartObject:
                    if (isSourceResult)
                    {
                        WriteSourceValue(row);
                    }
                    else
                    {
                        WriteObject(cursor, row);
                    }
                    break;

                case ElementTokenType.StartArray:
                    if (isSourceResult)
                    {
                        WriteSourceValue(row);
                    }
                    else
                    {
                        WriteArray(cursor, row);
                    }
                    break;

                case ElementTokenType.None:
                case ElementTokenType.Null:
                    writer.WriteNullValue();
                    break;

                case ElementTokenType.True:
                    writer.WriteBooleanValue(true);
                    break;

                case ElementTokenType.False:
                    writer.WriteBooleanValue(false);
                    break;

                case ElementTokenType.String:
                    if (isSourceResult)
                    {
                        document._sources[row.SourceDocumentId]
                            .WriteRawStringValueTo(writer, row.Location, row.SizeOrLength);
                    }
                    else
                    {
                        writer.WriteStringValue(document.ReadRawValue(row), skipEscaping: true);
                    }
                    break;

                case ElementTokenType.Number:
                    if (isSourceResult)
                    {
                        document._sources[row.SourceDocumentId]
                            .WriteRawNumberValueTo(writer, row.Location, row.SizeOrLength);
                    }
                    else
                    {
                        writer.WriteNumberValue(document.ReadRawValue(row));
                    }
                    break;

                default:
                    throw new NotSupportedException();
            }
        }

        private void WriteSourceValue(DbRow row)
        {
            var sourceDocument = document._sources[row.SourceDocumentId];
            var sourceCursor = SourceResultDocument.Cursor.From(row.Location, row.SizeOrLength);
            var formatter = new SourceResultDocument.RawJsonFormatter(sourceDocument, writer);
            formatter.WriteValue(sourceCursor);
        }

        private void WriteObject(Cursor start, DbRow startRow)
        {
            Debug.Assert(startRow.TokenType is ElementTokenType.StartObject);

            var current = start + 1;
            var end = start + startRow.NumberOfRows;

            writer.WriteStartObject();

            while (current < end)
            {
                var row = document._metaDb.Get(current);
                Debug.Assert(row.TokenType is ElementTokenType.PropertyName);

                if ((ElementFlags.IsInternal & row.Flags) is ElementFlags.IsInternal
                    || (ElementFlags.IsExcluded & row.Flags) is ElementFlags.IsExcluded)
                {
                    current += 2;
                    continue;
                }

                writer.WritePropertyName(document.ReadRawValue(row));

                current++;
                row = document._metaDb.Get(current);
                WriteValue(current, row);

                current++;
            }

            writer.WriteEndObject();
        }

        private void WriteArray(Cursor start, DbRow startRow)
        {
            Debug.Assert(startRow.TokenType is ElementTokenType.StartArray);

            var current = start + 1;
            var end = start + startRow.NumberOfRows;

            writer.WriteStartArray();

            while (current < end)
            {
                var row = document._metaDb.Get(current);
                WriteValue(current, row);
                current++;
            }

            writer.WriteEndArray();
        }
    }
}
