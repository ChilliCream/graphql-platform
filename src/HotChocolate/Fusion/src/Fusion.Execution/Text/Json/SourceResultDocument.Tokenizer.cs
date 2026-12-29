using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Text.Json;
using HotChocolate.Buffers;

namespace HotChocolate.Fusion.Text.Json;

public sealed partial class SourceResultDocument
{
    // The maximum container nesting of a source document, the default of Utf8JsonReader.
    private const int MaxSourceDepth = 64;

    // The number of bytes at the start of a string that are checked one at a time before the
    // vectorized search.
    private const int ScalarStringStartScanLength = 8;

    // The number of bytes after an escape sequence that are checked one at a time before the
    // vectorized search.
    private const int ScalarStringScanLength = 16;

    // The number of white space bytes checked one at a time before the vectorized search.
    private const int ScalarWhiteSpaceScanLength = 4;

    // The number of bytes that ReadShortNumber reads at most. ReadNumber reads a longer number
    // from its start.
    private const int ShortNumberScanLength = 32;

    // The result of a string read that reaches the end of the window before the closing quote.
    private const int IncompleteString = -1;

    // The literals true and null, and the first and the last four bytes of false, as the
    // integers that are read from them in little-endian byte order.
    private const uint TrueLiteral = 0x65757274u;
    private const uint NullLiteral = 0x6C6C756Eu;
    private const uint FalseLiteralStart = 0x736C6166u;
    private const uint FalseLiteralEnd = 0x65736C61u;

    // The minimum number of bytes a copied window reads past the end of the window before it.
    private const int MinStitchExtension = 256;

    private static readonly SearchValues<byte> s_whiteSpaceBytes = SearchValues.Create(" \n\r\t"u8);

    // The bytes that stop a string scan: the closing quote, an escape and the control characters.
    private static readonly SearchValues<byte> s_stringStopBytes = SearchValues.Create(CreateStringStopBytes());

    /// <summary>
    /// Parses the JSON input in the first <paramref name="length"/> bytes of the gap-free data chunks
    /// <paramref name="segments"/> into <paramref name="metaDb"/>, or into the element documents of
    /// <paramref name="documents"/>.
    /// </summary>
    private static void ParseJson<TDocuments, TShape>(
        MemorySegment[] segments,
        int usedChunks,
        int length,
        ref MetaDb metaDb,
        ref TDocuments documents,
        SourceResultShape? shape,
        ArrayPool<byte> bufferPool)
        where TDocuments : struct, IDocumentMode
        where TShape : struct, IShapeMode
    {
        var first = segments[0];

        if (usedChunks == 1)
        {
            ParseJson<SingleWindow, TDocuments, TShape>(
                first.Buffer.AsSpan(first.Offset, length),
                null,
                length,
                singleChunk: true,
                ref metaDb,
                ref documents,
                shape,
                bufferPool);
            return;
        }

        var runLength = Math.Min(GetRunEnd(segments, length, chunkIndex: 0, chunkStart: 0), length);
        var data = first.Buffer.AsSpan(first.Offset, runLength);

        if (runLength == length)
        {
            ParseJson<SingleWindow, TDocuments, TShape>(
                data,
                null,
                length,
                singleChunk: false,
                ref metaDb,
                ref documents,
                shape,
                bufferPool);
            return;
        }

        ParseJson<MultipleWindows, TDocuments, TShape>(
            data,
            segments,
            length,
            singleChunk: false,
            ref metaDb,
            ref documents,
            shape,
            bufferPool);
    }

    /// <summary>
    /// Parses the JSON value of the input into <paramref name="metaDb"/>, or each element of the JSON
    /// array of the input into its own document of <paramref name="documents"/>. The input is accepted
    /// and rejected like <see cref="Utf8JsonReader"/> with its default options accepts and rejects it.
    /// The input after a root object, or after the closing bracket of an array of element documents,
    /// is not read.
    /// </summary>
    /// <param name="input">The first bytes of the UTF-8 JSON input.</param>
    /// <param name="segments">
    /// The gap-free data chunks that hold the input, or <c>null</c> when <paramref name="input"/> is
    /// the whole input.
    /// </param>
    /// <param name="length">The length of the input in bytes.</param>
    /// <param name="singleChunk">
    /// <c>true</c> when the whole input lies in data chunk 0, so a linear offset is its packed location.
    /// </param>
    /// <param name="metaDb">
    /// The database that receives one row per token. For an array of element documents, the database
    /// of the current element.
    /// </param>
    /// <param name="documents">The element documents of an array input.</param>
    /// <param name="shape">
    /// The expected shape of the input, or <c>null</c> when <typeparamref name="TShape"/> reads
    /// the input without one.
    /// </param>
    /// <param name="bufferPool">The owner of temporary byte buffers.</param>
    /// <typeparam name="TMode">Whether the input is read in more than one window.</typeparam>
    /// <typeparam name="TDocuments">Whether the input is one document or an array of element documents.</typeparam>
    /// <typeparam name="TShape">Whether the input is read with an expected shape.</typeparam>
    [SkipLocalsInit]
    private static void ParseJson<TMode, TDocuments, TShape>(
        ReadOnlySpan<byte> input,
        MemorySegment[]? segments,
        int length,
        bool singleChunk,
        ref MetaDb metaDb,
        ref TDocuments documents,
        SourceResultShape? shape,
        ArrayPool<byte> bufferPool)
        where TMode : struct, IWindowMode
        where TDocuments : struct, IDocumentMode
        where TShape : struct, IShapeMode
    {
        Span<Container> containers = stackalloc Container[MaxSourceDepth];
        var stackIndex = 0;

        // The shape node of the value that is read next.
        var pendingShape = SourceResultShape.NoNode;
        scoped ReadOnlySpan<SourceResultShape.Node> shapeNodes = default;
        scoped ReadOnlySpan<SourceResultShape.Field> shapeFields = default;

        if (TShape.HasShape)
        {
            shapeNodes = shape!.Nodes;
            shapeFields = shape.Fields;
            pendingShape = shape.Root;
        }

        // The data chunk that the last mapped token position lies in, with its window positions.
        var locationChunk = 0;
        var locationChunkStart = 0;
        var locationChunkEnd = GetDataChunkSize(0);

        // The parser reads one window of the input at a time. offset is the position of the window
        // in the input, and a step that reaches the end of a window that is not the last one resumes
        // at resumeStep in the next window.
        scoped ReadOnlySpan<byte> data = input;
        var windows = new InputWindows(segments, length, bufferPool);
        var offset = 0;
        var isFinal = data.Length == length;
        var position = 0;
        ResumeStep resumeStep;
        int location;
        int end;
        int shapeNode;
        bool escaped;
        bool isArray;

        // A string that continues in the next window: its position in the input, its location, whether
        // it is a property name and whether the part read so far has escape sequences.
        var stringStart = 0;
        var stringLocation = 0;
        var stringIsPropertyName = false;
        var stringEscaped = false;

        // The rows are appended from a position in the locals of this method. Every element
        // document has its own database and gets its writer when the element starts.
        var rowWriter = TDocuments.IsArrayOfElements ? default : new MetaDb.RowWriter(ref metaDb);

        try
        {
            if (TDocuments.IsArrayOfElements)
            {
                goto ArrayStart;
            }

SkipToValue:
            position = SkipWhiteSpace(data, position);

            if (position == data.Length)
            {
                if (!TMode.IsWindowed || isFinal)
                {
                    throw ThrowHelper.InvalidSourceJson(data, position, offset);
                }

                resumeStep = ResumeStep.Value;
                goto NextWindow;
            }

ReadValue:
            location = MapLocation(position, singleChunk, ref locationChunk, ref locationChunkStart, ref locationChunkEnd);

            switch (data[position])
            {
                case (byte)'{':
                case (byte)'[':
                    // The array of element documents counts towards the depth of its elements.
                    if (stackIndex == (TDocuments.IsArrayOfElements ? MaxSourceDepth - 1 : MaxSourceDepth))
                    {
                        throw ThrowHelper.SourceJsonDepthExceeded(MaxSourceDepth, offset + position);
                    }

                    // The new container is a complex child of its parent.
                    if (stackIndex > 0)
                    {
                        containers[stackIndex - 1].HasComplexChildren = true;
                    }

                    containers[stackIndex] = new Container(
                        rowWriter.Reserve(ref metaDb),
                        location,
                        TShape.HasShape ? pendingShape : SourceResultShape.NoNode,
                        isArray: data[position] == (byte)'[');
                    stackIndex++;
                    position++;
                    goto ContainerStart;

                case (byte)'"':
                    // Strings are stored quote-inclusive, see AppendStringToken.
                    end = ReadString(data, position, offset);
                    escaped = false;

                    if (end < 0)
                    {
                        if (end == IncompleteString)
                        {
                            if (!TMode.IsWindowed || isFinal)
                            {
                                throw ThrowHelper.InvalidSourceJson(data, data.Length, offset);
                            }

                            stringLocation = location;
                            stringIsPropertyName = false;
                            goto SuspendString;
                        }

                        end = ~end;
                        escaped = true;
                    }

                    rowWriter.Append(
                        ref metaDb,
                        JsonTokenType.String,
                        location,
                        end - position,
                        numberOfRows: 1,
                        hasComplexChildren: escaped);
                    position = end;
                    goto AfterValue;

                case (byte)'t':
                    if (BitConverter.IsLittleEndian
                        && data.Length - position >= 4
                        && Unsafe.ReadUnaligned<uint>(
                            ref Unsafe.Add(ref MemoryMarshal.GetReference(data), position)) == TrueLiteral)
                    {
                        end = position + 4;
                    }
                    else
                    {
                        end = ReadLiteral(data, position, offset, "true"u8);

                        if (end < 0)
                        {
                            goto IncompleteValue;
                        }
                    }

                    rowWriter.Append(
                        ref metaDb,
                        JsonTokenType.True,
                        location,
                        4,
                        numberOfRows: 1,
                        hasComplexChildren: false);
                    position = end;
                    goto AfterValue;

                case (byte)'f':
                    if (BitConverter.IsLittleEndian
                        && data.Length - position >= 5
                        && Unsafe.ReadUnaligned<uint>(
                            ref Unsafe.Add(ref MemoryMarshal.GetReference(data), position + 1)) == FalseLiteralEnd)
                    {
                        end = position + 5;
                    }
                    else
                    {
                        end = ReadLiteral(data, position, offset, "false"u8);

                        if (end < 0)
                        {
                            goto IncompleteValue;
                        }
                    }

                    rowWriter.Append(
                        ref metaDb,
                        JsonTokenType.False,
                        location,
                        5,
                        numberOfRows: 1,
                        hasComplexChildren: false);
                    position = end;
                    goto AfterValue;

                case (byte)'n':
                    if (BitConverter.IsLittleEndian
                        && data.Length - position >= 4
                        && Unsafe.ReadUnaligned<uint>(
                            ref Unsafe.Add(ref MemoryMarshal.GetReference(data), position)) == NullLiteral)
                    {
                        end = position + 4;
                    }
                    else
                    {
                        end = ReadLiteral(data, position, offset, "null"u8);

                        if (end < 0)
                        {
                            goto IncompleteValue;
                        }
                    }

                    rowWriter.Append(
                        ref metaDb,
                        JsonTokenType.Null,
                        location,
                        4,
                        numberOfRows: 1,
                        hasComplexChildren: false);
                    position = end;
                    goto AfterValue;

                default:
                    end = ReadNumber(data, position, offset);

                    if (end < 0)
                    {
                        if (TMode.IsWindowed && !isFinal)
                        {
                            goto IncompleteValue;
                        }

                        end = ReadNumberAtEndOfInput(data, position, offset, bufferPool);
                    }

                    rowWriter.Append(
                        ref metaDb,
                        JsonTokenType.Number,
                        location,
                        end - position,
                        numberOfRows: 1,
                        hasComplexChildren: false);
                    position = end;
                    goto AfterValue;
            }

ContainerStart:
            position = SkipWhiteSpace(data, position);

            if (position == data.Length)
            {
                if (!TMode.IsWindowed || isFinal)
                {
                    throw ThrowHelper.InvalidSourceJson(data, position, offset);
                }

                resumeStep = ResumeStep.ContainerStart;
                goto NextWindow;
            }

            isArray = containers[stackIndex - 1].IsArray;

            if (data[position] == (isArray ? (byte)']' : (byte)'}'))
            {
                goto EndContainer;
            }

            if (isArray)
            {
                ref var arrayContainer = ref containers[stackIndex - 1];
                arrayContainer.ChildCount++;

                if (TShape.HasShape)
                {
                    pendingShape = arrayContainer.ShapeNode;
                }

                goto ReadValue;
            }

            goto ReadPropertyName;

AfterValue:
            position = SkipWhiteSpace(data, position);

            if (position == data.Length)
            {
                if (TMode.IsWindowed && !isFinal)
                {
                    resumeStep = ResumeStep.AfterValue;
                    goto NextWindow;
                }

                if (stackIndex == 0 && !TDocuments.IsArrayOfElements)
                {
                    rowWriter.Complete(ref metaDb);
                    return;
                }

                throw ThrowHelper.InvalidSourceJson(data, position, offset);
            }

            // A root array or a root scalar must be the only value of the input. An element must be followed
            // by a comma or the end of the array.
            if (stackIndex == 0)
            {
                if (TDocuments.IsArrayOfElements)
                {
                    goto ElementEnd;
                }

                throw ThrowHelper.InvalidSourceJson(data, position, offset);
            }

            if (data[position] == (byte)',')
            {
                position++;
                goto AfterComma;
            }

            isArray = containers[stackIndex - 1].IsArray;

            if (data[position] != (isArray ? (byte)']' : (byte)'}'))
            {
                throw ThrowHelper.InvalidSourceJson(data, position, offset);
            }

EndContainer:
            stackIndex--;
            ref var closing = ref containers[stackIndex];
            isArray = closing.IsArray;
            shapeNode = SourceResultShape.NoNode;

            // An object that had exactly the expected fields in the expected order is identified as
            // an object of its shape node.
            if (TShape.HasShape
                && !isArray
                && closing.ShapeNode >= 0
                && !closing.HasMismatch)
            {
                ref readonly var closedNode = ref shapeNodes[closing.ShapeNode];

                if (closedNode.IsIdentified && closing.NextField == closedNode.FieldCount)
                {
                    shapeNode = closing.ShapeNode;
                }
            }

            rowWriter.CloseContainer(
                ref metaDb,
                isArray ? JsonTokenType.StartArray : JsonTokenType.StartObject,
                isArray ? JsonTokenType.EndArray : JsonTokenType.EndObject,
                closing.Start,
                closing.StartLocation,
                MapLocation(position, singleChunk, ref locationChunk, ref locationChunkStart, ref locationChunkEnd),
                closing.ChildCount,
                closing.HasComplexChildren,
                shapeNode);
            position++;

            // A root object ends the document, the input after it is not read.
            if (stackIndex == 0 && !isArray && !TDocuments.IsArrayOfElements)
            {
                rowWriter.Complete(ref metaDb);
                return;
            }

            goto AfterValue;

AfterComma:
            position = SkipWhiteSpace(data, position);

            if (position == data.Length)
            {
                if (!TMode.IsWindowed || isFinal)
                {
                    throw ThrowHelper.InvalidSourceJson(data, position, offset);
                }

                resumeStep = ResumeStep.AfterComma;
                goto NextWindow;
            }

            if (containers[stackIndex - 1].IsArray)
            {
                ref var arrayContainer = ref containers[stackIndex - 1];
                arrayContainer.ChildCount++;

                if (TShape.HasShape)
                {
                    pendingShape = arrayContainer.ShapeNode;
                }

                goto ReadValue;
            }

ReadPropertyName:
            ref var objectContainer = ref containers[stackIndex - 1];

            if (TShape.HasShape && objectContainer.ShapeNode >= 0)
            {
                // The next expected field of the object is compared with the input as a whole
                // token, which is the property name with its quotes and the colon after it.
                ref readonly var objectNode = ref shapeNodes[objectContainer.ShapeNode];
                var nextField = objectContainer.NextField;

                if ((uint)nextField < (uint)objectNode.FieldCount)
                {
                    ref readonly var expectedField = ref shapeFields[objectNode.FirstField + nextField];

                    if (shape!.StartsWithNameToken(data, position, in expectedField))
                    {
                        location = MapLocation(
                            position,
                            singleChunk,
                            ref locationChunk,
                            ref locationChunkStart,
                            ref locationChunkEnd);

                        if (objectContainer.HasOnlyExpectedFields && rowWriter.FreeRows >= 2)
                        {
                            // ReadExpectedFields gets the bytes of one data chunk, whose
                            // locations all have the same distance to their positions.
                            var chunkData = singleChunk
                                ? data
                                : data[..Math.Min(data.Length, locationChunkEnd)];

                            if (chunkData.Length - position >= expectedField.MinReadableLength)
                            {
                                var locationOffset = location - position;

                                // The array of element documents counts towards the depth limit.
                                ReadExpectedFields(
                                    chunkData,
                                    position,
                                    locationOffset,
                                    shape,
                                    TDocuments.IsArrayOfElements
                                        ? containers[..(MaxSourceDepth - 1)]
                                        : containers,
                                    stackIndex,
                                    rowWriter,
                                    out var resumePoint);
                                rowWriter.Advance(ref metaDb, resumePoint.RowCount);
                                position = resumePoint.Position;
                                stackIndex = resumePoint.StackIndex;
                                pendingShape = resumePoint.PendingShape;
                                stringStart = offset + resumePoint.StringStart;
                                stringLocation = resumePoint.StringStart + locationOffset;
                                stringIsPropertyName = false;
                                stringEscaped = false;
                                resumeStep = resumePoint.NextStep;
                                goto Resume;
                            }
                        }

                        rowWriter.Append(
                            ref metaDb,
                            JsonTokenType.PropertyName,
                            location,
                            expectedField.TokenLength - 1,
                            numberOfRows: 1,
                            hasComplexChildren: false);
                        objectContainer.ChildCount++;
                        objectContainer.NextField = nextField + 1;
                        pendingShape = expectedField.Child;
                        position += expectedField.TokenLength;
                        goto SkipToValue;
                    }
                }
            }

            if (data[position] != (byte)'"')
            {
                throw ThrowHelper.InvalidSourceJson(data, position, offset);
            }

            end = ReadString(data, position, offset);
            escaped = false;

            if (end < 0)
            {
                if (end == IncompleteString)
                {
                    if (!TMode.IsWindowed || isFinal)
                    {
                        throw ThrowHelper.InvalidSourceJson(data, data.Length, offset);
                    }

                    stringLocation = MapLocation(position, singleChunk, ref locationChunk, ref locationChunkStart, ref locationChunkEnd);
                    stringIsPropertyName = true;
                    goto SuspendString;
                }

                end = ~end;
                escaped = true;
            }

            rowWriter.Append(
                ref metaDb,
                JsonTokenType.PropertyName,
                MapLocation(position, singleChunk, ref locationChunk, ref locationChunkStart, ref locationChunkEnd),
                end - position,
                numberOfRows: 1,
                hasComplexChildren: escaped);
            objectContainer.ChildCount++;

            if (TShape.HasShape)
            {
                pendingShape = objectContainer.ShapeNode < 0
                    ? SourceResultShape.NoNode
                    : shape!.ResolveUnexpectedName(
                        objectContainer.ShapeNode,
                        escaped ? default : data[position..end],
                        ref objectContainer.NextField,
                        ref objectContainer.HasMismatch,
                        ref objectContainer.HasUnknownName);
            }

            position = end;

AfterPropertyName:
            position = SkipWhiteSpace(data, position);

            if (position == data.Length)
            {
                if (!TMode.IsWindowed || isFinal)
                {
                    throw ThrowHelper.InvalidSourceJson(data, position, offset);
                }

                resumeStep = ResumeStep.AfterPropertyName;
                goto NextWindow;
            }

            if (data[position] != (byte)':')
            {
                throw ThrowHelper.InvalidSourceJson(data, position, offset);
            }

            position++;
            goto SkipToValue;

// The string at position continues after the end of the window, where its scan resumes.
SuspendString:
            stringStart = offset + position;
            end = ScanIncompleteString(data, position + 1, offset);
            stringEscaped = end < 0;
            position = stringEscaped ? ~end : end;
            resumeStep = ResumeStep.StringRemainder;
            goto NextWindow;

ContinueString:
            end = ReadStringRemainder(data, position, offset);

            if (end == IncompleteString)
            {
                if (!TMode.IsWindowed || isFinal)
                {
                    throw ThrowHelper.InvalidSourceJson(data, data.Length, offset);
                }

                end = ScanIncompleteString(data, position, offset);
                stringEscaped |= end < 0;
                position = end < 0 ? ~end : end;
                resumeStep = ResumeStep.StringRemainder;
                goto NextWindow;
            }

            if (end < 0)
            {
                end = ~end;
                stringEscaped = true;
            }

            rowWriter.Append(
                ref metaDb,
                stringIsPropertyName ? JsonTokenType.PropertyName : JsonTokenType.String,
                stringLocation,
                offset + end - stringStart,
                numberOfRows: 1,
                hasComplexChildren: stringEscaped);
            position = end;

            if (!stringIsPropertyName)
            {
                goto AfterValue;
            }

            ref var resumedObjectContainer = ref containers[stackIndex - 1];
            resumedObjectContainer.ChildCount++;

            // The bytes of the name are not in one window, so the name is not compared.
            if (TShape.HasShape)
            {
                pendingShape = shape!.ResolveUnexpectedName(
                    resumedObjectContainer.ShapeNode,
                    default,
                    ref resumedObjectContainer.NextField,
                    ref resumedObjectContainer.HasMismatch,
                    ref resumedObjectContainer.HasUnknownName);
            }

            goto AfterPropertyName;

// The input is an array whose elements are parsed into separate documents.
ArrayStart:
            position = SkipWhiteSpace(data, position);

            if (position == data.Length)
            {
                if (!TMode.IsWindowed || isFinal)
                {
                    throw ThrowHelper.InvalidSourceJson(data, position, offset);
                }

                resumeStep = ResumeStep.ArrayStart;
                goto NextWindow;
            }

            if (data[position] != (byte)'[')
            {
                throw ThrowHelper.InvalidSourceJson(data, position, offset);
            }

            position++;

FirstElement:
            position = SkipWhiteSpace(data, position);

            if (position == data.Length)
            {
                if (!TMode.IsWindowed || isFinal)
                {
                    throw ThrowHelper.InvalidSourceJson(data, position, offset);
                }

                resumeStep = ResumeStep.FirstElement;
                goto NextWindow;
            }

            if (data[position] == (byte)']')
            {
                goto ArrayEnd;
            }

            documents.StartElement(ref metaDb);
            rowWriter = new MetaDb.RowWriter(ref metaDb);

            if (TShape.HasShape)
            {
                pendingShape = shape!.Root;
            }

            goto ReadValue;

// The element that ends at position is complete.
ElementEnd:
            rowWriter.Complete(ref metaDb);
            documents.EndElement(ref metaDb);

            if (data[position] == (byte)']')
            {
                goto ArrayEnd;
            }

            if (data[position] != (byte)',')
            {
                throw ThrowHelper.InvalidSourceJson(data, position, offset);
            }

            position++;

NextElement:
            position = SkipWhiteSpace(data, position);

            if (position == data.Length)
            {
                if (!TMode.IsWindowed || isFinal)
                {
                    throw ThrowHelper.InvalidSourceJson(data, position, offset);
                }

                resumeStep = ResumeStep.NextElement;
                goto NextWindow;
            }

            documents.StartElement(ref metaDb);
            rowWriter = new MetaDb.RowWriter(ref metaDb);

            if (TShape.HasShape)
            {
                pendingShape = shape!.Root;
            }

            goto ReadValue;

// The array of element documents ends, the input after it is not read.
ArrayEnd:
            return;

// The value at position continues after the end of the window.
IncompleteValue:
            if (!TMode.IsWindowed || isFinal)
            {
                throw ThrowHelper.InvalidSourceJson(data, data.Length, offset);
            }

            resumeStep = ResumeStep.Value;

NextWindow:
            data = windows.GetNextWindow(offset + position, offset + data.Length);
            locationChunkStart -= position;
            locationChunkEnd -= position;
            offset += position;
            isFinal = offset + data.Length == windows.Length;
            position = 0;

            if (TDocuments.IsArrayOfElements)
            {
                switch (resumeStep)
                {
                    case ResumeStep.ArrayStart:
                        goto ArrayStart;

                    case ResumeStep.FirstElement:
                        goto FirstElement;

                    case ResumeStep.NextElement:
                        goto NextElement;
                }
            }

Resume:
            switch (resumeStep)
            {
                case ResumeStep.Value:
                    goto SkipToValue;

                case ResumeStep.ContainerStart:
                    goto ContainerStart;

                case ResumeStep.AfterValue:
                    goto AfterValue;

                case ResumeStep.AfterComma:
                    goto AfterComma;

                case ResumeStep.StringRemainder:
                    goto ContinueString;

                default:
                    goto AfterPropertyName;
            }
        }
        finally
        {
            if (TMode.IsWindowed)
            {
                windows.ReturnStitch();
            }
        }
    }

    /// <summary>
    /// Reads the expected fields of the innermost open object from <paramref name="position"/> on,
    /// with their values and the containers that open and close behind them, up to the first token
    /// that <see cref="ParseJson{TMode, TDocuments, TShape}"/> has to read.
    /// </summary>
    /// <param name="data">
    /// The bytes of the window that lie in the data chunk of the position.
    /// </param>
    /// <param name="position">
    /// The position of the name token of the next expected field of the object. The caller has
    /// compared it, so <paramref name="data"/> has the bytes that the comparison reads.
    /// </param>
    /// <param name="locationOffset">
    /// The distance from a position to its packed data location.
    /// </param>
    /// <param name="shape">The expected shape of the input.</param>
    /// <param name="containers">
    /// The containers up to the maximum depth. The innermost open one is an object that has only
    /// expected fields so far.
    /// </param>
    /// <param name="stackIndex">The number of open containers.</param>
    /// <param name="rowWriter">
    /// The writer at the next row, which the caller advances by the rows that were written. Its
    /// current chunk takes at least two more rows.
    /// </param>
    /// <param name="resumePoint">The point where the parser continues.</param>
    private static void ReadExpectedFields(
        ReadOnlySpan<byte> data,
        int position,
        int locationOffset,
        SourceResultShape shape,
        Span<Container> containers,
        int stackIndex,
        MetaDb.RowWriter rowWriter,
        out ResumePoint resumePoint)
    {
        // The loop keeps its state in registers, so it calls only methods that are inlined.
        var nodes = shape.Nodes;
        var fields = shape.Fields;

        Debug.Assert(rowWriter.FreeRows >= 2);

        // The next row and its cursor move together. Every step that writes rows starts at
        // lastRowPair or before it and writes at most two.
        ref var nextRow = ref rowWriter.NextRow;
        ref var lastRowPair = ref Unsafe.Add(ref nextRow, (rowWriter.FreeRows - 2) * DbRow.Size);
        var nextCursor = rowWriter.NextRowCursorValue;

        ref var firstContainer = ref containers[0];
        ref var lastContainer = ref containers[^1];

        // The child count of the innermost container is also its next expected field.
        ref var container = ref containers[stackIndex - 1];
        ref readonly var node = ref nodes[container.ShapeNode];
        var childCount = container.ChildCount;
        ref readonly var field = ref fields[node.FirstField + childCount];
        var stringStart = 0;
        int pendingShape;
        ResumeStep nextStep;
        byte current;
        int end;

        // The caller has compared the first name.
        Debug.Assert(
            data.Length - position >= field.MinReadableLength
                && field.IsNameTokenAt(
                    ref Unsafe.Add(ref MemoryMarshal.GetReference(data), position)));
        goto WriteName;

ReadName:
        if (Unsafe.IsAddressGreaterThan(ref nextRow, ref lastRowPair)
            || (uint)childCount >= (uint)node.FieldCount)
        {
            goto UnmatchedName;
        }

        field = ref fields[node.FirstField + childCount];

        if (data.Length - position < field.MinReadableLength
            || !field.IsNameTokenAt(ref Unsafe.Add(ref MemoryMarshal.GetReference(data), position)))
        {
            goto UnmatchedName;
        }

WriteName:
        DbRow.Write(
            ref nextRow,
            JsonTokenType.PropertyName,
            position + locationOffset,
            field.TokenLength - 1,
            numberOfRows: 1,
            hasComplexChildren: false);
        nextRow = ref Unsafe.Add(ref nextRow, DbRow.Size);
        nextCursor++;
        position += field.TokenLength;
        pendingShape = field.Child;
        childCount++;

ReadValue:
        if ((uint)position >= (uint)data.Length)
        {
            nextStep = ResumeStep.Value;
            goto Stop;
        }

        current = data[position];

        if (current == (byte)'"')
        {
            var closingQuote = SkipPlainStringBytes(data, position + 1);

            // The scan stops before an escape sequence, a control character or the end of the
            // data, where ParseJson reads the rest of the string.
            if ((uint)closingQuote >= (uint)data.Length || data[closingQuote] != (byte)'"')
            {
                stringStart = position;
                position = closingQuote;
                nextStep = ResumeStep.StringRemainder;
                goto Stop;
            }

            DbRow.Write(
                ref nextRow,
                JsonTokenType.String,
                position + locationOffset,
                closingQuote + 1 - position,
                numberOfRows: 1,
                hasComplexChildren: false);
            nextRow = ref Unsafe.Add(ref nextRow, DbRow.Size);
            nextCursor++;
            position = closingQuote + 1;
            goto AfterValue;
        }

        if (current is (byte)'{' or (byte)'[')
        {
            var isArray = current == (byte)'[';

            // ParseJson rejects a container beyond the maximum depth, and reads an object that
            // has no expected shape.
            if (Unsafe.AreSame(ref container, ref lastContainer) || (!isArray && pendingShape < 0))
            {
                nextStep = ResumeStep.Value;
                goto Stop;
            }

            container.HasComplexChildren = true;
            container.ChildCount = childCount;
            container.NextField = childCount;

            container = ref Unsafe.Add(ref container, 1);
            container = new Container(
                Cursor.FromValue(nextCursor),
                position + locationOffset,
                pendingShape,
                isArray);
            childCount = 0;
            nextRow = ref Unsafe.Add(ref nextRow, DbRow.Size);
            nextCursor++;
            position++;

            if (!isArray)
            {
                node = ref nodes[pendingShape];
                goto ReadName;
            }

            position = SkipWhiteSpaceInline(data, position);

            if ((uint)position >= (uint)data.Length)
            {
                nextStep = ResumeStep.ContainerStart;
                goto Stop;
            }

            if (data[position] == (byte)']')
            {
                goto CloseContainer;
            }

            goto ReadElement;
        }

        JsonTokenType tokenType;

        // A literal is compared only when five bytes are readable, the length of the longest one.
        // ParseJson reads a literal at the end of the data.
        var literal = BitConverter.IsLittleEndian && data.Length - position > sizeof(uint)
            ? Unsafe.ReadUnaligned<uint>(
                ref Unsafe.Add(ref MemoryMarshal.GetReference(data), position))
            : 0;

        if (literal == TrueLiteral)
        {
            tokenType = JsonTokenType.True;
            end = position + 4;
        }
        else if (literal == NullLiteral)
        {
            tokenType = JsonTokenType.Null;
            end = position + 4;
        }
        else if (literal == FalseLiteralStart && data[position + 4] == (byte)'e')
        {
            tokenType = JsonTokenType.False;
            end = position + 5;
        }
        else
        {
            tokenType = JsonTokenType.Number;
            end = ReadShortNumber(data, position);

            if (end < 0)
            {
                end = SkipWhiteSpaceInline(data, position);

                if (end != position)
                {
                    position = end;
                    goto ReadValue;
                }

                nextStep = ResumeStep.Value;
                goto Stop;
            }
        }

        DbRow.Write(
            ref nextRow,
            tokenType,
            position + locationOffset,
            end - position,
            numberOfRows: 1,
            hasComplexChildren: false);
        nextRow = ref Unsafe.Add(ref nextRow, DbRow.Size);
        nextCursor++;
        position = end;

AfterValue:
        if ((uint)position >= (uint)data.Length)
        {
            nextStep = ResumeStep.AfterValue;
            goto Stop;
        }

        current = data[position];

        if (current == (byte)',')
        {
            position++;

            if (container.IsArray)
            {
                goto ReadElement;
            }

            goto ReadName;
        }

        if (current != (container.IsArray ? (byte)']' : (byte)'}'))
        {
            end = SkipWhiteSpaceInline(data, position);

            if (end != position)
            {
                position = end;
                goto AfterValue;
            }

            nextStep = ResumeStep.AfterValue;
            goto Stop;
        }

CloseContainer:
        if (Unsafe.AreSame(ref container, ref firstContainer)
            || Unsafe.IsAddressGreaterThan(ref nextRow, ref lastRowPair)
            || ((container.Start.Value ^ nextCursor) >> Cursor.ChunkShift) != 0)
        {
            // ParseJson closes the root and a container that starts in another row chunk.
            nextStep = ResumeStep.AfterValue;
            goto Stop;
        }

        var numberOfRows = (int)(nextCursor - container.Start.Value) + 1;

        // The container can start before the first row that this method has written.
        ref var startRow = ref Unsafe.Subtract(ref nextRow, (numberOfRows - 1) * DbRow.Size);

        if (container.IsArray)
        {
            DbRow.Write(
                ref startRow,
                JsonTokenType.StartArray,
                container.StartLocation,
                childCount,
                numberOfRows,
                container.HasComplexChildren);
            DbRow.Write(
                ref nextRow,
                JsonTokenType.EndArray,
                position + locationOffset,
                childCount,
                numberOfRows,
                hasComplexChildren: false);
        }
        else
        {
            var isIdentified = node.IsIdentified && childCount == node.FieldCount;

            DbRow.Write(
                ref startRow,
                JsonTokenType.StartObject,
                container.StartLocation,
                childCount,
                numberOfRows,
                container.HasComplexChildren);
            DbRow.Write(
                ref nextRow,
                JsonTokenType.EndObject,
                position + locationOffset,
                isIdentified ? container.ShapeNode : 0,
                numberOfRows,
                hasComplexChildren: isIdentified);
        }

        nextRow = ref Unsafe.Add(ref nextRow, DbRow.Size);
        nextCursor++;
        position++;
        container = ref Unsafe.Subtract(ref container, 1);
        childCount = container.ChildCount;

        if (!container.IsArray)
        {
            // The counts of an object with unexpected properties stay as ParseJson left them.
            if (!container.HasOnlyExpectedFields)
            {
                nextStep = ResumeStep.AfterValue;
                goto CreateResumePoint;
            }

            node = ref nodes[container.ShapeNode];
        }

        goto AfterValue;

UnmatchedName:
        end = SkipWhiteSpaceInline(data, position);

        if (end != position)
        {
            position = end;
            goto ReadName;
        }

        // Only the first name can be replaced by the end of an empty object.
        if (childCount == 0 && (uint)position < (uint)data.Length && data[position] == (byte)'}')
        {
            goto CloseContainer;
        }

        nextStep = childCount == 0 ? ResumeStep.ContainerStart : ResumeStep.AfterComma;
        goto Stop;

ReadElement:
        if (Unsafe.IsAddressGreaterThan(ref nextRow, ref lastRowPair))
        {
            // The first element of an array is known to exist, so it resumes like a later one.
            nextStep = ResumeStep.AfterComma;
            goto Stop;
        }

        childCount++;
        pendingShape = container.ShapeNode;
        goto ReadValue;

Stop:
        container.ChildCount = childCount;
        container.NextField = childCount;

CreateResumePoint:
        var containerOffset = (int)Unsafe.ByteOffset(ref firstContainer, ref container);
        resumePoint = new ResumePoint(
            nextStep,
            position,
            (containerOffset / Unsafe.SizeOf<Container>()) + 1,
            pendingShape,
            (int)(nextCursor - rowWriter.NextRowCursorValue),
            stringStart);
    }

    /// <summary>
    /// Gets the end position of the adjacent chunks that start with the chunk at
    /// <paramref name="chunkIndex"/>, which starts at <paramref name="chunkStart"/>.
    /// </summary>
    private static int GetRunEnd(MemorySegment[] segments, int length, int chunkIndex, int chunkStart)
    {
        var first = segments[chunkIndex];
        var runEnd = chunkStart + first.Length;

        for (var i = chunkIndex + 1; runEnd < length; i++)
        {
            var segment = segments[i];

            if (!ReferenceEquals(segment.Buffer, first.Buffer)
                || segment.Offset != first.Offset + (runEnd - chunkStart))
            {
                break;
            }

            runEnd += segment.Length;
        }

        return runEnd;
    }

    /// <summary>
    /// Maps the window <paramref name="position"/> of a token to its packed data location. Positions
    /// are mapped in increasing order, starting with the data chunk at <paramref name="chunk"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int MapLocation(int position, bool singleChunk, ref int chunk, ref int chunkStart, ref int chunkEnd)
    {
        if (singleChunk)
        {
            return position;
        }

        while (position >= chunkEnd)
        {
            chunkStart = chunkEnd;
            chunkEnd += GetDataChunkSize(++chunk);
        }

        return EncodeDataLocation(chunk, position - chunkStart);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SkipWhiteSpace(ReadOnlySpan<byte> data, int position)
    {
        if ((uint)position < (uint)data.Length && data[position] > (byte)' ')
        {
            return position;
        }

        return SkipWhiteSpaceRun(data, position);
    }

    private static int SkipWhiteSpaceRun(ReadOnlySpan<byte> data, int position)
    {
        var scalarEnd = Math.Min(data.Length, position + ScalarWhiteSpaceScanLength);

        while (position < scalarEnd)
        {
            if (!IsWhiteSpace(data[position]))
            {
                return position;
            }

            position++;
        }

        var index = data[position..].IndexOfAnyExcept(s_whiteSpaceBytes);
        return index == -1 ? data.Length : position + index;
    }

    // Skips white space like SkipWhiteSpace, without a call to a method that is not inlined.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SkipWhiteSpaceInline(ReadOnlySpan<byte> data, int position)
    {
        if ((uint)position < (uint)data.Length && data[position] > (byte)' ')
        {
            return position;
        }

        while (data.Length - position >= Vector128<byte>.Count)
        {
            var block = Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(data), (nuint)position);
            var whiteSpace = Vector128.Equals(block, Vector128.Create((byte)' '))
                | Vector128.Equals(block, Vector128.Create((byte)'\n'))
                | Vector128.Equals(block, Vector128.Create((byte)'\r'))
                | Vector128.Equals(block, Vector128.Create((byte)'\t'));
            var otherBits = (~whiteSpace).ExtractMostSignificantBits();

            if (otherBits != 0)
            {
                return position + BitOperations.TrailingZeroCount(otherBits);
            }

            position += Vector128<byte>.Count;
        }

        while ((uint)position < (uint)data.Length && IsWhiteSpace(data[position]))
        {
            position++;
        }

        return position;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsWhiteSpace(byte value)
        => value is (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t';

    /// <summary>
    /// Reads the string that starts with the quote at <paramref name="start"/> and returns the
    /// position after its closing quote. The bitwise complement of that position is returned for a
    /// string with escape sequences, and <see cref="IncompleteString"/> when <paramref name="data"/>
    /// ends before the closing quote.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ReadString(ReadOnlySpan<byte> data, int start, int offset)
    {
        var position = start + 1;
        var scalarEnd = Math.Min(data.Length, position + ScalarStringStartScanLength);

        while (position < scalarEnd)
        {
            var current = data[position];

            if (current == (byte)'"')
            {
                return position + 1;
            }

            if (current == (byte)'\\' || current < (byte)' ')
            {
                break;
            }

            position++;
        }

        return ReadStringRemainder(data, position, offset);
    }

    /// <summary>
    /// Skips the bytes of a string from <paramref name="position"/> on that are not a quote, a
    /// backslash or a control character. The scan also stops where fewer than 16 bytes of
    /// <paramref name="data"/> are left.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SkipPlainStringBytes(ReadOnlySpan<byte> data, int position)
    {
        const int blockSize = 16;

        while (data.Length - position >= blockSize)
        {
            ref var next = ref Unsafe.Add(ref MemoryMarshal.GetReference(data), position);
            var stopBits = GetStringStops(ref next, 0).ExtractMostSignificantBits();

            if (stopBits != 0)
            {
                return position + BitOperations.TrailingZeroCount(stopBits);
            }

            position += blockSize;

            // A string that does not end in its first block is mostly long.
            while (data.Length - position >= 4 * blockSize)
            {
                next = ref Unsafe.Add(ref MemoryMarshal.GetReference(data), position);

                var stops0 = GetStringStops(ref next, 0);
                var stops1 = GetStringStops(ref next, blockSize);
                var stops2 = GetStringStops(ref next, 2 * blockSize);
                var stops3 = GetStringStops(ref next, 3 * blockSize);

                if ((stops0 | stops1 | stops2 | stops3).ExtractMostSignificantBits() != 0)
                {
                    var low = stops0.ExtractMostSignificantBits()
                        | (stops1.ExtractMostSignificantBits() << blockSize);
                    var high = stops2.ExtractMostSignificantBits()
                        | (stops3.ExtractMostSignificantBits() << blockSize);

                    return position
                        + BitOperations.TrailingZeroCount(low | ((ulong)high << (2 * blockSize)));
                }

                position += 4 * blockSize;
            }
        }

        return position;
    }

    /// <summary>
    /// Marks the quotes, backslashes and control characters in the 16 bytes at
    /// <paramref name="offset"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> GetStringStops(ref byte source, nuint offset)
    {
        var block = Vector128.LoadUnsafe(ref source, offset);

        if (Ssse3.IsSupported)
        {
            // Clamp controls to 0x1F, then each stop byte has a distinct low nibble.
            // Shuffle returns zero for non-ASCII bytes, which cannot match the clamped bytes.
            var candidates = Vector128.Create(
                0, 0, (byte)'"', 0, 0, 0, 0, 0,
                0, 0, 0, 0, (byte)'\\', 0, 0, 0x1F);
            var clamped = Vector128.Max(block, Vector128.Create((byte)0x1F));

            return Vector128.Equals(clamped, Ssse3.Shuffle(candidates, clamped));
        }

        return Vector128.Equals(block, Vector128.Create((byte)'"'))
            | Vector128.Equals(block, Vector128.Create((byte)'\\'))
            | Vector128.Equals(Vector128.Min(block, Vector128.Create((byte)0x1F)), block);
    }

    /// <summary>
    /// Reads the rest of a string from <paramref name="position"/>, with the result of
    /// <see cref="ReadString"/>.
    /// </summary>
    private static int ReadStringRemainder(ReadOnlySpan<byte> data, int position, int offset)
    {
        var escaped = false;

        while (true)
        {
            var index = data[position..].IndexOfAny(s_stringStopBytes);

            if (index == -1)
            {
                return IncompleteString;
            }

            position += index;
            var stop = data[position];

            if (stop == (byte)'"')
            {
                return escaped ? ~(position + 1) : position + 1;
            }

            if (stop != (byte)'\\')
            {
                throw ThrowHelper.InvalidSourceJson(data, position, offset);
            }

            escaped = true;
            position = ReadEscapeSequence(data, position, offset);

            if (position < 0)
            {
                return IncompleteString;
            }

            var scalarEnd = Math.Min(data.Length, position + ScalarStringScanLength);

            while (position < scalarEnd)
            {
                var current = data[position];

                if (current == (byte)'"')
                {
                    return ~(position + 1);
                }

                if (current == (byte)'\\')
                {
                    position = ReadEscapeSequence(data, position, offset);

                    if (position < 0)
                    {
                        return IncompleteString;
                    }

                    scalarEnd = Math.Min(data.Length, position + ScalarStringScanLength);
                    continue;
                }

                if (current < (byte)' ')
                {
                    throw ThrowHelper.InvalidSourceJson(data, position, offset);
                }

                position++;
            }
        }
    }

    /// <summary>
    /// Gets the position at which the read of a string that continues after the end of
    /// <paramref name="data"/> resumes, from <paramref name="position"/> in the string. The bitwise
    /// complement of the position is returned when the bytes from <paramref name="position"/> have
    /// escape sequences.
    /// </summary>
    private static int ScanIncompleteString(ReadOnlySpan<byte> data, int position, int offset)
    {
        var escaped = false;

        while (true)
        {
            var index = data[position..].IndexOfAny(s_stringStopBytes);

            if (index == -1)
            {
                position = data.Length;
                break;
            }

            // The string is incomplete, so the scan only stops at escape sequences.
            position += index;
            Debug.Assert(data[position] == (byte)'\\', "An incomplete string only stops at escapes.");
            escaped = true;
            var next = ReadEscapeSequence(data, position, offset);

            // An escape sequence that continues after the end of the data is read again.
            if (next < 0)
            {
                break;
            }

            position = next;
        }

        return escaped ? ~position : position;
    }

    /// <summary>
    /// Validates the escape sequence that starts with the backslash at <paramref name="start"/> and
    /// returns the position after it, or -1 when <paramref name="data"/> ends before it.
    /// </summary>
    private static int ReadEscapeSequence(ReadOnlySpan<byte> data, int start, int offset)
    {
        var position = start + 1;

        if (position == data.Length)
        {
            return -1;
        }

        switch (data[position])
        {
            case (byte)'"':
            case (byte)'\\':
            case (byte)'/':
            case (byte)'b':
            case (byte)'f':
            case (byte)'n':
            case (byte)'r':
            case (byte)'t':
                return position + 1;

            case (byte)'u':
                for (var i = 1; i <= 4; i++)
                {
                    if (position + i == data.Length)
                    {
                        return -1;
                    }

                    if (!char.IsAsciiHexDigit((char)data[position + i]))
                    {
                        throw ThrowHelper.InvalidSourceJson(data, position + i, offset);
                    }
                }

                return position + 5;

            default:
                throw ThrowHelper.InvalidSourceJson(data, position, offset);
        }
    }

    /// <summary>
    /// Reads the literal that starts at <paramref name="start"/> and returns the position after it,
    /// or -1 when <paramref name="data"/> ends before it.
    /// </summary>
    private static int ReadLiteral(ReadOnlySpan<byte> data, int start, int offset, ReadOnlySpan<byte> literal)
    {
        var remaining = data[start..];

        if (!remaining.StartsWith(literal))
        {
            var matched = remaining.CommonPrefixLength(literal);

            if (matched == remaining.Length)
            {
                return -1;
            }

            throw ThrowHelper.InvalidSourceJson(data, start + matched, offset);
        }

        return start + literal.Length;
    }

    /// <summary>
    /// Reads the number that starts at <paramref name="start"/> and returns the position after it, or
    /// -1 when the number reaches the end of <paramref name="data"/>.
    /// </summary>
    private static int ReadNumber(ReadOnlySpan<byte> data, int start, int offset)
    {
        var position = start;

        if (data[position] == (byte)'-')
        {
            position++;

            if (position == data.Length)
            {
                return -1;
            }
        }

        if (data[position] == (byte)'0')
        {
            position++;
        }
        else if (IsNonZeroDigit(data[position]))
        {
            position = SkipDigits(data, position + 1);
        }
        else
        {
            throw ThrowHelper.InvalidSourceJson(data, position, offset);
        }

        if (position == data.Length)
        {
            return -1;
        }

        var nextByte = data[position];

        if (nextByte is (byte)',' or (byte)'}' or (byte)']')
        {
            return position;
        }

        if (nextByte == (byte)'.')
        {
            position++;

            if (position == data.Length)
            {
                return -1;
            }

            if (!char.IsAsciiDigit((char)data[position]))
            {
                throw ThrowHelper.InvalidSourceJson(data, position, offset);
            }

            position = SkipDigits(data, position + 1);

            if (position == data.Length)
            {
                return -1;
            }
        }

        if ((data[position] | 0x20) == (byte)'e')
        {
            position++;

            if (position < data.Length && data[position] is (byte)'+' or (byte)'-')
            {
                position++;
            }

            if (position == data.Length)
            {
                return -1;
            }

            if (!char.IsAsciiDigit((char)data[position]))
            {
                throw ThrowHelper.InvalidSourceJson(data, position, offset);
            }

            position = SkipDigits(data, position + 1);

            if (position == data.Length)
            {
                return -1;
            }
        }

        if (!IsNumberDelimiter(data[position]))
        {
            throw ThrowHelper.InvalidSourceJson(data, position, offset);
        }

        return position;
    }

    /// <summary>
    /// Reads the number that starts at <paramref name="start"/> and returns the position after it,
    /// or -1 when it is not a valid number that is followed by a delimiter within the first
    /// <see cref="ShortNumberScanLength"/> bytes from <paramref name="start"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ReadShortNumber(ReadOnlySpan<byte> data, int start)
    {
        var number = MemoryMarshal.CreateReadOnlySpan(
            ref MemoryMarshal.GetReference(data),
            start + Math.Min(data.Length - start, ShortNumberScanLength));
        var integer = data[start] == (byte)'-' ? start + 1 : start;
        var position = SkipDigits(number, integer);

        if (position == integer || (position > integer + 1 && data[integer] == (byte)'0'))
        {
            return -1;
        }

        if ((uint)position < (uint)number.Length && number[position] == (byte)'.')
        {
            var fraction = position + 1;
            position = SkipDigits(number, fraction);

            if (position == fraction)
            {
                return -1;
            }
        }

        if ((uint)position >= (uint)number.Length)
        {
            return -1;
        }

        if (number[position] is (byte)',' or (byte)'}' or (byte)']')
        {
            return position;
        }

        if ((number[position] | 0x20) == (byte)'e')
        {
            var exponent = position + 1;

            if ((uint)exponent < (uint)number.Length && number[exponent] is (byte)'+' or (byte)'-')
            {
                exponent++;
            }

            position = SkipDigits(number, exponent);

            if (position == exponent || (uint)position >= (uint)number.Length)
            {
                return -1;
            }
        }

        return IsNumberDelimiter(number[position]) ? position : -1;
    }

    /// <summary>
    /// Reads the number that starts at <paramref name="start"/> and ends with the input, and returns
    /// the end of <paramref name="data"/>.
    /// </summary>
    private static int ReadNumberAtEndOfInput(
        ReadOnlySpan<byte> data,
        int start,
        int offset,
        ArrayPool<byte> bufferPool)
    {
        // The number is read again followed by a delimiter, which ends a complete number.
        var number = data[start..];
        var buffer = bufferPool.Rent(number.Length + 1);

        try
        {
            number.CopyTo(buffer);
            buffer[number.Length] = (byte)' ';

            if (ReadNumber(buffer.AsSpan(0, number.Length + 1), 0, offset + start) != number.Length)
            {
                throw ThrowHelper.InvalidSourceJson(data, data.Length, offset);
            }
        }
        finally
        {
            bufferPool.Return(buffer);
        }

        return data.Length;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SkipDigits(ReadOnlySpan<byte> data, int position)
    {
        while ((uint)position < (uint)data.Length && char.IsAsciiDigit((char)data[position]))
        {
            position++;
        }

        return position;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsNonZeroDigit(byte value) => (uint)(value - '1') <= '9' - '1';

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsNumberDelimiter(byte value)
        => value is (byte)',' or (byte)'}' or (byte)']' or (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t';

    private static byte[] CreateStringStopBytes()
    {
        var bytes = new byte[0x22];

        for (var i = 0; i < 0x20; i++)
        {
            bytes[i] = (byte)i;
        }

        bytes[0x20] = (byte)'"';
        bytes[0x21] = (byte)'\\';
        return bytes;
    }

    /// <summary>
    /// The step at which the parser continues in the next window or at a <see cref="ResumePoint"/>.
    /// </summary>
    private enum ResumeStep
    {
        Value,
        ContainerStart,
        AfterValue,
        AfterComma,
        StringRemainder,
        AfterPropertyName,
        ArrayStart,
        FirstElement,
        NextElement
    }

    /// <summary>
    /// Whether the parser reads its input in more than one window.
    /// </summary>
    private interface IWindowMode
    {
        static abstract bool IsWindowed { get; }
    }

    private readonly struct SingleWindow : IWindowMode
    {
        public static bool IsWindowed => false;
    }

    private readonly struct MultipleWindows : IWindowMode
    {
        public static bool IsWindowed => true;
    }

    /// <summary>
    /// Whether the parser reads its input with an expected shape.
    /// </summary>
    private interface IShapeMode
    {
        static abstract bool HasShape { get; }
    }

    private readonly struct NoShape : IShapeMode
    {
        public static bool HasShape => false;
    }

    private readonly struct ExpectedShape : IShapeMode
    {
        public static bool HasShape => true;
    }

    /// <summary>
    /// Whether the parser reads one document, or an array whose elements are separate documents.
    /// </summary>
    private interface IDocumentMode
    {
        static abstract bool IsArrayOfElements { get; }

        /// <summary>
        /// Starts the document of the next element in <paramref name="metaDb"/>.
        /// </summary>
        void StartElement(ref MetaDb metaDb);

        /// <summary>
        /// Completes the document of the element in <paramref name="metaDb"/>.
        /// </summary>
        void EndElement(ref MetaDb metaDb);
    }

    private readonly struct SingleDocument : IDocumentMode
    {
        public static bool IsArrayOfElements => false;

        public void StartElement(ref MetaDb metaDb)
        {
        }

        public void EndElement(ref MetaDb metaDb)
        {
        }
    }

    /// <summary>
    /// The documents of the elements of an array, which share the data chunks of the array.
    /// </summary>
    private struct ElementDocuments(IMemoryArena arena, MemorySegment[] segments, int usedChunks) : IDocumentMode
    {
        private bool _hasOpenElement;

        public static bool IsArrayOfElements => true;

        /// <summary>
        /// The documents of the completed elements.
        /// </summary>
        public List<SourceResultDocument> Documents { get; } = [];

        public void StartElement(ref MetaDb metaDb)
        {
            metaDb = MetaDb.CreateForEstimatedRows(arena, 1);
            _hasOpenElement = true;
        }

        public void EndElement(ref MetaDb metaDb)
        {
            Documents.Add(new SourceResultDocument(metaDb, segments, usedChunks, shape: null));
            metaDb = default;
            _hasOpenElement = false;
        }

        /// <summary>
        /// Disposes the completed documents and the element in <paramref name="metaDb"/>.
        /// </summary>
        public readonly void Dispose(ref MetaDb metaDb)
        {
            if (_hasOpenElement)
            {
                metaDb.Dispose();
            }

            foreach (var document in Documents)
            {
                document.Dispose();
            }
        }
    }

    /// <summary>
    /// An open container of the parser.
    /// </summary>
    private struct Container(Cursor start, int startLocation, int shapeNode, bool isArray)
    {
        public readonly Cursor Start = start;

        public readonly int StartLocation = startLocation;

        public int ChildCount;

        /// <summary>
        /// The shape node of the object or of the objects in the array.
        /// </summary>
        public readonly int ShapeNode = shapeNode;

        /// <summary>
        /// The position of the next expected field of an object.
        /// </summary>
        public int NextField;

        public readonly bool IsArray = isArray;

        /// <summary>
        /// Whether a child is an object or an array.
        /// </summary>
        public bool HasComplexChildren;

        /// <summary>
        /// Whether the object had a property other than the expected one.
        /// </summary>
        public bool HasMismatch;

        /// <summary>
        /// Whether the object had a property that none of its later expected fields names.
        /// </summary>
        public bool HasUnknownName;

        /// <summary>
        /// Whether the properties of the object so far are its first expected fields, in order.
        /// </summary>
        public readonly bool HasOnlyExpectedFields
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => !HasMismatch && ChildCount == NextField;
        }
    }

    /// <summary>
    /// The point where the parser continues after it has read expected fields.
    /// </summary>
    private readonly struct ResumePoint(
        ResumeStep nextStep,
        int position,
        int stackIndex,
        int pendingShape,
        int rowCount,
        int stringStart)
    {
        /// <summary>
        /// The step of the parser that continues at <see cref="Position"/>.
        /// </summary>
        public readonly ResumeStep NextStep = nextStep;

        public readonly int Position = position;

        public readonly int StackIndex = stackIndex;

        /// <summary>
        /// The shape node of the value that is read next.
        /// </summary>
        public readonly int PendingShape = pendingShape;

        /// <summary>
        /// The number of rows that were written for the expected fields.
        /// </summary>
        public readonly int RowCount = rowCount;

        /// <summary>
        /// The position of the string value that continues at <see cref="Position"/> when the
        /// next step is <see cref="ResumeStep.StringRemainder"/>.
        /// </summary>
        public readonly int StringStart = stringStart;
    }

    /// <summary>
    /// The windows of an input that lies in gap-free data chunks.
    /// </summary>
    private struct InputWindows(MemorySegment[]? segments, int length, ArrayPool<byte> bufferPool)
    {
        private byte[]? _stitch;

        /// <summary>
        /// The length of the input in bytes.
        /// </summary>
        public readonly int Length = length;

        /// <summary>
        /// Gets the window of the input that starts at <paramref name="start"/> and ends after
        /// <paramref name="previousEnd"/>, the end of the window before it.
        /// </summary>
        public ReadOnlySpan<byte> GetNextWindow(int start, int previousEnd)
        {
            var chunks = segments!;
            var chunkIndex = 0;
            var chunkStart = 0;

            while (chunkStart + chunks[chunkIndex].Length <= start)
            {
                chunkStart += chunks[chunkIndex].Length;
                chunkIndex++;
            }

            var runEnd = Math.Min(GetRunEnd(chunks, Length, chunkIndex, chunkStart), Length);
            var segment = chunks[chunkIndex];

            if (runEnd > previousEnd)
            {
                return segment.Buffer.AsSpan(segment.Offset + (start - chunkStart), runEnd - start);
            }

            // The window would end where the window before it ended, so it is read from a copy that
            // extends into the chunks after it.
            var stitchEnd = (int)Math.Min(Length, previousEnd + Math.Max(MinStitchExtension, (long)previousEnd - start));
            var stitchLength = stitchEnd - start;

            if (_stitch is null || _stitch.Length < stitchLength)
            {
                ReturnStitch();
                _stitch = bufferPool.Rent(stitchLength);
            }

            var written = 0;

            while (written < stitchLength)
            {
                segment = chunks[chunkIndex];
                var chunkOffset = start + written - chunkStart;
                var count = Math.Min(segment.Length - chunkOffset, stitchLength - written);
                segment.Buffer.AsSpan(segment.Offset + chunkOffset, count).CopyTo(_stitch.AsSpan(written));
                written += count;
                chunkStart += segment.Length;
                chunkIndex++;
            }

            return _stitch.AsSpan(0, stitchLength);
        }

        /// <summary>
        /// Clears the copy buffer and returns it to the pool.
        /// </summary>
        public void ReturnStitch()
        {
            if (_stitch is not null)
            {
                _stitch.AsSpan().Clear();
                bufferPool.Return(_stitch);
                _stitch = null;
            }
        }
    }
}
