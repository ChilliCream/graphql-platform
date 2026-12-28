using System.Buffers;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.ApolloFederation;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Language;
using HotChocolate.Text.Json;
using HotChocolate.Types;
using ObjectFieldNode = HotChocolate.Language.ObjectFieldNode;

namespace HotChocolate.Fusion.Execution.Results;

internal sealed partial class FetchResultStore
{
    private const string TypeNameFieldName = "__typename";
    private const int MaxRowShapeLength = 16;
    private const int MaxRowShapePrefixLength = 128;
    private static ReadOnlySpan<byte> TypeNameFieldNameUtf8 => "__typename"u8;

    private static readonly ArrayPool<EntityResultPath> s_entityResultPathPool =
        ArrayPool<EntityResultPath>.Shared;

    public bool AddRepresentationResult(
        SelectionPath sourcePath,
        SourceSchemaResult result,
        RepresentationValue representation,
        ResultSelectionSet resultSelectionSet,
        bool containsErrors)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(sourcePath);
        ArgumentNullException.ThrowIfNull(result);

        var dataElement = GetDataElement(sourcePath, result);
        var errors = containsErrors ? result.Errors : null;
        var errorTrie = containsErrors ? GetErrorTrie(sourcePath, errors?.Trie) : null;
        var resultPaths = representation.ResultPaths.AsSpan();

        lock (_lock)
        {
            _memory.Add(result);

            try
            {
                var hasSourceErrors = errors is not null
                    && (!errors.RootErrors.IsDefaultOrEmpty
                        || errorTrie?.FindFirstError() is not null);

                if (dataElement.ValueKind is not JsonValueKind.Array)
                {
                    if (hasSourceErrors)
                    {
                        return SaveRepresentationSourceErrorsUnsafe(
                            _result.Data,
                            errors!,
                            errorTrie,
                            resultPaths,
                            resultSelectionSet);
                    }

                    return SaveRepresentationProtocolErrorUnsafe(
                        _result.Data,
                        ThrowHelper.InvalidRepresentationResultKind(sourcePath, dataElement.ValueKind),
                        resultPaths,
                        resultSelectionSet);
                }

                var resultCount = dataElement.GetArrayLength();
                if (resultPaths.IsEmpty || resultCount != resultPaths.Length)
                {
                    if (hasSourceErrors
                        && !SaveRepresentationSourceErrorsUnsafe(
                            _result.Data,
                            errors!,
                            errorTrie,
                            resultPaths,
                            resultSelectionSet))
                    {
                        return false;
                    }

                    return SaveRepresentationProtocolErrorUnsafe(
                        _result.Data,
                        ThrowHelper.RepresentationResultCountMismatch(
                            sourcePath,
                            resultCount,
                            resultPaths.Length),
                        resultPaths,
                        resultSelectionSet);
                }

                if (errors?.RootErrors is { Length: > 0 } rootErrors)
                {
                    _errors ??= [];

                    foreach (var rootError in rootErrors)
                    {
                        _errors.Add(_errorHandler.Handle(rootError));
                    }
                }

                return SaveRepresentationResultUnsafe(
                    _result.Data,
                    dataElement,
                    errorTrie,
                    resultPaths,
                    resultSelectionSet);
            }
            finally
            {
                ReturnRepresentationPathSegmentsUnsafe(representation);
                ReturnPathSegmentsUnsafe(result);
            }
        }
    }

    public RepresentationValue CreateRepresentationVariableValue(
        SelectionPath selectionSet,
        IReadOnlyList<ObjectFieldNode> requestVariables,
        ReadOnlySpan<OperationRequirement> requiredData,
        ImmutableArray<RepresentationShapeNode> requiredShape,
        string entityTypeName,
        string representationsVariableName)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(selectionSet);
        ArgumentNullException.ThrowIfNull(requestVariables);

        if (requiredData.Length == 0)
        {
            return RepresentationValue.Empty;
        }

        lock (_lock)
        {
            var elements = CollectTargetElementsUnsafe(selectionSet);

            if (elements.IsEmpty)
            {
                return RepresentationValue.Empty;
            }

            return BuildRepresentationValueUnsafe(
                elements,
                requestVariables,
                requiredShape,
                entityTypeName,
                representationsVariableName,
                contextValues: []);
        }
    }

    /// <summary>
    /// Creates one representations variable for the entities at all <paramref name="selectionSets"/>.
    /// Entities that produce identical representations share a single representation entry.
    /// </summary>
    public RepresentationValue CreateRepresentationVariableValue(
        ReadOnlySpan<SelectionPath> selectionSets,
        IReadOnlyList<ObjectFieldNode> requestVariables,
        ReadOnlySpan<OperationRequirement> requiredData,
        ImmutableArray<RepresentationShapeNode> requiredShape,
        string entityTypeName,
        string representationsVariableName)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(requestVariables);

        if (requiredData.Length == 0)
        {
            return RepresentationValue.Empty;
        }

        lock (_lock)
        {
            var combinedCount = CollectCombinedElementsUnsafe(selectionSets, ref _collectTargetCombined);

            if (combinedCount == 0)
            {
                return RepresentationValue.Empty;
            }

            return BuildRepresentationValueUnsafe(
                _collectTargetCombined.AsSpan(0, combinedCount),
                requestVariables,
                requiredShape,
                entityTypeName,
                representationsVariableName,
                contextValues: []);
        }
    }

    /// <summary>
    /// Creates the representations variable of an entity lookup and fills the targets whose entity
    /// the result already holds at the paths of <paramref name="candidates"/>.
    /// </summary>
    /// <returns>
    /// The representations of the entities that still have to be fetched.
    /// </returns>
    internal RepresentationValue CreateRepresentationVariableValue(
        ReadOnlySpan<SelectionPath> selectionSets,
        IReadOnlyList<ObjectFieldNode> requestVariables,
        ReadOnlySpan<OperationRequirement> requiredData,
        ImmutableArray<RepresentationShapeNode> requiredShape,
        string entityTypeName,
        string representationsVariableName,
        EntityReuseCandidateList candidates,
        out int reusedCount)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(requestVariables);
        ArgumentNullException.ThrowIfNull(candidates);

        reusedCount = 0;

        if (requiredData.Length == 0)
        {
            return RepresentationValue.Empty;
        }

        lock (_lock)
        {
            var targetCount = CollectCombinedCursorsUnsafe(selectionSets, ref _reuseTargetCursors);

            if (targetCount == 0)
            {
                return RepresentationValue.Empty;
            }

            // Entities are only reused while the result has no errors.
            var candidateCount = _errors is { Count: > 0 } || _pocketedErrors is { Count: > 0 }
                ? 0
                : CollectCombinedCursorsUnsafe(candidates.Paths, ref _reuseProducerCursors);

            if (requestVariables.Count == 0
                && TryReuseAllEntitiesUnsafe(
                    _reuseTargetCursors.AsSpan(0, targetCount),
                    _reuseProducerCursors.AsSpan(0, candidateCount),
                    requiredData,
                    candidates,
                    out reusedCount))
            {
                return RepresentationValue.Empty;
            }

            var targets = CreateElementsUnsafe(
                _reuseTargetCursors.AsSpan(0, targetCount),
                ref _collectTargetCombined);
            var producers = CreateElementsUnsafe(
                _reuseProducerCursors.AsSpan(0, candidateCount),
                ref _collectProducerCombined);
            var producerCount = FilterEntityReuseProducersUnsafe(producers, candidates);

            return BuildRepresentationValueUnsafe(
                targets,
                requestVariables,
                requiredShape,
                entityTypeName,
                representationsVariableName,
                contextValues: [],
                producers[..producerCount],
                candidates.ResponseNames,
                out reusedCount);
        }
    }

    internal RepresentationValue CreateRepresentationVariableValueFromSnapshot(
        ImmutableArray<VariableValues> importedEntries,
        HashSet<string> importedKeys,
        IReadOnlyList<ObjectFieldNode> requestVariables,
        ReadOnlySpan<OperationRequirement> requiredData,
        ImmutableArray<RepresentationShapeNode> requiredShape,
        string entityTypeName,
        string representationsVariableName)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(importedKeys);
        ArgumentNullException.ThrowIfNull(requestVariables);

        if (importedEntries.IsDefaultOrEmpty || requiredData.Length == 0)
        {
            return RepresentationValue.Empty;
        }

        foreach (var requirement in requiredData)
        {
            if (!importedKeys.Contains(requirement.Key))
            {
                throw ThrowHelper.DeferredRequirementNotImported();
            }
        }

        lock (_lock)
        {
            return BuildRepresentationValueFromSnapshotUnsafe(
                importedEntries.AsSpan(),
                requestVariables,
                requiredData,
                requiredShape,
                entityTypeName,
                representationsVariableName,
                contextValues: []);
        }
    }

    private RepresentationValue BuildRepresentationValueFromSnapshotUnsafe(
        ReadOnlySpan<VariableValues> importedEntries,
        IReadOnlyList<ObjectFieldNode> requestVariables,
        ReadOnlySpan<OperationRequirement> requiredData,
        ImmutableArray<RepresentationShapeNode> requiredShape,
        string entityTypeName,
        string representationsVariableName,
        ReadOnlySpan<ContextVariableValue> contextValues)
    {
        Span<(long Start, long Length)> requirementSlices = requiredData.Length <= 32
            ? stackalloc (long, long)[requiredData.Length]
            : new (long, long)[requiredData.Length];
        using var representationWriter = new ChunkedArrayWriter();
        var dedupTable = _variableDedupTable;
        var representationJsonWriter = GetRepresentationJsonWriterUnsafe(representationWriter);
        var resultPaths = s_entityResultPathPool.Rent(importedEntries.Length);
        var additionalPaths = new AdditionalPathAccumulator(importedEntries.Length);
        var completed = false;
        var variableStartPosition =
            StartRepresentationVariableValueUnsafe(representationsVariableName);
        var nextIndex = 0;

        dedupTable.Initialize(importedEntries.Length);

        try
        {
            foreach (var importedEntry in importedEntries)
            {
                if (importedEntry.IsEmpty)
                {
                    continue;
                }

                var writeResult = TryWriteRepresentationUnsafe(
                    importedEntry.Values,
                    requiredData,
                    requiredShape,
                    entityTypeName,
                    requirementSlices,
                    representationWriter,
                    representationJsonWriter,
                    dedupTable,
                    nextIndex,
                    out var index);

                switch (writeResult)
                {
                    case RepresentationWriteResult.Skipped:
                        break;

                    case RepresentationWriteResult.Duplicate:
                        additionalPaths.Add(index, importedEntry.Path);
                        additionalPaths.AddRange(index, importedEntry.AdditionalPaths.AsSpan());
                        break;

                    case RepresentationWriteResult.Written:
                        resultPaths[nextIndex] = new EntityResultPath(importedEntry.Path, default);
                        additionalPaths.AddRange(nextIndex, importedEntry.AdditionalPaths.AsSpan());
                        nextIndex++;
                        break;
                }
            }

            var value = CompleteRepresentationVariableValueUnsafe(
                variableStartPosition,
                requestVariables,
                contextValues,
                resultPaths,
                ref additionalPaths,
                nextIndex);
            completed = true;
            resultPaths = null;
            return value;
        }
        finally
        {
            if (!completed)
            {
                _variableWriter.ResetTo(variableStartPosition);
                additionalPaths.Dispose();

                if (resultPaths is not null)
                {
                    s_entityResultPathPool.Return(resultPaths, clearArray: true);
                }
            }
        }
    }

    private RepresentationValue BuildRepresentationValueUnsafe(
        ReadOnlySpan<CompositeResultElement> elements,
        IReadOnlyList<ObjectFieldNode> requestVariables,
        ImmutableArray<RepresentationShapeNode> requiredShape,
        string entityTypeName,
        string representationsVariableName,
        ReadOnlySpan<ContextVariableValue> contextValues)
        => BuildRepresentationValueUnsafe(
            elements,
            requestVariables,
            requiredShape,
            entityTypeName,
            representationsVariableName,
            contextValues,
            producers: [],
            reusedResponseNames: [],
            out _);

    // An element whose representation equals the representation of a producer takes the reused
    // fields from that producer and is not written.
    private RepresentationValue BuildRepresentationValueUnsafe(
        ReadOnlySpan<CompositeResultElement> elements,
        IReadOnlyList<ObjectFieldNode> requestVariables,
        ImmutableArray<RepresentationShapeNode> requiredShape,
        string entityTypeName,
        string representationsVariableName,
        ReadOnlySpan<ContextVariableValue> contextValues,
        ReadOnlySpan<CompositeResultElement> producers,
        ReadOnlySpan<string> reusedResponseNames,
        out int reusedCount)
    {
        using var representationWriter = new ChunkedArrayWriter();
        var dedupTable = _variableDedupTable;
        var producerTable = producers.IsEmpty ? null : _producerDedupTable ??= new VariableDedupTable();
        var representationJsonWriter = GetRepresentationJsonWriterUnsafe(representationWriter);
        var resultPaths = s_entityResultPathPool.Rent(elements.Length);
        var additionalPaths = new AdditionalPathAccumulator(elements.Length);
        var completed = false;
        var variableStartPosition =
            StartRepresentationVariableValueUnsafe(representationsVariableName);
        var nextIndex = 0;
        var hasLeafShape = IsLeafShape(requiredShape);
        TargetCursorPathSource? targetPathSource = null;
        var rowShape = new RowShape(
            stackalloc byte[MaxRowShapePrefixLength],
            stackalloc int[MaxRowShapeLength]);

        reusedCount = 0;
        dedupTable.Initialize(elements.Length);

        if (hasLeafShape)
        {
            ResetLeafKeysUnsafe(elements.Length);
            rowShape.Initialize(requiredShape, entityTypeName);
        }

        try
        {
            if (producerTable is not null)
            {
                BufferProducerRepresentationsUnsafe(
                    producers,
                    requiredShape,
                    entityTypeName,
                    representationWriter,
                    representationJsonWriter,
                    producerTable);
            }

            foreach (var result in elements)
            {
                var leafKey = hasLeafShape ? StartLeafKeyUnsafe() : default;
                var startCursor = default(CompositeResultDocument.Cursor);
                var hasRows = rowShape.IsSupported
                    && TryGetShapeRowsUnsafe(ref rowShape, result, requiredShape, out startCursor);
                int startPosition;

                if (hasLeafShape
                    && (hasRows
                        ? TryAppendRowLeafKeyUnsafe(ref leafKey, startCursor, rowShape.RowOffsets)
                        : TryAppendShapeLeafKeyUnsafe(ref leafKey, result, requiredShape))
                    && TryGetLeafKeyDuplicateUnsafe(ref leafKey, out var duplicateIndex))
                {
                    additionalPaths.Add(duplicateIndex, result);
                    continue;
                }

                // An entity whose leaf key was built from its rows is written from the raw bytes of
                // its values.
                if (hasRows && leafKey.IsValid)
                {
                    startPosition = BufferRowRepresentationUnsafe(
                        ref rowShape,
                        startCursor,
                        requiredShape,
                        leafKey.Length,
                        representationWriter);
                }
                else if (!TryBufferRepresentationUnsafe(
                    result,
                    requiredShape,
                    entityTypeName,
                    representationWriter,
                    representationJsonWriter,
                    out startPosition))
                {
                    continue;
                }

                if (producerTable is not null
                    && TryReuseEntityUnsafe(
                        result,
                        producers,
                        reusedResponseNames,
                        representationWriter,
                        startPosition,
                        producerTable))
                {
                    reusedCount++;
                    continue;
                }

                var writeResult = TryAppendRepresentationUnsafe(
                    representationWriter,
                    startPosition,
                    dedupTable,
                    nextIndex,
                    out var index);

                switch (writeResult)
                {
                    case RepresentationWriteResult.Duplicate:
                        AddLeafKeyUnsafe(ref leafKey, index);
                        additionalPaths.Add(index, result);
                        break;

                    case RepresentationWriteResult.Written:
                        AddLeafKeyUnsafe(ref leafKey, index);
                        resultPaths[nextIndex] = new EntityResultPath(default, default)
                        {
                            PathSource = targetPathSource ??= GetTargetPathSourceUnsafe(),
                            PathCursor = result.Cursor.Value
                        };
                        nextIndex++;
                        break;
                }
            }

            var value = CompleteRepresentationVariableValueUnsafe(
                variableStartPosition,
                requestVariables,
                contextValues,
                resultPaths,
                ref additionalPaths,
                nextIndex);
            completed = true;
            resultPaths = null;
            return value;
        }
        finally
        {
            if (!completed)
            {
                _variableWriter.ResetTo(variableStartPosition);
                additionalPaths.Dispose();

                if (resultPaths is not null)
                {
                    s_entityResultPathPool.Return(resultPaths, clearArray: true);
                }
            }
        }
    }

    // The writer that buffers one representation at a time. It is bound to the buffer of the
    // current build and must not be used after that buffer is disposed.
    private JsonWriter GetRepresentationJsonWriterUnsafe(ChunkedArrayWriter representationWriter)
    {
        if (_representationJsonWriter is { } writer)
        {
            writer.Reset(representationWriter);
            return writer;
        }

        return _representationJsonWriter = new JsonWriter(
            representationWriter,
            new JsonWriterOptions { Indented = false });
    }

    /// <summary>
    /// Returns <c>true</c> when every node of the shape is a leaf field without type conditions.
    /// </summary>
    private static bool IsLeafShape(ImmutableArray<RepresentationShapeNode> shape)
    {
        foreach (var node in shape)
        {
            if (node.ParentTypeCondition is not null
                || node.TypeCondition is not null
                || !node.Nodes.IsDefault
                || !node.EntityConditions.IsDefault
                || !node.Reads.IsEmpty)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryAppendShapeLeafKeyUnsafe(
        ref LeafKey key,
        CompositeResultElement element,
        ImmutableArray<RepresentationShapeNode> shape)
    {
        foreach (var node in shape)
        {
            if (!element.TryGetProperty(node.ResponseNameUtf8, out var value))
            {
                DiscardLeafKeyUnsafe(ref key);
                return false;
            }

            if (!TryAppendLeafKeyUnsafe(ref key, value))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Resolves the entity to the first row of its object and makes the row offsets of
    /// <paramref name="rowShape"/> those of its selection set.
    /// </summary>
    /// <returns>
    /// <c>true</c> if the entity is an object whose selection set selects every shape node;
    /// otherwise, <c>false</c>.
    /// </returns>
    private bool TryGetShapeRowsUnsafe(
        ref RowShape rowShape,
        CompositeResultElement element,
        ImmutableArray<RepresentationShapeNode> shape,
        out CompositeResultDocument.Cursor startCursor)
    {
        if (!_result.TryGetSelectionSetObject(
            element.Cursor,
            out startCursor,
            out var selectionSetId,
            out var numberOfRows))
        {
            return false;
        }

        if (selectionSetId != rowShape.SelectionSetId)
        {
            var selectionSet = _operation.GetSelectionSetById(selectionSetId);
            var rowOffsets = rowShape.RowOffsets;
            var maxRowOffset = 0;

            for (var i = 0; i < shape.Length; i++)
            {
                if (!selectionSet.TryGetSelection(shape[i].ResponseNameUtf8, out var selection))
                {
                    maxRowOffset = -1;
                    break;
                }

                rowOffsets[i] = CompositeResultDocument.GetValueRowOffset(selectionSet, selection);
                maxRowOffset = Math.Max(maxRowOffset, rowOffsets[i]);
            }

            rowShape.SelectionSetId = selectionSetId;
            rowShape.MaxRowOffset = maxRowOffset;
        }

        return (uint)rowShape.MaxRowOffset < (uint)numberOfRows;
    }

    /// <summary>
    /// Appends the leaf values in the rows at <paramref name="rowOffsets"/> of the object that
    /// starts at <paramref name="startCursor"/> to the key. Discards the key and returns
    /// <c>false</c> when a value is not a non-null leaf.
    /// </summary>
    private bool TryAppendRowLeafKeyUnsafe(
        ref LeafKey key,
        CompositeResultDocument.Cursor startCursor,
        ReadOnlySpan<int> rowOffsets)
    {
        var result = _result;

        foreach (var rowOffset in rowOffsets)
        {
            if (!result.TryGetLeafValueKey(startCursor + rowOffset, out var kind, out var raw))
            {
                DiscardLeafKeyUnsafe(ref key);
                return false;
            }

            AppendLeafKeyUnsafe(ref key, kind, raw);
        }

        return true;
    }

    /// <summary>
    /// Buffers the representation of an entity whose shape values are the non-null leaf values
    /// in the rows of the object that starts at <paramref name="startCursor"/>, and returns
    /// the position of the representation. <paramref name="leafKeyLength"/> is the length of
    /// the leaf key of the entity.
    /// </summary>
    private int BufferRowRepresentationUnsafe(
        ref RowShape rowShape,
        CompositeResultDocument.Cursor startCursor,
        ImmutableArray<RepresentationShapeNode> shape,
        int leafKeyLength,
        ChunkedArrayWriter representationWriter)
    {
        var result = _result;
        var prefix = rowShape.Prefix;
        var rowOffsets = rowShape.RowOffsets;

        // The leaf key holds every value behind a marker of LeafKeyMarkerLength bytes.
        var length = prefix.Length
            + rowShape.PropertyPrefixesLength
            + leafKeyLength - (shape.Length * LeafKeyMarkerLength)
            + 1;
        var startPosition = representationWriter.Position;
        var span = representationWriter.GetSpan(length);

        prefix.CopyTo(span);
        var written = prefix.Length;

        for (var i = 0; i < shape.Length; i++)
        {
            var propertyPrefix = shape[i].PropertyPrefixUtf8;
            propertyPrefix.CopyTo(span[written..]);
            written += propertyPrefix.Length;

            var isLeaf = result.TryGetLeafValueKey(startCursor + rowOffsets[i], out _, out var raw);
            Debug.Assert(isLeaf);
            raw.CopyTo(span[written..]);
            written += raw.Length;
        }

        span[written++] = (byte)'}';
        Debug.Assert(written == length);
        representationWriter.Advance(written);
        return startPosition;
    }

    private void WriteRequestVariablePropertiesUnsafe(IReadOnlyList<ObjectFieldNode> requestVariables)
    {
        for (var i = 0; i < requestVariables.Count; i++)
        {
            var field = requestVariables[i];
            _jsonWriter.WritePropertyName(field.Name.Value);
            WriteValueNode(field.Value);
        }
    }

    private int StartRepresentationVariableValueUnsafe(string representationsVariableName)
    {
        _jsonWriter.Reset(GetVariableWriter());
        var startPosition = _variableWriter.Position;
        _jsonWriter.WriteStartObject();
        _jsonWriter.WritePropertyName(representationsVariableName);
        _jsonWriter.WriteStartArray();
        return startPosition;
    }

    private RepresentationValue CompleteRepresentationVariableValueUnsafe(
        int startPosition,
        IReadOnlyList<ObjectFieldNode> requestVariables,
        ReadOnlySpan<ContextVariableValue> contextValues,
        EntityResultPath[] resultPaths,
        ref AdditionalPathAccumulator additionalPaths,
        int count)
    {
        if (count == 0)
        {
            _variableWriter.ResetTo(startPosition);
            additionalPaths.Dispose();
            s_entityResultPathPool.Return(resultPaths, clearArray: true);
            return RepresentationValue.Empty;
        }

        _jsonWriter.WriteEndArray();
        WriteRequestVariablePropertiesUnsafe(requestVariables);
        WriteContextVariablePropertiesUnsafe(contextValues);
        _jsonWriter.WriteEndObject();

        additionalPaths.ApplyTo(resultPaths, count, this, _result);
        additionalPaths.Dispose();

        var length = _variableWriter.Position - startPosition;
        var value = JsonSegment.Create(_variableWriter.GetSequence(startPosition, length));
        var resultPathSpan = resultPaths.AsSpan(0, count);
        var resultPathArray = resultPathSpan.ToArray();

        resultPathSpan.Clear();
        s_entityResultPathPool.Return(resultPaths, clearArray: true);

        return new RepresentationValue(
            value,
            ImmutableCollectionsMarshal.AsImmutableArray(resultPathArray));
    }

    // Buffers the representation of every producer. A producer whose representation equals the
    // representation of an earlier producer is dropped.
    private void BufferProducerRepresentationsUnsafe(
        ReadOnlySpan<CompositeResultElement> producers,
        ImmutableArray<RepresentationShapeNode> requiredShape,
        string entityTypeName,
        ChunkedArrayWriter representationWriter,
        JsonWriter representationJsonWriter,
        VariableDedupTable producerTable)
    {
        producerTable.Initialize(producers.Length);

        for (var i = 0; i < producers.Length; i++)
        {
            if (TryBufferRepresentationUnsafe(
                producers[i],
                requiredShape,
                entityTypeName,
                representationWriter,
                representationJsonWriter,
                out var startPosition))
            {
                TryDeduplicateRepresentation(representationWriter, startPosition, producerTable, i, out _);
            }
        }
    }

    // Fills the target from the producer whose representation equals the representation buffered
    // at startPosition and drops the buffered representation.
    private static bool TryReuseEntityUnsafe(
        CompositeResultElement target,
        ReadOnlySpan<CompositeResultElement> producers,
        ReadOnlySpan<string> reusedResponseNames,
        ChunkedArrayWriter representationWriter,
        int startPosition,
        VariableDedupTable producerTable)
    {
        var length = representationWriter.Position - startPosition;
        var hash = representationWriter.GetHashCode(startPosition, length);

        if (!producerTable.TryGet(representationWriter, hash, startPosition, length, out var producerIndex)
            || !TryFillTargetUnsafe(target, producers[producerIndex], reusedResponseNames))
        {
            return false;
        }

        representationWriter.ResetTo(startPosition);
        return true;
    }

    private bool TryBufferRepresentationUnsafe(
        CompositeResultElement result,
        ImmutableArray<RepresentationShapeNode> requiredShape,
        string entityTypeName,
        ChunkedArrayWriter representationWriter,
        JsonWriter representationJsonWriter,
        out int startPosition)
    {
        startPosition = representationWriter.Position;
        representationJsonWriter.Reset(representationWriter);
        representationJsonWriter.WriteStartObject();
        representationJsonWriter.WritePropertyName(TypeNameFieldName);
        representationJsonWriter.WriteStringValue(entityTypeName);

        if (!TryWriteShapeLevel(result, result, requiredShape, default, representationJsonWriter))
        {
            representationWriter.ResetTo(startPosition);
            return false;
        }

        representationJsonWriter.WriteEndObject();
        return true;
    }

    private RepresentationWriteResult TryWriteRepresentationUnsafe(
        JsonSegment values,
        ReadOnlySpan<OperationRequirement> requiredData,
        ImmutableArray<RepresentationShapeNode> requiredShape,
        string entityTypeName,
        Span<(long Start, long Length)> requirementSlices,
        ChunkedArrayWriter representationWriter,
        JsonWriter representationJsonWriter,
        VariableDedupTable dedupTable,
        int nextIndex,
        out int index)
    {
        if (!TryBufferRepresentationFromSnapshotUnsafe(
            values,
            requiredData,
            requiredShape,
            entityTypeName,
            requirementSlices,
            representationWriter,
            representationJsonWriter,
            out var startPosition))
        {
            index = -1;
            return RepresentationWriteResult.Skipped;
        }

        return TryAppendRepresentationUnsafe(
            representationWriter,
            startPosition,
            dedupTable,
            nextIndex,
            out index);
    }

    private bool TryBufferRepresentationFromSnapshotUnsafe(
        JsonSegment values,
        ReadOnlySpan<OperationRequirement> requiredData,
        ImmutableArray<RepresentationShapeNode> requiredShape,
        string entityTypeName,
        Span<(long Start, long Length)> requirementSlices,
        ChunkedArrayWriter representationWriter,
        JsonWriter representationJsonWriter,
        out int startPosition)
    {
        if (values.IsEmpty)
        {
            startPosition = -1;
            return false;
        }

        startPosition = representationWriter.Position;
        representationJsonWriter.Reset(representationWriter);
        representationJsonWriter.WriteStartObject();
        representationJsonWriter.WritePropertyName(TypeNameFieldName);
        representationJsonWriter.WriteStringValue(entityTypeName);

        var sequence = values.AsSequence();

        if (!TryCollectRequirementSlices(sequence, requiredData, requirementSlices)
            || !TryWriteShapeLevelFromSnapshot(
                sequence,
                requirementSlices,
                requiredShape,
                representationJsonWriter))
        {
            representationWriter.ResetTo(startPosition);
            return false;
        }

        representationJsonWriter.WriteEndObject();
        return true;
    }

    private RepresentationWriteResult TryAppendRepresentationUnsafe(
        ChunkedArrayWriter representationWriter,
        int startPosition,
        VariableDedupTable dedupTable,
        int nextIndex,
        out int index)
    {
        var writeResult = TryDeduplicateRepresentation(
            representationWriter,
            startPosition,
            dedupTable,
            nextIndex,
            out index);

        if (writeResult is RepresentationWriteResult.Written)
        {
            var length = representationWriter.Position - startPosition;
            JsonSegment.Create(representationWriter.GetSequence(startPosition, length)).WriteTo(_jsonWriter);
        }

        return writeResult;
    }

    private static RepresentationWriteResult TryDeduplicateRepresentation(
        ChunkedArrayWriter representationWriter,
        int startPosition,
        VariableDedupTable dedupTable,
        int nextIndex,
        out int index)
    {
        var length = representationWriter.Position - startPosition;
        var hash = representationWriter.GetHashCode(startPosition, length);

        if (dedupTable.TryGet(representationWriter, hash, startPosition, length, out var existingIndex))
        {
            representationWriter.ResetTo(startPosition);
            index = existingIndex;
            return RepresentationWriteResult.Duplicate;
        }

        dedupTable.Add(hash, nextIndex, startPosition, length);
        index = nextIndex;
        return RepresentationWriteResult.Written;
    }

    private bool TryWriteShapeLevel(
        CompositeResultElement entity,
        CompositeResultElement element,
        ImmutableArray<RepresentationShapeNode> level,
        ReadOnlySpan<int> active,
        JsonWriter writer)
    {
        for (var i = 0; i < level.Length; i++)
        {
            var node = level[i];
            if (!node.Reads.IsEmpty)
            {
                if (!TryWriteConditionalNode(entity, element, node, active, writer))
                {
                    return false;
                }

                continue;
            }

            if (!node.EntityConditions.IsDefault)
            {
                var satisfied = SatisfiesEntityConditions(element, node.EntityConditions);

                if (satisfied is null)
                {
                    continue;
                }

                if (satisfied is false)
                {
                    return false;
                }
            }
            else if (node.ParentTypeCondition is not null
                && !SatisfiesTypeCondition(element, node.ParentTypeCondition))
            {
                return false;
            }

            if (!element.TryGetProperty(node.ResponseNameUtf8, out var value))
            {
                return false;
            }

            var valueKind = value.RequirementValueKind;

            if (valueKind is JsonValueKind.Undefined)
            {
                return false;
            }

            if (node.TypeCondition is not null
                && valueKind is not JsonValueKind.Null
                && (valueKind is not JsonValueKind.Object
                    || !SatisfiesTypeCondition(value, node.TypeCondition)))
            {
                return false;
            }

            writer.WritePropertyName(node.NameUtf8);

            if (valueKind is JsonValueKind.Null)
            {
                if (node.SkipOnNull)
                {
                    return false;
                }

                if (node.Nodes.IsDefault || node.IsList)
                {
                    writer.WriteNullValue();
                    continue;
                }

                if (!TryWriteNullLeafStructure(node.Nodes, default, writer))
                {
                    return false;
                }

                continue;
            }

            if (node.Nodes.IsDefault)
            {
                if (valueKind is JsonValueKind.Array)
                {
                    if (!TryWriteLeafArray(value, node.ElementInputType, writer))
                    {
                        return false;
                    }
                }
                else
                {
                    WriteLeafValue(value, valueKind, writer);
                }

                continue;
            }

            if (valueKind is JsonValueKind.Object
                ? !TryWriteShapeObject(entity, value, node, default, false, writer)
                : valueKind is not JsonValueKind.Array
                    || !TryWriteShapeElementArray(entity, value, node, node.ElementInputType, default, writer))
            {
                return false;
            }
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryWriteConditionalNode(
        CompositeResultElement entity,
        CompositeResultElement element,
        RepresentationShapeNode node,
        ReadOnlySpan<int> active,
        JsonWriter writer)
    {
        var length = node.Reads.Length;
        int[]? rented = null;
        var selected = length <= 128
            ? stackalloc int[length] : (rented = ArrayPool<int>.Shared.Rent(length)).AsSpan();
        try
        {
            if (!TrySelectReads(entity, element, node, active, selected,
                out var value, out var kind, out var count, out var skipOnNull, out var writeEnvelope))
            {
                return false;
            }

            if (count == 0 && !writeEnvelope)
            {
                return true;
            }

            writer.WritePropertyName(node.NameUtf8);
            if (kind is JsonValueKind.Null)
            {
                if (skipOnNull || (!node.Nodes.IsDefault && !node.IsList))
                {
                    return !skipOnNull
                        && TryWriteNullLeafStructure(count == 0 ? [] : node.Nodes, selected[..count], writer);
                }

                writer.WriteNullValue();
            }
            else if (!node.Nodes.IsDefault || kind is JsonValueKind.Array)
            {
                return kind switch
                {
                    JsonValueKind.Array when node.Nodes.IsDefault =>
                        TryWriteLeafArray(value, node.ElementInputType, writer),
                    JsonValueKind.Array => TryWriteShapeElementArray(
                        entity, value, node, node.ElementInputType, selected[..count], writer),
                    JsonValueKind.Object =>
                        TryWriteShapeObject(entity, value, node, selected[..count], writeEnvelope, writer),
                    _ => false
                };
            }
            else
            {
                WriteLeafValue(value, kind, writer);
            }

            return true;
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<int>.Shared.Return(rented);
            }
        }
    }

    private bool TrySelectReads(
        CompositeResultElement entity,
        CompositeResultElement element,
        RepresentationShapeNode node,
        ReadOnlySpan<int> active,
        Span<int> selected,
        out CompositeResultElement value,
        out JsonValueKind valueKind,
        out int count,
        out bool skipOnNull,
        out bool writeEnvelope)
    {
        count = 0;
        skipOnNull = false;
        writeEnvelope = false;
        value = default;
        valueKind = JsonValueKind.Undefined;
        foreach (var read in node.Reads)
        {
            if ((!active.IsEmpty && !active.Contains(read.PathId))
                || (read.EntityType is not null && !SatisfiesTypeCondition(entity, read.EntityType))
                || (read.ParentType is not null && !SatisfiesTypeCondition(element, read.ParentType)))
            {
                continue;
            }

            if (valueKind is JsonValueKind.Undefined)
            {
                if (!element.TryGetProperty(node.ResponseNameUtf8, out value)
                    || (valueKind = value.RequirementValueKind) is JsonValueKind.Undefined)
                {
                    return false;
                }
            }

            if (valueKind is JsonValueKind.Null && node.RequiresTypeName)
            {
                if (read.ValueType is not null)
                {
                    if (count == 0)
                    {
                        writeEnvelope = true;
                        skipOnNull |= read.SkipOnNull;
                    }

                    continue;
                }

                if (writeEnvelope)
                {
                    writeEnvelope = false;
                    skipOnNull = false;
                }
            }

            writeEnvelope |= read.ValueType is not null && node.RequiresTypeName
                && valueKind is JsonValueKind.Object;

            if (read.ValueType is not null && valueKind is not JsonValueKind.Null
                && (valueKind is not JsonValueKind.Object || !SatisfiesTypeCondition(value, read.ValueType)))
            {
                continue;
            }

            selected[count++] = read.PathId;
            skipOnNull |= read.SkipOnNull;
        }

        return true;
    }

    private bool TryWriteShapeObject(
        CompositeResultElement entity,
        CompositeResultElement value,
        RepresentationShapeNode node,
        ReadOnlySpan<int> active,
        bool writeEnvelope,
        JsonWriter writer)
    {
        writer.WriteStartObject();
        IOutputTypeDefinition? runtimeType = null;
        if (node.RequiresTypeName || !node.Branches.IsEmpty)
        {
            if (!TryResolveRuntimeType(value, out var runtimeTypeName, out runtimeType))
            {
                return false;
            }

            writer.WritePropertyName(TypeNameFieldName);
            writer.WriteStringValue(runtimeTypeName);
        }

        if ((!writeEnvelope || !active.IsEmpty || !node.Branches.IsEmpty)
            && !TryWriteShapeLevel(entity, value, node.Nodes, active, writer))
        {
            return false;
        }

        var branches = node.Branches;

        for (var i = 0; i < branches.Length; i++)
        {
            var branch = branches[i];
            var branchType = _schema.Types.GetType<IOutputTypeDefinition>(branch.TypeCondition);

            if (branchType.IsAssignableFrom(runtimeType!)
                && !TryWriteShapeLevel(entity, value, branch.Nodes, active, writer))
            {
                return false;
            }
        }

        writer.WriteEndObject();
        return true;
    }

    private bool TryWriteShapeElementArray(
        CompositeResultElement entity,
        CompositeResultElement array,
        RepresentationShapeNode node,
        ITypeNode? elementType,
        ReadOnlySpan<int> active,
        JsonWriter writer)
    {
        writer.WriteStartArray();

        foreach (var item in array.EnumerateArray())
        {
            var itemKind = item.ValueKind;

            if (itemKind is JsonValueKind.Null)
            {
                if (IsNonNullPosition(elementType))
                {
                    return false;
                }

                writer.WriteNullValue();
                continue;
            }

            if (itemKind is JsonValueKind.Array)
            {
                if (!TryWriteShapeElementArray(entity, item, node, GetElementType(elementType), active, writer))
                {
                    return false;
                }

                continue;
            }

            if (itemKind is not JsonValueKind.Object)
            {
                return false;
            }

            writer.WriteStartObject();

            if (!TryWriteShapeLevel(entity, item, node.Nodes, active, writer))
            {
                return false;
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        return true;
    }

    private static bool TryWriteNullLeafStructure(
        ImmutableArray<RepresentationShapeNode> level,
        ReadOnlySpan<int> active,
        JsonWriter writer)
    {
        writer.WriteStartObject();

        for (var i = 0; i < level.Length; i++)
        {
            var node = level[i];

            if (!active.IsEmpty && !node.Reads.IsEmpty)
            {
                var applies = false;
                foreach (var read in node.Reads)
                {
                    if (!active.Contains(read.PathId))
                    {
                        continue;
                    }

                    if (read.SkipOnNull)
                    {
                        return false;
                    }

                    applies = true;
                }

                if (!applies)
                {
                    continue;
                }
            }
            else if (node.SkipOnNull)
            {
                return false;
            }

            writer.WritePropertyName(node.NameUtf8);

            if (node.Nodes.IsDefault || node.IsList)
            {
                writer.WriteNullValue();
            }
            else if (!(node.RequiresTypeName && !node.Reads.IsEmpty
                ? TryWriteTypedNullLeafStructure(node, active, writer)
                : TryWriteNullLeafStructure(node.Nodes, active, writer)))
            {
                return false;
            }
        }

        writer.WriteEndObject();
        return true;
    }

    private static bool TryWriteTypedNullLeafStructure(
        RepresentationShapeNode node, ReadOnlySpan<int> active, JsonWriter writer)
    {
        var length = node.Reads.Length;
        int[]? rented = null;
        var selected = length <= 128
            ? stackalloc int[length] : (rented = ArrayPool<int>.Shared.Rent(length)).AsSpan();
        try
        {
            var count = 0;
            foreach (var read in node.Reads)
            {
                if (read.ValueType is null && (active.IsEmpty || active.Contains(read.PathId)))
                {
                    selected[count++] = read.PathId;
                }
            }

            return TryWriteNullLeafStructure(count == 0 ? [] : node.Nodes, selected[..count], writer);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<int>.Shared.Return(rented);
            }
        }
    }

    private static bool TryWriteLeafArray(
        CompositeResultElement array,
        ITypeNode? elementType,
        JsonWriter writer)
    {
        writer.WriteStartArray();

        foreach (var item in array.EnumerateArray())
        {
            var itemKind = item.ValueKind;

            if (itemKind is JsonValueKind.Null)
            {
                if (IsNonNullPosition(elementType))
                {
                    return false;
                }

                writer.WriteNullValue();
            }
            else if (itemKind is JsonValueKind.Array)
            {
                if (!TryWriteLeafArray(item, GetElementType(elementType), writer))
                {
                    return false;
                }
            }
            else
            {
                WriteLeafValue(item, itemKind, writer);
            }
        }

        writer.WriteEndArray();
        return true;
    }

    private static void WriteLeafValue(
        CompositeResultElement value,
        JsonValueKind valueKind,
        JsonWriter writer)
    {
        // A custom scalar can have a JSON object as its runtime value, which
        // only the backing document can serialize.
        if (valueKind is JsonValueKind.Object)
        {
            value.WriteTo(writer);
            return;
        }

        writer.WriteRawValue(value.GetRawValue(includeQuotes: true));
    }

    private static bool IsNonNullPosition(ITypeNode? type)
        => type?.Kind is SyntaxKind.NonNullType;

    private static ITypeNode? GetElementType(ITypeNode? type)
        => type?.IsListType() == true ? type.ElementType() : null;

    // Returns null when no condition applies to the element, true when an applying condition
    // can read the value, and false when none of them can.
    private bool? SatisfiesEntityConditions(
        CompositeResultElement element,
        ImmutableArray<RepresentationEntityCondition> conditions)
    {
        bool? satisfied = null;

        foreach (var condition in conditions)
        {
            if (condition.PathTypeCondition is not null
                && !SatisfiesTypeCondition(element, condition.PathTypeCondition))
            {
                continue;
            }

            if (condition.MapTypeCondition is null
                || SatisfiesTypeCondition(element, condition.MapTypeCondition))
            {
                return true;
            }

            satisfied = false;
        }

        return satisfied;
    }

    private bool SatisfiesTypeCondition(CompositeResultElement element, string typeName)
    {
        var type = _schema.Types.GetType<IOutputTypeDefinition>(typeName);
        return type.IsAssignableFrom(element.AssertSelectionSet().Type);
    }

    private bool TryResolveRuntimeType(
        CompositeResultElement element,
        out string runtimeTypeName,
        out IOutputTypeDefinition runtimeType)
    {
        runtimeTypeName = null!;
        runtimeType = null!;

        if (!element.TryGetProperty(TypeNameFieldNameUtf8, out var typeNameElement)
            || typeNameElement.ValueKind is not JsonValueKind.String)
        {
            return false;
        }

        if (element.SelectionSet?.Type is IObjectTypeDefinition objectType
            && typeNameElement.ValueEquals(objectType.Name))
        {
            runtimeTypeName = objectType.Name;
            runtimeType = objectType;
            return true;
        }

        if (typeNameElement.GetString() is not { } typeName)
        {
            return false;
        }

        runtimeTypeName = typeName;
        runtimeType = _schema.Types.GetType<IOutputTypeDefinition>(typeName);
        return true;
    }

    private static bool TryCollectRequirementSlices(
        ReadOnlySequence<byte> values,
        ReadOnlySpan<OperationRequirement> requiredData,
        Span<(long Start, long Length)> slices)
    {
        slices.Fill((-1, 0));

        var reader = new Utf8JsonReader(values);

        if (!reader.Read() || reader.TokenType is not JsonTokenType.StartObject)
        {
            return false;
        }

        while (reader.Read())
        {
            if (reader.TokenType is JsonTokenType.EndObject)
            {
                return true;
            }

            if (reader.TokenType is not JsonTokenType.PropertyName)
            {
                return false;
            }

            var index = -1;

            for (var i = 0; i < requiredData.Length; i++)
            {
                if (reader.ValueTextEquals(requiredData[i].Key))
                {
                    index = i;
                    break;
                }
            }

            if (!reader.Read())
            {
                return false;
            }

            var start = reader.TokenStartIndex;
            reader.Skip();
            var length = reader.BytesConsumed - start;

            if (index >= 0)
            {
                slices[index] = (start, length);
            }
        }

        return false;
    }

    private bool TryWriteShapeLevelFromSnapshot(
        ReadOnlySequence<byte> values,
        ReadOnlySpan<(long Start, long Length)> slices,
        ImmutableArray<RepresentationShapeNode> level,
        JsonWriter writer)
    {
        for (var i = 0; i < level.Length; i++)
        {
            var node = level[i];

            if (!node.Nodes.IsDefault && !node.IsList)
            {
                writer.WritePropertyName(node.NameUtf8);
                writer.WriteStartObject();

                if (!node.Branches.IsEmpty)
                {
                    if (!TryWriteBranchedCompositeFromSnapshot(values, slices, node, writer))
                    {
                        return false;
                    }
                }
                else
                {
                    if (node.RequiresTypeName)
                    {
                        if (!TryResolveRuntimeTypeFromSnapshot(
                            values,
                            slices,
                            node.Nodes,
                            out var runtimeTypeName,
                            out _))
                        {
                            return false;
                        }

                        writer.WritePropertyName(TypeNameFieldName);
                        writer.WriteStringValue(runtimeTypeName);
                    }

                    if (!TryWriteShapeLevelFromSnapshot(values, slices, node.Nodes, writer))
                    {
                        return false;
                    }
                }

                writer.WriteEndObject();
                continue;
            }

            if (!node.ListSources.IsEmpty)
            {
                if (!TryWriteListFromSources(values, slices, node, writer))
                {
                    return false;
                }

                continue;
            }

            var (start, length) = slices[node.RequirementIndex];

            if (start < 0)
            {
                return false;
            }

            if (!TryWriteNodeValueFromScope(values.Slice(start, length), node, writer))
            {
                return false;
            }
        }

        return true;
    }

    // Writes a list that several requirements read: element i is written from element i of
    // every requirement's list, and lists of unequal shape leave the entity out.
    private bool TryWriteListFromSources(
        ReadOnlySequence<byte> values,
        ReadOnlySpan<(long Start, long Length)> slices,
        RepresentationShapeNode node,
        JsonWriter writer)
    {
        var sources = node.ListSources;
        var lists = sources.Length <= 8
            ? stackalloc (long Start, long Length)[sources.Length]
            : new (long Start, long Length)[sources.Length];
        var nullLists = 0;

        for (var i = 0; i < sources.Length; i++)
        {
            var (requirementIndex, lhsPath) = sources[i];
            var (start, length) = slices[requirementIndex];

            if (start < 0)
            {
                return false;
            }

            var list = values.Slice(start, length);

            for (var j = 0; j < lhsPath.Length; j++)
            {
                if (!TryResolveProperty(list, lhsPath[j], out list))
                {
                    return false;
                }
            }

            lists[i] = (values.Slice(values.Start, list.Start).Length, list.Length);

            var reader = new Utf8JsonReader(list);

            if (!reader.Read())
            {
                return false;
            }

            if (reader.TokenType is JsonTokenType.Null)
            {
                nullLists++;
            }
            else if (reader.TokenType is not JsonTokenType.StartArray)
            {
                return false;
            }
        }

        writer.WritePropertyName(node.NameUtf8);

        if (nullLists > 0)
        {
            if (nullLists < sources.Length)
            {
                return false;
            }

            writer.WriteNullValue();
            return true;
        }

        var count = CountListElements(values.Slice(lists[0].Start, lists[0].Length));
        var total = count * sources.Length;
        (long Start, long Length)[]? rented = null;
        var elements = total <= 64
            ? stackalloc (long Start, long Length)[total]
            : (rented = ArrayPool<(long Start, long Length)>.Shared.Rent(total)).AsSpan(0, total);

        try
        {
            for (var i = 0; i < sources.Length; i++)
            {
                if (!TryCollectListElements(values, lists[i], elements.Slice(i * count, count)))
                {
                    return false;
                }
            }

            var elementSlices = slices.Length <= 32
                ? stackalloc (long Start, long Length)[slices.Length]
                : new (long Start, long Length)[slices.Length];

            writer.WriteStartArray();

            for (var i = 0; i < count; i++)
            {
                var isNull = elements[i].Start < 0;
                elementSlices.Fill((-1, 0));

                for (var j = 0; j < sources.Length; j++)
                {
                    var element = elements[j * count + i];

                    if ((element.Start < 0) != isNull)
                    {
                        return false;
                    }

                    elementSlices[sources[j].RequirementIndex] = element;
                }

                if (isNull)
                {
                    writer.WriteNullValue();
                    continue;
                }

                writer.WriteStartObject();

                if (!TryWriteShapeLevelFromSnapshot(values, elementSlices, node.Nodes, writer))
                {
                    return false;
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            return true;
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<(long Start, long Length)>.Shared.Return(rented);
            }
        }
    }

    private static int CountListElements(ReadOnlySequence<byte> list)
    {
        var reader = new Utf8JsonReader(list);
        var count = 0;

        if (!reader.Read())
        {
            return 0;
        }

        while (reader.Read() && reader.TokenType is not JsonTokenType.EndArray)
        {
            reader.Skip();
            count++;
        }

        return count;
    }

    // Collects the element slices of a list as offsets into the values; a null element gets a
    // negative start. Returns false when the list does not have exactly the expected length or
    // holds an element that is neither an object nor null.
    private static bool TryCollectListElements(
        ReadOnlySequence<byte> values,
        (long Start, long Length) list,
        Span<(long Start, long Length)> elements)
    {
        var reader = new Utf8JsonReader(values.Slice(list.Start, list.Length));
        var count = 0;

        if (!reader.Read())
        {
            return false;
        }

        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.EndArray:
                    return count == elements.Length;

                case JsonTokenType.Null when count < elements.Length:
                    elements[count++] = (-1, 0);
                    continue;

                case JsonTokenType.StartObject when count < elements.Length:
                    var start = reader.TokenStartIndex;
                    reader.Skip();
                    elements[count++] = (list.Start + start, reader.BytesConsumed - start);
                    continue;

                default:
                    return false;
            }
        }

        return false;
    }

    private bool TryWriteBranchedCompositeFromSnapshot(
        ReadOnlySequence<byte> values,
        ReadOnlySpan<(long Start, long Length)> slices,
        RepresentationShapeNode node,
        JsonWriter writer)
    {
        if (!TryResolveRuntimeTypeFromSnapshot(
            values,
            slices,
            node,
            out var runtimeTypeName,
            out var runtimeType))
        {
            return false;
        }

        writer.WritePropertyName(TypeNameFieldName);
        writer.WriteStringValue(runtimeTypeName);

        if (!TryWriteShapeLevelFromSnapshot(values, slices, node.Nodes, writer))
        {
            return false;
        }

        var branches = node.Branches;

        for (var i = 0; i < branches.Length; i++)
        {
            var branch = branches[i];
            var branchType = _schema.Types.GetType<IOutputTypeDefinition>(branch.TypeCondition);

            if (branchType.IsAssignableFrom(runtimeType)
                && !TryWriteShapeLevelFromSnapshot(values, slices, branch.Nodes, writer))
            {
                return false;
            }
        }

        return true;
    }

    private bool TryWriteNodesFromScope(
        ReadOnlySequence<byte> scope,
        ImmutableArray<RepresentationShapeNode> nodes,
        JsonWriter writer)
    {
        for (var i = 0; i < nodes.Length; i++)
        {
            var node = nodes[i];

            if (!node.Nodes.IsDefault && !node.IsList)
            {
                writer.WritePropertyName(node.NameUtf8);
                writer.WriteStartObject();

                if (!node.Branches.IsEmpty)
                {
                    if (!TryWriteBranchedCompositeFromScope(scope, node, writer))
                    {
                        return false;
                    }
                }
                else
                {
                    if (node.RequiresTypeName)
                    {
                        if (!TryResolveRuntimeTypeFromSnapshotScope(
                            scope,
                            out var runtimeTypeName,
                            out _))
                        {
                            return false;
                        }

                        writer.WritePropertyName(TypeNameFieldName);
                        writer.WriteStringValue(runtimeTypeName);
                    }

                    if (!TryWriteNodesFromScope(scope, node.Nodes, writer))
                    {
                        return false;
                    }
                }

                writer.WriteEndObject();
                continue;
            }

            if (!TryWriteNodeValueFromScope(scope, node, writer))
            {
                return false;
            }
        }

        return true;
    }

    private bool TryWriteBranchedCompositeFromScope(
        ReadOnlySequence<byte> scope,
        RepresentationShapeNode node,
        JsonWriter writer)
    {
        if (!TryResolveRuntimeTypeFromSnapshotScope(
            scope,
            out var runtimeTypeName,
            out var runtimeType))
        {
            return false;
        }

        writer.WritePropertyName(TypeNameFieldName);
        writer.WriteStringValue(runtimeTypeName);

        if (!TryWriteNodesFromScope(scope, node.Nodes, writer))
        {
            return false;
        }

        var branches = node.Branches;

        for (var i = 0; i < branches.Length; i++)
        {
            var branch = branches[i];
            var branchType = _schema.Types.GetType<IOutputTypeDefinition>(branch.TypeCondition);

            if (branchType.IsAssignableFrom(runtimeType)
                && !TryWriteNodesFromScope(scope, branch.Nodes, writer))
            {
                return false;
            }
        }

        return true;
    }

    private bool TryWriteNodeValueFromScope(
        ReadOnlySequence<byte> scope,
        RepresentationShapeNode node,
        JsonWriter writer)
    {
        var value = scope;

        for (var i = 0; i < node.LhsPath.Length; i++)
        {
            if (!TryResolveProperty(value, node.LhsPath[i], out value))
            {
                return false;
            }
        }

        writer.WritePropertyName(node.NameUtf8);

        if (node.IsList)
        {
            return TryWriteListFromScope(value, node.Nodes, writer);
        }

        WriteRawJsonValue(writer, value);
        return true;
    }

    private bool TryWriteListFromScope(
        ReadOnlySequence<byte> value,
        ImmutableArray<RepresentationShapeNode> children,
        JsonWriter writer)
    {
        var reader = new Utf8JsonReader(value);

        if (!reader.Read())
        {
            return false;
        }

        if (reader.TokenType is JsonTokenType.Null)
        {
            writer.WriteNullValue();
            return true;
        }

        if (reader.TokenType is not JsonTokenType.StartArray)
        {
            return false;
        }

        writer.WriteStartArray();

        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.EndArray:
                    writer.WriteEndArray();
                    return true;

                case JsonTokenType.Null:
                    writer.WriteNullValue();
                    continue;

                case JsonTokenType.StartObject:
                    var start = reader.TokenStartIndex;
                    reader.Skip();
                    var length = reader.BytesConsumed - start;

                    writer.WriteStartObject();

                    if (!TryWriteNodesFromScope(value.Slice(start, length), children, writer))
                    {
                        return false;
                    }

                    writer.WriteEndObject();
                    continue;

                default:
                    return false;
            }
        }

        return false;
    }

    private bool TryResolveRuntimeTypeFromSnapshot(
        ReadOnlySequence<byte> values,
        ReadOnlySpan<(long Start, long Length)> slices,
        RepresentationShapeNode node,
        out string runtimeTypeName,
        out IOutputTypeDefinition runtimeType)
    {
        if (TryResolveRuntimeTypeFromSnapshot(
            values,
            slices,
            node.Nodes,
            out runtimeTypeName,
            out runtimeType))
        {
            return true;
        }

        var branches = node.Branches;

        for (var i = 0; i < branches.Length; i++)
        {
            if (TryResolveRuntimeTypeFromSnapshot(
                values,
                slices,
                branches[i].Nodes,
                out runtimeTypeName,
                out runtimeType))
            {
                return true;
            }
        }

        runtimeTypeName = null!;
        runtimeType = null!;
        return false;
    }

    private bool TryResolveRuntimeTypeFromSnapshot(
        ReadOnlySequence<byte> values,
        ReadOnlySpan<(long Start, long Length)> slices,
        ImmutableArray<RepresentationShapeNode> nodes,
        out string runtimeTypeName,
        out IOutputTypeDefinition runtimeType)
    {
        for (var i = 0; i < nodes.Length; i++)
        {
            var node = nodes[i];

            if (!node.Nodes.IsDefault && !node.IsList)
            {
                if (TryResolveRuntimeTypeFromSnapshot(
                    values,
                    slices,
                    node.Nodes,
                    out runtimeTypeName,
                    out runtimeType))
                {
                    return true;
                }

                continue;
            }

            var requirementIndex = node.RequirementIndex;

            if ((uint)requirementIndex >= (uint)slices.Length)
            {
                continue;
            }

            var (start, length) = slices[requirementIndex];

            if (start < 0)
            {
                continue;
            }

            if (TryResolveRuntimeTypeFromSnapshotScope(
                values.Slice(start, length),
                out runtimeTypeName,
                out runtimeType))
            {
                return true;
            }
        }

        runtimeTypeName = null!;
        runtimeType = null!;
        return false;
    }

    private bool TryResolveRuntimeTypeFromSnapshotScope(
        ReadOnlySequence<byte> scope,
        out string runtimeTypeName,
        out IOutputTypeDefinition runtimeType)
    {
        runtimeTypeName = null!;
        runtimeType = null!;

        if (!TryResolveProperty(scope, TypeNameFieldName, out var typeNameValue)
            || !TryReadString(typeNameValue, out var typeName))
        {
            return false;
        }

        runtimeTypeName = typeName;
        runtimeType = _schema.Types.GetType<IOutputTypeDefinition>(typeName);
        return true;
    }

    private static bool TryReadString(ReadOnlySequence<byte> value, out string result)
    {
        result = null!;
        var reader = new Utf8JsonReader(value);

        if (!reader.Read()
            || reader.TokenType is not JsonTokenType.String
            || reader.GetString() is not { } stringValue)
        {
            return false;
        }

        result = stringValue;
        return true;
    }

    private static bool TryResolveProperty(
        ReadOnlySequence<byte> scope,
        string propertyName,
        out ReadOnlySequence<byte> value)
    {
        value = default;
        var reader = new Utf8JsonReader(scope);

        if (!reader.Read() || reader.TokenType is not JsonTokenType.StartObject)
        {
            return false;
        }

        while (reader.Read())
        {
            if (reader.TokenType is JsonTokenType.EndObject)
            {
                return false;
            }

            if (reader.TokenType is not JsonTokenType.PropertyName)
            {
                return false;
            }

            var matches = reader.ValueTextEquals(propertyName);

            if (!reader.Read())
            {
                return false;
            }

            var start = reader.TokenStartIndex;
            reader.Skip();
            var length = reader.BytesConsumed - start;

            if (matches)
            {
                value = scope.Slice(start, length);
                return true;
            }
        }

        return false;
    }

    private static void WriteRawJsonValue(JsonWriter writer, ReadOnlySequence<byte> value)
    {
        if (value.IsSingleSegment)
        {
            writer.WriteRawValue(value.FirstSpan);
            return;
        }

        writer.WriteRawValue(value.ToArray());
    }

    private bool SaveRepresentationResultUnsafe(
        CompositeResultElement resultData,
        SourceResultElement dataElement,
        ErrorTrie? errorTrie,
        ReadOnlySpan<EntityResultPath> resultPaths,
        ResultSelectionSet resultSelectionSet)
    {
        if (errorTrie is null)
        {
            var i = 0;

            foreach (var entity in dataElement.EnumerateArray())
            {
                ref readonly var resultPath = ref resultPaths[i++];

                if (!SaveSafeResult(
                        resultData,
                        in resultPath,
                        entity,
                        errorTrie: null,
                        resultSelectionSet))
                {
                    return false;
                }
            }

            return true;
        }

        var index = 0;

        foreach (var entity in dataElement.EnumerateArray())
        {
            ref readonly var resultPath = ref resultPaths[index];
            errorTrie.TryGetValue(index, out var entityErrorTrie);

            if (!SaveSafeResult(
                    resultData,
                    in resultPath,
                    entity,
                    entityErrorTrie,
                    resultSelectionSet))
            {
                return false;
            }

            index++;
        }

        return true;
    }

    private bool SaveRepresentationSourceErrorsUnsafe(
        CompositeResultElement resultData,
        SourceSchemaErrors errors,
        ErrorTrie? errorTrie,
        ReadOnlySpan<EntityResultPath> resultPaths,
        ResultSelectionSet resultSelectionSet)
    {
        if (!errors.RootErrors.IsDefaultOrEmpty)
        {
            _errors ??= [];

            foreach (var rootError in errors.RootErrors)
            {
                _errors.Add(_errorHandler.Handle(rootError));
            }

            if (!CompleteRepresentationErrorTargetsUnsafe(
                    resultData,
                    resultPaths,
                    resultSelectionSet))
            {
                return false;
            }
        }

        return errorTrie is null
            || AddRepresentationErrorsUnsafe(resultData, errorTrie, resultPaths, resultSelectionSet);
    }

    private bool CompleteRepresentationErrorTargetsUnsafe(
        CompositeResultElement resultData,
        ReadOnlySpan<EntityResultPath> resultPaths,
        ResultSelectionSet resultSelectionSet)
    {
        for (var i = 0; i < resultPaths.Length; i++)
        {
            ref readonly var resultPath = ref resultPaths[i];

            if (!Complete(resultPath.Path))
            {
                return false;
            }

            foreach (var additionalPath in resultPath.AdditionalPaths)
            {
                if (!Complete(additionalPath))
                {
                    return false;
                }
            }
        }

        return true;

        bool Complete(CompactPath targetPath)
        {
            if (resultData.IsInvalidated)
            {
                return false;
            }

            var target = targetPath.IsRoot ? resultData : GetStartObjectResultUnsafe(targetPath);
            return target.IsNullOrInvalidated
                || _valueCompletion.CompleteErrorResult(target, resultSelectionSet, sourceFailed: true);
        }
    }

    private bool AddRepresentationErrorsUnsafe(
        CompositeResultElement resultData,
        ErrorTrie errorTrie,
        ReadOnlySpan<EntityResultPath> resultPaths,
        ResultSelectionSet resultSelectionSet)
    {
        if (resultPaths.IsEmpty)
        {
            AddOriginalRepresentationErrorsUnsafe(errorTrie);
            return true;
        }

        if (errorTrie.Error is { } rootError)
        {
            for (var i = 0; i < resultPaths.Length; i++)
            {
                if (!SaveRepresentationErrorUnsafe(
                        resultData,
                        resultPaths[i].Path,
                        resultPaths[i].AdditionalPaths.AsSpan(),
                        rootError,
                        resultSelectionSet))
                {
                    return false;
                }
            }

            return true;
        }

        foreach (var (segment, childTrie) in errorTrie)
        {
            if (segment is int index && (uint)index < (uint)resultPaths.Length)
            {
                if (!AddRepresentationEntryErrorsUnsafe(
                        resultData,
                        resultPaths[index],
                        childTrie,
                        resultSelectionSet))
                {
                    return false;
                }
                continue;
            }

            if (segment is int)
            {
                AddOriginalRepresentationErrorsUnsafe(childTrie);
                continue;
            }

            for (var i = 0; i < resultPaths.Length; i++)
            {
                if (!AddRepresentationErrorUnsafe(resultData, resultPaths[i], segment, childTrie))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private void AddOriginalRepresentationErrorsUnsafe(ErrorTrie errorTrie)
    {
        if (errorTrie.Error is { } error)
        {
            _errors ??= [];
            _errors.Add(_errorHandler.Handle(error));
        }

        foreach (var childTrie in errorTrie.Values)
        {
            AddOriginalRepresentationErrorsUnsafe(childTrie);
        }
    }

    private bool AddRepresentationEntryErrorsUnsafe(
        CompositeResultElement resultData,
        EntityResultPath resultPath,
        ErrorTrie entryTrie,
        ResultSelectionSet resultSelectionSet)
    {
        if (entryTrie.Error is { } entryError)
        {
            return SaveRepresentationErrorUnsafe(
                resultData,
                resultPath.Path,
                resultPath.AdditionalPaths.AsSpan(),
                entryError,
                resultSelectionSet);
        }

        foreach (var (segment, childTrie) in entryTrie)
        {
            if (!AddRepresentationErrorUnsafe(resultData, resultPath, segment, childTrie))
            {
                return false;
            }
        }

        return true;
    }

    private bool AddRepresentationErrorUnsafe(
        CompositeResultElement resultData,
        EntityResultPath resultPath,
        object segment,
        ErrorTrie suffixTrie)
    {
        var path = AppendPathSegment(resultPath.Path.ToPath(resultData.Operation), segment);

        if (!AddRepresentationErrorUnsafe(suffixTrie, path))
        {
            return false;
        }

        foreach (var additionalPath in resultPath.AdditionalPaths)
        {
            path = AppendPathSegment(additionalPath.ToPath(resultData.Operation), segment);

            if (!AddRepresentationErrorUnsafe(suffixTrie, path))
            {
                return false;
            }
        }

        return true;
    }

    private bool AddRepresentationErrorUnsafe(ErrorTrie errorTrie, Path path)
    {
        if (errorTrie.Error is { } trieError
            && !_valueCompletion.BuildErrorResult(path, trieError))
        {
            return false;
        }

        foreach (var (segment, childTrie) in errorTrie)
        {
            if (!AddRepresentationErrorUnsafe(childTrie, AppendPathSegment(path, segment)))
            {
                return false;
            }
        }

        return true;
    }

    private bool SaveRepresentationErrorUnsafe(
        CompositeResultElement resultData,
        IError error,
        ReadOnlySpan<EntityResultPath> resultPaths,
        ResultSelectionSet resultSelectionSet)
    {
        if (resultPaths.IsEmpty)
        {
            _errors ??= [];
            _errors.Add(_errorHandler.Handle(error));
            return true;
        }

        for (var i = 0; i < resultPaths.Length; i++)
        {
            ref readonly var resultPath = ref resultPaths[i];

            if (!SaveRepresentationErrorUnsafe(
                    resultData,
                    resultPath.Path,
                    resultPath.AdditionalPaths.AsSpan(),
                    error,
                    resultSelectionSet))
            {
                return false;
            }
        }

        return true;
    }

    private bool SaveRepresentationProtocolErrorUnsafe(
        CompositeResultElement resultData,
        Exception exception,
        ReadOnlySpan<EntityResultPath> resultPaths,
        ResultSelectionSet resultSelectionSet)
    {
        var error = ErrorBuilder.New()
            .SetMessage(exception.Message)
            .SetException(exception)
            .Build();

        if (resultPaths.IsEmpty)
        {
            _errors ??= [];
            _errors.Add(_errorHandler.Handle(error));
            return true;
        }

        for (var i = 0; i < resultPaths.Length; i++)
        {
            ref readonly var resultPath = ref resultPaths[i];

            if (!SaveRepresentationErrorUnsafe(
                    resultData,
                    resultPath.Path,
                    resultPath.AdditionalPaths.AsSpan(),
                    error,
                    resultSelectionSet))
            {
                return false;
            }
        }

        return true;
    }

    private bool SaveRepresentationErrorUnsafe(
        CompositeResultElement resultData,
        CompactPath path,
        ReadOnlySpan<CompactPath> additionalPaths,
        IError error,
        ResultSelectionSet resultSelectionSet)
    {
        if (!AddError(path))
        {
            return false;
        }

        for (var i = 0; i < additionalPaths.Length; i++)
        {
            if (!AddError(additionalPaths[i]))
            {
                return false;
            }
        }

        return true;

        bool AddError(CompactPath targetPath)
        {
            if (resultData.IsInvalidated)
            {
                return false;
            }

            var target = targetPath.IsRoot ? resultData : GetStartObjectResultUnsafe(targetPath);
            if (target.IsNullOrInvalidated)
            {
                return true;
            }

            if (_valueCompletion.BuildErrorResult(
                    target,
                    resultSelectionSet,
                    error,
                    target.CompactPath,
                    sourceFailed: true))
            {
                return true;
            }

            resultData.Invalidate();
            return false;
        }
    }

    private static Path AppendPathSegment(Path path, object segment)
        => segment switch
        {
            string name => path.Append(name),
            int index => path.Append(index),
            _ => throw new UnreachableException()
        };

    private void ReturnRepresentationPathSegmentsUnsafe(RepresentationValue representation)
    {
        if (representation.ResultPaths.IsDefaultOrEmpty)
        {
            return;
        }

        foreach (var resultPath in representation.ResultPaths)
        {
            // A path that is created from a cursor when it is read is not rented from the path pool.
            if (resultPath.PathSource is null)
            {
                ReturnPathSegmentsUnsafe(resultPath.Path, _seenPaths);
            }

            if (resultPath.AdditionalPaths.Source is not null)
            {
                continue;
            }

            foreach (var additionalPath in resultPath.AdditionalPaths)
            {
                ReturnPathSegmentsUnsafe(additionalPath, _seenPaths);
            }
        }

        _seenPaths.Clear();
    }

    /// <summary>
    /// The parts of the representations of a lookup with a leaf shape that do not depend on the
    /// entity, and the value rows of the shape nodes in the objects of one selection set.
    /// </summary>
    private ref struct RowShape(Span<byte> prefixBuffer, Span<int> rowOffsetBuffer)
    {
        private readonly Span<byte> _prefixBuffer = prefixBuffer;
        private readonly Span<int> _rowOffsetBuffer = rowOffsetBuffer;
        private int _prefixLength;
        private int _length;

        /// <summary>
        /// Gets whether representations can be written from rows. This is <c>false</c> until
        /// <see cref="Initialize"/> accepts the shape.
        /// </summary>
        public bool IsSupported { get; private set; }

        /// <summary>
        /// Gets the start of every representation: the opening brace and the type name property.
        /// </summary>
        public readonly ReadOnlySpan<byte> Prefix => _prefixBuffer[.._prefixLength];

        /// <summary>
        /// Gets the total length of the property prefixes of the shape nodes.
        /// </summary>
        public int PropertyPrefixesLength { get; private set; }

        /// <summary>
        /// Gets the row offset of the value of every shape node, from the first row of an object
        /// of the selection set with <see cref="SelectionSetId"/>.
        /// </summary>
        public readonly Span<int> RowOffsets => _rowOffsetBuffer[.._length];

        /// <summary>
        /// The ID of the selection set that <see cref="RowOffsets"/> describes, or -1.
        /// </summary>
        public int SelectionSetId = -1;

        /// <summary>
        /// The largest of <see cref="RowOffsets"/>, or -1 if the selection set does not select
        /// every shape node.
        /// </summary>
        public int MaxRowOffset = -1;

        /// <summary>
        /// Prepares the parts for a leaf shape. Leaves <see cref="IsSupported"/> <c>false</c>
        /// when the shape is too large or a name needs JSON escaping.
        /// </summary>
        public void Initialize(ImmutableArray<RepresentationShapeNode> shape, string entityTypeName)
        {
            var start = "{\"__typename\":\""u8;
            var prefixLength = start.Length + entityTypeName.Length + 1;

            if (shape.Length > _rowOffsetBuffer.Length
                || prefixLength > _prefixBuffer.Length
                || !RepresentationShapeNode.IsUnescapedJsonName(entityTypeName))
            {
                return;
            }

            var propertyPrefixesLength = 0;

            foreach (var node in shape)
            {
                var propertyPrefix = node.PropertyPrefixUtf8;

                if (propertyPrefix.IsEmpty)
                {
                    return;
                }

                propertyPrefixesLength += propertyPrefix.Length;
            }

            start.CopyTo(_prefixBuffer);
            Encoding.ASCII.GetBytes(entityTypeName, _prefixBuffer[start.Length..]);
            _prefixBuffer[prefixLength - 1] = (byte)'"';

            _prefixLength = prefixLength;
            _length = shape.Length;
            PropertyPrefixesLength = propertyPrefixesLength;
            IsSupported = true;
        }
    }

    private enum RepresentationWriteResult
    {
        Skipped,
        Duplicate,
        Written
    }
}
