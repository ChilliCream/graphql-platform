using System.Buffers;
using System.Diagnostics;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Execution.Results;

internal sealed partial class FetchResultStore
{
    internal void SetInvalidConditions(
        IVariableValueCollection variables,
        ConditionFlags included,
        ConditionFlags invalid)
        => _valueCompletion.SetInvalidConditions(variables, included, invalid, _operation.RootSelectionSet);

    internal bool TryCompleteInvalidRoot()
    {
        if (!_valueCompletion.TryReportInvalidCondition(_operation.RootSelectionSet, path: null))
        {
            return false;
        }

        Result.Data.SetNullValue();
        return true;
    }

    public void Initialize(
        IMemoryArena arena,
        FusionSchemaDefinition schema,
        IErrorHandler errorHandler,
        Operation operation,
        ErrorHandlingMode errorHandlingMode,
        ConditionFlags includeFlags,
        ConditionFlags deferFlags,
        int pathSegmentLocalPoolCapacity)
    {
        ArgumentNullException.ThrowIfNull(arena);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(operation);

        _arena = arena;
        _variableWriterHasArena = false;
        _leafKeyWriterHasArena = false;
        _schema = schema;
        _errorHandler = errorHandler;
        _operation = operation;
        _errorHandlingMode = errorHandlingMode;
        _includeFlags = includeFlags.Word0;
        _deferFlags = deferFlags.Word0;
        _wideIncludeFlags = includeFlags.Overflow;
        _wideDeferFlags = deferFlags.Overflow;
        _disposed = false;

        _pathPool ??= new PathSegmentLocalPool(pathSegmentLocalPoolCapacity);
        _result = new CompositeResultDocument(
            arena,
            operation,
            includeFlags,
            deferFlags,
            _pathPool);

        _valueCompletion.Initialize(_schema, _errorHandler, _errorHandlingMode);

        _memory.Push(_result);
    }

    /// <summary>
    /// Resets the store for the next subscription event onto <paramref name="arena"/>.
    /// This rebuilds the pending result document, clears accumulated errors and invalidates
    /// the variable value sets created for the previous event, while the variable value sets
    /// created before the first event stay valid until the store is cleaned.
    /// </summary>
    public void Reset(IMemoryArena arena)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(arena);

        // arenas can only be reset in a subscription context,
        // and only once complete is called on the context.
        Debug.Assert(
            _memory.Count <= 1,
            "Reset expects an empty stack or a single pending seed result. "
            + "Extra entries mean a prior event's memory owners were not drained by Complete.");

        // The most recent seed result document is untouched at this point (no data has been added
        // for the current event yet), so it is safe to discard it and rebuild over the new arena.
        if (_memory.TryPop(out var pending))
        {
            pending.Dispose();
        }

        // the variable value sets of the previous event are no longer referenced
        RecycleEventVariableValueArrays();

        // the variable and leaf key writers move to the new arena on their next use
        _variableWriter.Release();
        _variableWriterHasArena = false;
        _leafKeyWriter?.Release();
        _leafKeyWriterHasArena = false;
        _arena = arena;

        _result = new CompositeResultDocument(
            _arena,
            _operation,
            new ConditionFlags(_includeFlags, _wideIncludeFlags),
            new ConditionFlags(_deferFlags, _wideDeferFlags),
            _pathPool);

        _errors?.Clear();
        _pocketedErrors?.Clear();

        _valueCompletion.Initialize(_schema, _errorHandler, _errorHandlingMode);

        // The arena is a disposable instance whose lifetime travels with the result it backs.
        _memory.Push((IDisposable)arena);
        _memory.Push(_result);
    }

    /// <summary>
    /// Hands every retained memory owner to <paramref name="result"/> for disposal.
    /// Result documents stop renting from the request scoped path pool once handed off.
    /// </summary>
    internal void TransferMemoryOwnersTo(IExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        foreach (var memoryOwner in _memory)
        {
            if (memoryOwner is CompositeResultDocument document)
            {
                document.DetachPathPool();
            }

            result.RegisterForCleanup(memoryOwner);
        }

        _memory.Clear();
    }

    /// <summary>
    /// Cleans the store for return to the pool.
    /// Releases per-request state while retaining reusable buffers.
    /// </summary>
    internal void Clean(int maxCollectTargetRetainLength, int maxDictionaryRetainCapacity)
    {
        // drain and dispose per-request memory
        while (_memory.TryPop(out var memory))
        {
            memory.Dispose();
        }

        // free this request's path segment arrays for the next request
        _pathPool?.Reset();

        // free this request's variable value set arrays for the next request
        RecycleRequestVariableValueArrays();

        // clear errors
        _errors?.Clear();
        _pocketedErrors?.Clear();

        // drop the arena memory of the variable and leaf key writers
        _variableWriter.Release();
        _variableWriterHasArena = false;
        _leafKeyWriter?.Release();
        _leafKeyWriterHasArena = false;

        // release the forwarded variable buffer if a large input made it grow
        if (_forwardedVariableWriter is { Capacity: > MaxRetainedForwardedVariableCapacity })
        {
            _forwardedVariableWriter.Dispose();
            _forwardedVariableWriter = null;
        }

        // clear collect target arrays to unroot CompositeResultDocument references;
        // if they grew too large during a burst, swap them for smaller ones.
        TrimOrClearBuffer(ref _collectTargetA, maxCollectTargetRetainLength);
        TrimOrClearBuffer(ref _collectTargetCombined, maxCollectTargetRetainLength);
        TrimOrClearBuffer(ref _collectProducerCombined, maxCollectTargetRetainLength);

        // forget the kept target cursors to unroot the result document and the plan;
        // drop the cursor buffers if a wide result made them grow.
        _collectMemoNodes.AsSpan(0, _collectMemoNodeCount).Clear();
        _collectMemoNodeCount = 0;
        _collectMemoCursorCount = 0;
        _collectMemoDocument = null;
        TrimCursorBuffer(ref _collectCursorsA, maxCollectTargetRetainLength);
        TrimCursorBuffer(ref _collectCursorsB, maxCollectTargetRetainLength);

        if (_collectMemoCursors.Length > maxCollectTargetRetainLength * 4)
        {
            ReturnPooled(ref _collectMemoCursors);
        }

        // drop the entity reuse cursor buffers if a wide lookup made them grow
        if (_reuseTargetCursors.Length > maxCollectTargetRetainLength)
        {
            ReturnPooled(ref _reuseTargetCursors);
        }

        if (_reuseProducerCursors.Length > maxCollectTargetRetainLength)
        {
            ReturnPooled(ref _reuseProducerCursors);
        }

        // clear the entity reuse buffers to unroot the result document and the plan;
        // drop them if a wide lookup made them grow.
        TrimOrClearPooled(ref _reuseTargetObjects, maxCollectTargetRetainLength);
        TrimOrClearPooled(ref _reuseMatches, maxCollectTargetRetainLength);
        TrimOrClearPooled(ref _reuseProducerHits, maxCollectTargetRetainLength);
        TrimOrClearPooled(ref _reuseProducerRows, maxCollectTargetRetainLength);
        TrimOrClearPooled(ref _leafRowOffsets, maxCollectTargetRetainLength);
        TrimOrClearPooled(ref _leafRowOffsetEntries, maxCollectTargetRetainLength);
        _leafRowOffsetEntryCount = 0;

        // drop the reuse key buffer if long keys made it grow
        if (_reuseKeys.Length > maxCollectTargetRetainLength * 16)
        {
            ReturnPooled(ref _reuseKeys);
        }

        // drop dedup tables that a lookup with many targets made grow
        _variableDedupTable.Trim(maxCollectTargetRetainLength * 4);
        _producerDedupTable?.Trim(maxCollectTargetRetainLength * 4);
        _leafKeyDedupTable?.Trim(maxCollectTargetRetainLength * 4);

        // drop the leaf value buffer if a wide lookup selection made it grow
        if (_leafValues.Length > maxCollectTargetRetainLength)
        {
            _leafValues = [];
        }

        // clear dictionaries/hashsets; drop oversized ones.
        TrimOrClear(ref _seenPaths, maxDictionaryRetainCapacity, ReferenceEqualityComparer.Instance);

        // null out per-request references
        _targetPathSource = null;
        _result = default!;
        _valueCompletion.Clean();
        _schema = default!;
        _errorHandler = default!;
        _operation = default!;
        _arena = default!;
        _wideIncludeFlags = null;
        _wideDeferFlags = null;
    }

    private static void TrimOrClearBuffer(ref CompositeResultElement[] buffer, int maxRetainLength)
    {
        if (buffer.Length > maxRetainLength)
        {
            ArrayPool<CompositeResultElement>.Shared.Return(buffer, clearArray: true);
            buffer = ArrayPool<CompositeResultElement>.Shared.Rent(64);
        }
        else
        {
            buffer.AsSpan().Clear();
        }
    }

    private static void TrimCursorBuffer(ref int[] buffer, int maxRetainLength)
    {
        if (buffer.Length > maxRetainLength)
        {
            ArrayPool<int>.Shared.Return(buffer);
            buffer = ArrayPool<int>.Shared.Rent(64);
        }
    }

    private static void TrimOrClearPooled<T>(ref T[] buffer, int maxRetainLength)
    {
        if (buffer.Length == 0)
        {
            return;
        }

        if (buffer.Length > maxRetainLength)
        {
            ArrayPool<T>.Shared.Return(buffer, clearArray: true);
            buffer = [];
        }
        else
        {
            buffer.AsSpan().Clear();
        }
    }

    private static void TrimOrClear<TKey>(
        ref HashSet<TKey> set,
        int maxRetainCapacity,
        IEqualityComparer<TKey> comparer)
    {
        if (set.Count > maxRetainCapacity)
        {
            set = new HashSet<TKey>(comparer);
        }
        else
        {
            set.Clear();
        }
    }

    private static void TrimOrClear<TKey, TValue>(
        ref Dictionary<TKey, TValue> dict,
        int maxRetainCapacity,
        IEqualityComparer<TKey>? comparer = null)
        where TKey : notnull
    {
        if (dict.Count > maxRetainCapacity)
        {
            dict = comparer is null
                ? new Dictionary<TKey, TValue>()
                : new Dictionary<TKey, TValue>(comparer);
        }
        else
        {
            dict.Clear();
        }
    }
}
