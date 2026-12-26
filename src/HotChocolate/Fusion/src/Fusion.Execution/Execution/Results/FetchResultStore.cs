using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO.Hashing;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Text.Json;
using HotChocolate.Types;
using IntValueNode = HotChocolate.Language.IntValueNode;
using FloatValueNode = HotChocolate.Language.FloatValueNode;
using StringValueNode = HotChocolate.Language.StringValueNode;
using BooleanValueNode = HotChocolate.Language.BooleanValueNode;
using NullValueNode = HotChocolate.Language.NullValueNode;
using EnumValueNode = HotChocolate.Language.EnumValueNode;
using ListValueNode = HotChocolate.Language.ListValueNode;
using ObjectValueNode = HotChocolate.Language.ObjectValueNode;
using ObjectFieldNode = HotChocolate.Language.ObjectFieldNode;
using IValueNode = HotChocolate.Language.IValueNode;
using System.Text;

namespace HotChocolate.Fusion.Execution.Results;

internal sealed partial class FetchResultStore : IDisposable
{
    private const int MaxRetainedDataElementStagingLength = 1024;
    private const int MaxRetainedForwardedVariableCapacity = 16 * 1024;
    private const int MaxStackAllocPathSegments = 32;
    private const int MaxLinearProducerScanLength = 4;

    /// <summary>
    /// The bytes a leaf key holds in front of every value: the kind marker and the value length.
    /// </summary>
    private const int LeafKeyMarkerLength = sizeof(byte) + sizeof(int);

    /// <summary>
    /// The largest number of requirements whose values are compared as raw bytes when
    /// entities are reused.
    /// </summary>
    internal const int MaxRawKeyRequirements = 3;

    private static readonly ArrayPool<VariableValues> s_variableValuePool = ArrayPool<VariableValues>.Shared;
    private static readonly ArrayPool<object> s_objectPool = ArrayPool<object>.Shared;
    private static readonly ArrayPool<byte> s_bytePool = ArrayPool<byte>.Shared;
    private static readonly ArrayPool<int> s_intPool = ArrayPool<int>.Shared;

    private readonly Lock _lock = new();
    private readonly List<IDisposable> _memory = [];
    private readonly ArenaBufferWriter _variableWriter = new();
    private bool _variableWriterHasArena;
    private PooledArrayWriter? _forwardedVariableWriter;
    private readonly JsonWriter _jsonWriter;
    private readonly VariableDedupTable _variableDedupTable = new();
    private VariableDedupTable? _producerDedupTable;
    private JsonWriter? _representationJsonWriter;
    private ArenaBufferWriter? _leafKeyWriter;
    private VariableDedupTable? _leafKeyDedupTable;
    private bool _leafKeyWriterHasArena;
    private FusionSchemaDefinition _schema = default!;
    private IErrorHandler _errorHandler = default!;
    private Operation _operation = default!;
    private ErrorHandlingMode _errorHandlingMode;
    private ulong _includeFlags;
    private ulong _deferFlags;
    private ulong[]? _wideIncludeFlags;
    private ulong[]? _wideDeferFlags;
    private CompositeResultElement[] _collectTargetA = ArrayPool<CompositeResultElement>.Shared.Rent(64);
    private int[] _collectCursorsA = ArrayPool<int>.Shared.Rent(64);
    private int[] _collectCursorsB = ArrayPool<int>.Shared.Rent(64);
    private CompositeResultElement[] _collectTargetCombined = ArrayPool<CompositeResultElement>.Shared.Rent(64);
    private CompositeResultElement[] _collectProducerCombined = ArrayPool<CompositeResultElement>.Shared.Rent(64);
    private CompositeResultDocument? _collectMemoDocument;
    private int _collectMemoShapeVersion;
    private CollectMemoNode[] _collectMemoNodes = [];
    private int _collectMemoNodeCount;
    private int[] _collectMemoCursors = [];
    private int _collectMemoCursorCount;
    private int[] _reuseTargetCursors = [];
    private int[] _reuseProducerCursors = [];
    private CompositeResultDocument.SelectionSetObject[] _reuseTargetObjects = [];
    private int[] _reuseMatches = [];
    private bool[] _reuseProducerHits = [];
    private CompositeResultDocument.DbRow[] _reuseProducerRows = [];
    private byte[] _reuseKeys = [];
    private int[] _leafRowOffsets = [];
    private LeafRowOffsetEntry[] _leafRowOffsetEntries = [];
    private int _leafRowOffsetEntryCount;
    private TargetCursorPathSource? _targetPathSource;
    private SourceResultElement[] _dataElementStaging = [];
    private LeafValue[] _leafValues = [];
    private PathSegmentLocalPool _pathPool = default!;
    private IMemoryArena _arena = default!;
    private HashSet<int[]> _seenPaths = [with(ReferenceEqualityComparer.Instance)];
    private CompositeResultDocument _result = default!;
    private readonly ValueCompletion _valueCompletion;
    private List<IError>? _errors;
    private Dictionary<Path, IError>? _pocketedErrors;
    private readonly List<UnmappedTargets> _unmappedTargets = [];
    private bool _disposed;

    internal FetchResultStore()
    {
        _jsonWriter = new JsonWriter(_variableWriter, new JsonWriterOptions { Indented = false });
        _valueCompletion = new ValueCompletion(this, maxDepth: 32);
    }

    public CompositeResultDocument Result => _result;

    public IReadOnlyList<IError>? Errors => _errors;

    public List<IDisposable> MemoryOwners => _memory;

    internal PathSegmentLocalPool PathPool => _pathPool;

    public bool AddPartialResult(
        SelectionPath sourcePath,
        SourceSchemaResult result,
        ResultSelectionSet resultSelectionSet,
        bool containsErrors)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(sourcePath);

        return containsErrors
            ? AddSinglePartialResult(sourcePath, result, resultSelectionSet)
            : AddSinglePartialResultNoErrors(sourcePath, result, resultSelectionSet);
    }

    public bool AddPartialResults(
        SelectionPath sourcePath,
        ReadOnlySpan<SourceSchemaResult> results,
        ResultSelectionSet resultSelectionSet,
        bool containsErrors)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(sourcePath);

        if (results.Length == 0)
        {
            throw new ArgumentException(
                "The results span must contain at least one result.",
                nameof(results));
        }

        if (!containsErrors)
        {
            return results.Length == 1
                ? AddSinglePartialResultNoErrors(sourcePath, results[0], resultSelectionSet)
                : AddPartialResultsNoErrors(sourcePath, results, resultSelectionSet);
        }

        if (results.Length == 1)
        {
            return AddSinglePartialResult(sourcePath, results[0], resultSelectionSet);
        }

        var dataElements = ArrayPool<SourceResultElement>.Shared.Rent(results.Length);
        var errorTries = ArrayPool<ErrorTrie?>.Shared.Rent(results.Length);
        var dataElementsSpan = dataElements.AsSpan(0, results.Length);
        var errorTriesSpan = errorTries.AsSpan(0, results.Length);
        List<IError>? rootErrors = null;

        byte[]? rentedUtf8FieldNames = null;
        int[]? rentedUtf8FieldNameEnds = null;
        var asciiByteCount = ComputeAsciiFieldNameBytes(sourcePath);

        var utf8FieldNames = asciiByteCount == 0
            ? default
            : asciiByteCount <= JsonConstants.StackallocByteThreshold
                ? stackalloc byte[JsonConstants.StackallocByteThreshold]
                : (rentedUtf8FieldNames = s_bytePool.Rent(asciiByteCount));

        var utf8FieldNameEnds = sourcePath.Length == 0
            ? default
            : sourcePath.Length <= MaxStackAllocPathSegments
                ? stackalloc int[MaxStackAllocPathSegments]
                : (rentedUtf8FieldNameEnds = s_intPool.Rent(sourcePath.Length));

        if (sourcePath.Length > 0)
        {
            TranscodeFieldSegments(sourcePath, utf8FieldNames, utf8FieldNameEnds);
        }

        try
        {
            for (var i = 0; i < results.Length; i++)
            {
                var result = results[i];
                var errors = result.Errors;

                dataElementsSpan[i] =
                    GetDataElement(sourcePath, utf8FieldNames, utf8FieldNameEnds, result);
                errorTriesSpan[i] = GetErrorTrie(sourcePath, errors?.Trie);

                if (errors?.RootErrors is { Length: > 0 } rootErrorsFromResult
                    && !HasNoUsableData(result, errorTriesSpan[i]))
                {
                    rootErrors ??= [];
                    rootErrors.AddRange(rootErrorsFromResult);
                }
            }

            lock (_lock)
            {
                var i = 0;

                try
                {
                    if (rootErrors is not null)
                    {
                        _errors ??= [];
                        _errors.AddRange(rootErrors);
                    }

                    var resultData = _result.Data;
                    for (i = 0; i < results.Length; i++)
                    {
                        var result = results[i];
                        _memory.Add(result);

                        var saved = TryGetFirstRootError(result, errorTriesSpan[i], out var pathlessError)
                            ? SaveRepresentationErrorUnsafe(
                                resultData,
                                result.Path,
                                result.AdditionalPaths.AsSpan(),
                                pathlessError,
                                resultSelectionSet)
                            : SaveSafeResult(
                                resultData,
                                result.Path,
                                result.AdditionalPaths,
                                dataElementsSpan[i],
                                errorTriesSpan[i],
                                resultSelectionSet);

                        if (!saved)
                        {
                            RegisterRemainingResults(_memory, results, i);
                            return false;
                        }
                    }

                    return true;
                }
                catch
                {
                    RegisterRemainingResults(_memory, results, i);
                    throw;
                }
                finally
                {
                    ReturnPathSegmentsUnsafe(results);
                }
            }
        }
        finally
        {
            dataElementsSpan.Clear();
            errorTriesSpan.Clear();
            ArrayPool<SourceResultElement>.Shared.Return(dataElements);
            ArrayPool<ErrorTrie?>.Shared.Return(errorTries);

            if (rentedUtf8FieldNames is not null)
            {
                s_bytePool.Return(rentedUtf8FieldNames);
            }

            if (rentedUtf8FieldNameEnds is not null)
            {
                s_intPool.Return(rentedUtf8FieldNameEnds);
            }
        }

        static void RegisterRemainingResults(
            List<IDisposable> _memory,
            ReadOnlySpan<SourceSchemaResult> results,
            int i)
        {
            i++;

            if (i < results.Length)
            {
                for (; i < results.Length; i++)
                {
                    _memory.Add(results[i]);
                }
            }
        }
    }

    private bool AddPartialResultsNoErrors(
        SelectionPath sourcePath,
        ReadOnlySpan<SourceSchemaResult> results,
        ResultSelectionSet resultSelectionSet)
    {
        // Pending merges are consumed serially by OperationPlanExecutor, so this retained buffer
        // cannot be used concurrently by two no-error multi-result merges on the same store.
        var returnDataElements = results.Length > MaxRetainedDataElementStagingLength;
        SourceResultElement[] dataElements;

        if (returnDataElements)
        {
            dataElements = ArrayPool<SourceResultElement>.Shared.Rent(results.Length);
        }
        else
        {
            if (_dataElementStaging.Length < results.Length)
            {
                _dataElementStaging = CreateDataElementStaging(results.Length);
            }

            dataElements = _dataElementStaging;
        }

        var dataElementsSpan = dataElements.AsSpan(0, results.Length);

        byte[]? rentedUtf8FieldNames = null;
        int[]? rentedUtf8FieldNameEnds = null;
        var asciiByteCount = ComputeAsciiFieldNameBytes(sourcePath);

        var utf8FieldNames = asciiByteCount == 0
            ? default
            : asciiByteCount <= JsonConstants.StackallocByteThreshold
                ? stackalloc byte[JsonConstants.StackallocByteThreshold]
                : (rentedUtf8FieldNames = s_bytePool.Rent(asciiByteCount));

        var utf8FieldNameEnds = sourcePath.Length == 0
            ? default
            : sourcePath.Length <= MaxStackAllocPathSegments
                ? stackalloc int[MaxStackAllocPathSegments]
                : (rentedUtf8FieldNameEnds = s_intPool.Rent(sourcePath.Length));

        if (sourcePath.Length > 0)
        {
            TranscodeFieldSegments(sourcePath, utf8FieldNames, utf8FieldNameEnds);
        }

        try
        {
            for (var i = 0; i < results.Length; i++)
            {
                dataElementsSpan[i] =
                    GetDataElement(sourcePath, utf8FieldNames, utf8FieldNameEnds, results[i]);
            }

            lock (_lock)
            {
                var i = 0;

                try
                {
                    var resultData = _result.Data;

                    for (i = 0; i < results.Length; i++)
                    {
                        var result = results[i];
                        _memory.Add(result);

                        if (!SaveSafeResult(
                                resultData,
                                result.Path,
                                result.AdditionalPaths,
                                dataElementsSpan[i],
                                errorTrie: null,
                                resultSelectionSet))
                        {
                            RegisterRemainingResults(_memory, results, i);
                            return false;
                        }
                    }

                    return true;
                }
                catch
                {
                    RegisterRemainingResults(_memory, results, i);
                    throw;
                }
                finally
                {
                    ReturnPathSegmentsUnsafe(results);
                }
            }
        }
        finally
        {
            dataElementsSpan.Clear();

            if (returnDataElements)
            {
                ArrayPool<SourceResultElement>.Shared.Return(dataElements);
            }

            if (rentedUtf8FieldNames is not null)
            {
                s_bytePool.Return(rentedUtf8FieldNames);
            }

            if (rentedUtf8FieldNameEnds is not null)
            {
                s_intPool.Return(rentedUtf8FieldNameEnds);
            }
        }

        static void RegisterRemainingResults(
            List<IDisposable> _memory,
            ReadOnlySpan<SourceSchemaResult> results,
            int i)
        {
            i++;

            if (i < results.Length)
            {
                for (; i < results.Length; i++)
                {
                    _memory.Add(results[i]);
                }
            }
        }
    }

    private static SourceResultElement[] CreateDataElementStaging(int minimumLength)
    {
        Debug.Assert(minimumLength is > 0 and <= MaxRetainedDataElementStagingLength);

        var length = minimumLength switch
        {
            <= 256 => 256,
            <= 512 => 512,
            _ => MaxRetainedDataElementStagingLength
        };

        return new SourceResultElement[length];
    }

    private bool AddSinglePartialResult(
        SelectionPath sourcePath,
        SourceSchemaResult result,
        ResultSelectionSet resultSelectionSet)
    {
        var errors = result.Errors;
        var dataElement = GetDataElement(sourcePath, result);
        var errorTrie = GetErrorTrie(sourcePath, errors?.Trie);

        lock (_lock)
        {
            _memory.Add(result);

            try
            {
                if (TryGetFirstRootError(result, errorTrie, out var pathlessError))
                {
                    return SaveRepresentationErrorUnsafe(
                        _result.Data,
                        result.Path,
                        result.AdditionalPaths.AsSpan(),
                        pathlessError,
                        resultSelectionSet);
                }

                if (errors?.RootErrors is { Length: > 0 } rootErrors)
                {
                    _errors ??= [];
                    _errors.AddRange(rootErrors);
                }

                return SaveSafeResult(
                    _result.Data,
                    result.Path,
                    result.AdditionalPaths,
                    dataElement,
                    errorTrie,
                    resultSelectionSet);
            }
            finally
            {
                ReturnPathSegmentsUnsafe(result);
            }
        }
    }

    private static bool TryGetFirstRootError(
        SourceSchemaResult result,
        ErrorTrie? errorTrie,
        [NotNullWhen(true)] out IError? rootError)
    {
        if (result.Errors?.RootErrors is { Length: > 0 } rootErrors
            && HasNoUsableData(result, errorTrie))
        {
            rootError = rootErrors[0];
            return true;
        }

        rootError = null;
        return false;
    }

    private static bool HasNoUsableData(SourceSchemaResult result, ErrorTrie? errorTrie)
        => result.LookupData is null
            && result.Data.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            && errorTrie is null or { Count: 0, Error: null };

    private bool AddSinglePartialResultNoErrors(
        SelectionPath sourcePath,
        SourceSchemaResult result,
        ResultSelectionSet resultSelectionSet)
    {
        var dataElement = GetDataElement(sourcePath, result);

        lock (_lock)
        {
            _memory.Add(result);

            try
            {
                return SaveSafeResult(
                    _result.Data,
                    result.Path,
                    result.AdditionalPaths,
                    dataElement,
                    errorTrie: null,
                    resultSelectionSet);
            }
            finally
            {
                ReturnPathSegmentsUnsafe(result);
            }
        }
    }

    /// <summary>
    /// Adds partial root data to the result document.
    /// </summary>
    /// <param name="document">
    /// The document that contains partial results that need to be merged into the <c>Data</c> segment of the result.
    /// </param>
    /// <param name="resultSelectionSet">
    /// The root selection set the document provides data for.
    /// </param>
    /// <returns>
    /// true if the result was integrated.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="document"/> is null.
    /// </exception>
    public bool AddPartialResults(SourceResultDocument document, ResultSelectionSet resultSelectionSet)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(document);

        lock (_lock)
        {
            var partial = document.Root;
            var data = _result.Data;

            return _valueCompletion.BuildResult(
                partial,
                data,
                errorTrie: null,
                resultSelectionSet: resultSelectionSet);
        }
    }

    public void AddError(IError error)
    {
        _errors ??= [];
        _errors.Add(error);
    }

    public bool AddErrors(
        IError error,
        ResultSelectionSet resultSelectionSet,
        params ReadOnlySpan<Path> paths)
    {
        lock (_lock)
        {
            ref var path = ref MemoryMarshal.GetReference(paths);
            ref var end = ref Unsafe.Add(ref path, paths.Length);
            var resultData = _result.Data;

            while (Unsafe.IsAddressLessThan(ref path, ref end))
            {
                if (resultData.IsInvalidated)
                {
                    return false;
                }

                var element = path.IsRoot ? resultData : GetStartObjectResultUnsafe(path);
                if (element.IsNullOrInvalidated)
                {
                    goto AddErrors_Next;
                }

                var canExecutionContinue =
                    _valueCompletion.BuildErrorResult(
                        element,
                        resultSelectionSet,
                        error,
                        element.CompactPath);
                if (!canExecutionContinue)
                {
                    resultData.Invalidate();
                    return false;
                }

AddErrors_Next:
                path = ref Unsafe.Add(ref path, 1)!;
            }
        }

        return true;
    }

    public bool AddErrors(
        IError error,
        ResultSelectionSet resultSelectionSet,
        ReadOnlySpan<CompactPath> paths)
    {
        lock (_lock)
        {
            ref var path = ref MemoryMarshal.GetReference(paths);
            ref var end = ref Unsafe.Add(ref path, paths.Length);
            var resultData = _result.Data;

            while (Unsafe.IsAddressLessThan(ref path, ref end))
            {
                if (resultData.IsInvalidated)
                {
                    return false;
                }

                var element = path.IsRoot ? resultData : GetStartObjectResultUnsafe(path);
                if (element.IsNullOrInvalidated)
                {
                    goto AddErrors_Next;
                }

                var canExecutionContinue =
                    _valueCompletion.BuildErrorResult(
                        element,
                        resultSelectionSet,
                        error,
                        path);
                if (!canExecutionContinue)
                {
                    resultData.Invalidate();
                    return false;
                }

AddErrors_Next:
                path = ref Unsafe.Add(ref path, 1);
            }
        }

        return true;
    }

    /// <summary>
    /// Creates the variable value sets of a lookup and tracks the targets that get no variable set for
    /// <see cref="CompleteUnmappedTargets"/>. With <paramref name="candidates"/>, targets whose entity
    /// the result already holds are filled instead of fetched.
    /// </summary>
    /// <returns>
    /// The variable value sets of the entities that still have to be fetched.
    /// </returns>
    internal ImmutableArray<VariableValues> CreateLookupVariableValueSets(
        int operationId,
        ReadOnlySpan<SelectionPath> selectionSets,
        IReadOnlyList<ObjectFieldNode> requestVariables,
        ReadOnlySpan<OperationRequirement> requiredData,
        EntityReuseCandidateList? candidates,
        ResultSelectionSet resultSelectionSet,
        out int reusedCount)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(requestVariables);
        ArgumentNullException.ThrowIfNull(resultSelectionSet);

        lock (_lock)
        {
            if (candidates is not null)
            {
                return CreateVariableValueSetsUnsafe(
                    operationId,
                    selectionSets,
                    requestVariables,
                    requiredData,
                    candidates,
                    resultSelectionSet,
                    out reusedCount);
            }

            reusedCount = 0;
            AssertEqualTargetDepth(selectionSets, requiredData);

            var targetCount = CollectCombinedElementsUnsafe(selectionSets, ref _collectTargetCombined);

            if (targetCount == 0)
            {
                return [];
            }

            var targets = _collectTargetCombined.AsSpan(0, targetCount);
            HashSet<CompactPath>? withheldPaths = null;
            var variableValueSets = BuildVariableValueSetsUnsafe(
                targets,
                selectionSets[0],
                requestVariables,
                requiredData,
                ref withheldPaths);
            var mappedPaths = CollectMappedPathsUnsafe(targets, variableValueSets, resultSelectionSet);

            TrackUnmappedTargetsUnsafe(operationId, selectionSets, mappedPaths, withheldPaths, resultSelectionSet);
            return variableValueSets;
        }
    }

    /// <summary>
    /// Completes every target at <paramref name="selectionSets"/> of a lookup that does not run. With
    /// <paramref name="hasFailedDependency"/>, each field of <paramref name="resultSelectionSet"/> without a
    /// value on a target that misses a requirement, or whose requirements all apply, reports that the
    /// requirement is not available; on any other target its non-null fields without a value report a
    /// non-null violation.
    /// </summary>
    /// <returns>
    /// <c>true</c>, if the execution can continue.
    /// <c>false</c>, if the execution needs to be halted.
    /// </returns>
    internal bool CompleteSkippedTargets(
        ReadOnlySpan<SelectionPath> selectionSets,
        ReadOnlySpan<OperationRequirement> requiredData,
        ResultSelectionSet resultSelectionSet,
        bool hasFailedDependency)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_lock)
        {
            var targetCount = CollectCombinedElementsUnsafe(selectionSets, ref _collectTargetCombined);
            var targets = _collectTargetCombined.AsSpan(0, targetCount);
            var withheldPaths = hasFailedDependency && targetCount > 0
                ? CollectWithheldTargetPathsUnsafe(targets, selectionSets[0], requiredData)
                : null;

            return CompleteUnmappedTargetsUnsafe(targets, [], withheldPaths, resultSelectionSet);
        }
    }

    /// <summary>
    /// Completes every target that got no variable set when its lookup ran: each field without a value on a
    /// target that misses a required value reports that the requirement is not available, and on any other
    /// target the non-null fields without a value report a non-null violation.
    /// </summary>
    /// <returns>
    /// <c>true</c>, if the execution can continue.
    /// <c>false</c>, if the execution needs to be halted.
    /// </returns>
    internal bool CompleteUnmappedTargets()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_unmappedTargets.Count == 0)
        {
            return true;
        }

        lock (_lock)
        {
            // The lookups run in any order, the errors are reported in the order of the plan.
            if (_unmappedTargets.Count > 1)
            {
                _unmappedTargets.Sort(static (a, b) => a.OperationId.CompareTo(b.OperationId));
            }

            foreach (var (_, selectionSets, mappedPaths, withheldPaths, resultSelectionSet) in _unmappedTargets)
            {
                var targetCount = CollectCombinedElementsUnsafe(selectionSets, ref _collectTargetCombined);

                if (!CompleteUnmappedTargetsUnsafe(
                    _collectTargetCombined.AsSpan(0, targetCount),
                    mappedPaths,
                    withheldPaths,
                    resultSelectionSet))
                {
                    _unmappedTargets.Clear();
                    return false;
                }
            }

            _unmappedTargets.Clear();
            return true;
        }
    }

    // Null mappedPaths or a null resultSelectionSet tracks nothing.
    private void TrackUnmappedTargetsUnsafe(
        int operationId,
        ReadOnlySpan<SelectionPath> selectionSets,
        HashSet<CompactPath>? mappedPaths,
        HashSet<CompactPath>? withheldPaths,
        ResultSelectionSet? resultSelectionSet)
    {
        if (mappedPaths is not null && resultSelectionSet is not null)
        {
            _unmappedTargets.Add(
                new UnmappedTargets(
                    operationId,
                    selectionSets.ToArray(),
                    mappedPaths,
                    withheldPaths,
                    resultSelectionSet));
        }
    }

    // Gets the paths of the errors reported so far, or null when there is none.
    private HashSet<Path>? CollectErrorPathsUnsafe()
    {
        var errorCount = (_errors?.Count ?? 0) + (_pocketedErrors?.Count ?? 0);

        if (errorCount == 0)
        {
            return null;
        }

        var errorPaths = new HashSet<Path>(errorCount);

        if (_errors is not null)
        {
            foreach (var error in _errors)
            {
                if (error.Path is { } path)
                {
                    errorPaths.Add(path);
                }
            }
        }

        if (_pocketedErrors is not null)
        {
            foreach (var path in _pocketedErrors.Keys)
            {
                errorPaths.Add(path);
            }
        }

        return errorPaths;
    }

    // Gets the paths of the targets that got a variable set, or null when every target got one
    // or nothing is to be completed.
    private static HashSet<CompactPath>? CollectMappedPathsUnsafe(
        ReadOnlySpan<CompositeResultElement> targets,
        ImmutableArray<VariableValues> variableValueSets,
        ResultSelectionSet? resultSelectionSet)
    {
        if (resultSelectionSet is null)
        {
            return null;
        }

        var mappedCount = 0;

        foreach (var variableValues in variableValueSets)
        {
            mappedCount += 1 + variableValues.AdditionalPaths.Length;
        }

        if (mappedCount >= targets.Length)
        {
            return null;
        }

        var mappedPaths = new HashSet<CompactPath>(mappedCount);

        foreach (var variableValues in variableValueSets)
        {
            mappedPaths.Add(variableValues.Path.Detach());

            foreach (var additionalPath in variableValues.AdditionalPaths.AsSpan())
            {
                mappedPaths.Add(additionalPath.Detach());
            }
        }

        return mappedPaths;
    }

    // Completes the targets whose path is not in mappedPaths; null mappedPaths completes nothing.
    // A target in withheldPaths misses a required value, so each field of resultSelectionSet on it
    // without a value reports that the requirement is not available.
    private bool CompleteUnmappedTargetsUnsafe(
        ReadOnlySpan<CompositeResultElement> targets,
        HashSet<CompactPath>? mappedPaths,
        HashSet<CompactPath>? withheldPaths,
        ResultSelectionSet? resultSelectionSet)
    {
        if (mappedPaths is null || resultSelectionSet is null)
        {
            return true;
        }

        // The errors that the completion adds are at the fields it completes, so the paths of the
        // errors reported before it are collected once, and only when there are any.
        var hasCollectedErrorPaths = false;
        HashSet<Path>? errorPaths = null;
        IError? requirementNotAvailable = null;

        foreach (var target in targets)
        {
            if (target.ValueKind is not JsonValueKind.Object)
            {
                continue;
            }

            var targetPath = target.CompactPath;

            if (mappedPaths.Contains(targetPath))
            {
                continue;
            }

            if (withheldPaths?.Contains(targetPath) == true)
            {
                // A target that several selection sets reach reports its errors once.
                mappedPaths.Add(targetPath);
                requirementNotAvailable ??= ErrorHelper.RequirementNotAvailable();

                if (!_valueCompletion.CompleteWithheldTarget(
                    target,
                    resultSelectionSet,
                    requirementNotAvailable,
                    targetPath))
                {
                    _result.Data.Invalidate();
                    return false;
                }

                continue;
            }

            if (!hasCollectedErrorPaths)
            {
                errorPaths = CollectErrorPathsUnsafe();
                hasCollectedErrorPaths = true;
            }

            if (!_valueCompletion.CompleteUnmappedTarget(target, resultSelectionSet, ref errorPaths))
            {
                _result.Data.Invalidate();
                return false;
            }
        }

        return true;
    }

    internal void PocketError(Path path, IError error)
    {
        _pocketedErrors ??= [];
        _pocketedErrors.TryAdd(path, error);
    }

    internal bool HasPocketedErrors
        => _pocketedErrors?.Count > 0;

    internal List<KeyValuePair<Path, IError>> GetPocketedErrorsSnapshot()
        => _pocketedErrors is { Count: > 0 } errors
            ? [.. errors]
            : [];

    internal bool RemovePocketedError(Path path)
        => _pocketedErrors?.Remove(path) ?? false;

    internal void RemovePocketedErrorsInSubtree(Path path)
    {
        if (_pocketedErrors is not { Count: > 0 })
        {
            return;
        }

        List<Path>? pathsToRemove = null;

        foreach (var errorPath in _pocketedErrors.Keys)
        {
            if (PathUtilities.IsPathInSubtree(errorPath, path, includeSelf: true))
            {
                pathsToRemove ??= [];
                pathsToRemove.Add(errorPath);
            }
        }

        if (pathsToRemove is null)
        {
            return;
        }

        foreach (var pathToRemove in pathsToRemove)
        {
            _pocketedErrors.Remove(pathToRemove);
        }
    }

    internal bool TryGetResult(Path path, out CompositeResultElement element)
    {
        element = _result.Data;

        if (path.IsRoot)
        {
            return true;
        }

        var buffer = s_objectPool.Rent(path.Length);
        var segments = buffer.AsSpan(0, path.Length);

        try
        {
            path.CopyTo(segments);

            for (var i = 0; i < segments.Length; i++)
            {
                switch (segments[i])
                {
                    case string fieldName:
                        if (element.ValueKind is not JsonValueKind.Object
                            || !element.TryGetProperty(fieldName, out element))
                        {
                            return false;
                        }

                        break;

                    case int index:
                        if (element.ValueKind is not JsonValueKind.Array
                            || index < 0
                            || element.GetArrayLength() <= index)
                        {
                            return false;
                        }

                        element = element[index];
                        break;

                    default:
                        return false;
                }
            }

            return true;
        }
        finally
        {
            segments.Clear();
            s_objectPool.Return(buffer);
        }
    }

    public void FinalizePocketedErrors()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_lock)
        {
            _valueCompletion.FinalizePocketedErrors(_result.Data);
            _valueCompletion.FinalizeInaccessibleRuntimeTypes(_result.Data);
        }
    }

    public void FinalizeDeniedSelections(PolicyEvaluationResult policyResult)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(policyResult);

        lock (_lock)
        {
            _valueCompletion.FinalizeDeniedSelections(_result.Data, policyResult);
        }
    }

    public void FinalizeFailedPaths()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_lock)
        {
            _valueCompletion.FinalizeFailedPaths();
        }
    }

    private bool SaveSafeResult(
        CompositeResultElement resultData,
        CompactPath path,
        CompactPathSegment additionalPaths,
        SourceResultElement dataElement,
        ErrorTrie? errorTrie,
        ResultSelectionSet resultSelectionSet)
    {
        var additionalTargets = new AdditionalTargets(this, additionalPaths);

        if (additionalTargets.Length > 0 && errorTrie is null && !HasPocketedErrors)
        {
            return SaveSafeResultWithLeafCopy(
                resultData,
                path,
                additionalTargets,
                dataElement,
                resultSelectionSet);
        }

        if (!SaveSafeResult(resultData, path, dataElement, errorTrie, resultSelectionSet))
        {
            return false;
        }

        for (var i = 0; i < additionalTargets.Length; i++)
        {
            if (!SaveSafeResult(resultData, additionalTargets, i, dataElement, errorTrie, resultSelectionSet))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Merges the source data of an entity into the target of <paramref name="resultPath"/> and into
    /// its additional targets. The target is taken from its cursor while the cursor still points to it.
    /// </summary>
    private bool SaveSafeResult(
        CompositeResultElement resultData,
        in EntityResultPath resultPath,
        SourceResultElement dataElement,
        ErrorTrie? errorTrie,
        ResultSelectionSet resultSelectionSet)
    {
        if (resultPath.PathSource is not { IsCurrent: true } source
            || !ReferenceEquals(source.Document, _result))
        {
            return SaveSafeResult(
                resultData,
                resultPath.Path,
                resultPath.AdditionalPaths,
                dataElement,
                errorTrie,
                resultSelectionSet);
        }

        if (resultData.IsNullOrInvalidated)
        {
            return false;
        }

        var primary = source.GetElement(resultPath.PathCursor);
        var additionalTargets = new AdditionalTargets(this, resultPath.AdditionalPaths);

        if (additionalTargets.Length > 0 && errorTrie is null && !HasPocketedErrors)
        {
            return SaveSafeResultWithLeafCopy(
                resultData,
                primary,
                additionalTargets,
                dataElement,
                resultSelectionSet);
        }

        if (!SaveSafeResult(resultData, primary, dataElement, errorTrie, resultSelectionSet))
        {
            return false;
        }

        for (var i = 0; i < additionalTargets.Length; i++)
        {
            if (!SaveSafeResult(resultData, additionalTargets, i, dataElement, errorTrie, resultSelectionSet))
            {
                return false;
            }
        }

        return true;
    }

    private bool SaveSafeResultWithLeafCopy(
        CompositeResultElement resultData,
        CompactPath path,
        AdditionalTargets additionalTargets,
        SourceResultElement dataElement,
        ResultSelectionSet resultSelectionSet)
    {
        if (resultData.IsNullOrInvalidated)
        {
            return false;
        }

        return SaveSafeResultWithLeafCopy(
            resultData,
            path.IsRoot ? resultData : GetStartResult(path),
            additionalTargets,
            dataElement,
            resultSelectionSet);
    }

    /// <summary>
    /// Completes the primary target from the source data and assigns its completed leaf values to
    /// the additional targets by response name. Targets that cannot take the leaf values are
    /// completed from the source data.
    /// </summary>
    private bool SaveSafeResultWithLeafCopy(
        CompositeResultElement resultData,
        CompositeResultElement primary,
        AdditionalTargets additionalTargets,
        SourceResultElement dataElement,
        ResultSelectionSet resultSelectionSet)
    {
        if (resultData.IsNullOrInvalidated)
        {
            return false;
        }

        var errorCount = _errors?.Count ?? 0;

        if (!SaveSafeResult(resultData, primary, dataElement, errorTrie: null, resultSelectionSet))
        {
            return false;
        }

        var leafCount = 0;
        SelectionSet? primarySelectionSet = null;
        _leafRowOffsetEntryCount = 0;

        try
        {
            var canCopy = errorCount == (_errors?.Count ?? 0)
                && !HasPocketedErrors
                && TryCollectLeafValues(primary, dataElement, resultSelectionSet, ref leafCount, out primarySelectionSet);
            var leafValues = _leafValues.AsSpan(0, leafCount);

            for (var i = 0; i < additionalTargets.Length; i++)
            {
                var target = additionalTargets[i];
                Debug.Assert(target.ValueKind is JsonValueKind.Object or JsonValueKind.Null or JsonValueKind.Undefined);

                if (target.IsNullOrInvalidated)
                {
                    continue;
                }

                if (canCopy && TryAssignLeafValues(target, primarySelectionSet!, leafValues))
                {
                    continue;
                }

                if (!SaveSafeResult(resultData, target, dataElement, errorTrie: null, resultSelectionSet))
                {
                    return false;
                }

                // Once an error is pocketed, the remaining targets are completed from the source data.
                canCopy &= !HasPocketedErrors;
            }

            return true;
        }
        finally
        {
            _leafValues.AsSpan(0, leafCount).Clear();
        }
    }

    /// <summary>
    /// Collects the completed values of <paramref name="primary"/> for every property of
    /// <paramref name="dataElement"/>. Returns <c>false</c> when the source data holds a property
    /// that <paramref name="primary"/> does not select, a property that is not a scalar, or a
    /// completed value that is not a leaf; <paramref name="count"/> then still counts the collected
    /// values.
    /// </summary>
    private bool TryCollectLeafValues(
        CompositeResultElement primary,
        SourceResultElement dataElement,
        ResultSelectionSet resultSelectionSet,
        ref int count,
        out SelectionSet? primarySelectionSet)
    {
        primarySelectionSet = null;

        if (resultSelectionSet.HasSourceResponseNameMappings
            || dataElement.ValueKind is not JsonValueKind.Object
            || primary.IsNullOrInvalidated
            || !primary.TryGetObjectContext(out var context)
            || context.SelectionSet is not { Type.Kind: TypeKind.Object } selectionSet)
        {
            return false;
        }

        primarySelectionSet = selectionSet;

        foreach (var property in dataElement.EnumerateObject())
        {
            if (!context.TryGetProperty(property.NameSpan, out var value, out var selection))
            {
                return false;
            }

            if (property.Value.ValueKind is not (JsonValueKind.String
                    or JsonValueKind.Number
                    or JsonValueKind.True
                    or JsonValueKind.False)
                || value.ValueKind is not (JsonValueKind.String
                    or JsonValueKind.Number
                    or JsonValueKind.True
                    or JsonValueKind.False))
            {
                return false;
            }

            if (count == _leafValues.Length)
            {
                Array.Resize(ref _leafValues, Math.Max(8, count * 2));
            }

            _leafValues[count++] = new LeafValue(selection, value);
        }

        return true;
    }

    /// <summary>
    /// Assigns the collected leaf values to the fields of <paramref name="target"/> that have the
    /// same response names. Returns <c>false</c> when a value cannot be assigned; the target may
    /// then hold some of the values and must be completed from the source data.
    /// </summary>
    private bool TryAssignLeafValues(
        CompositeResultElement target,
        SelectionSet primarySelectionSet,
        ReadOnlySpan<LeafValue> leafValues)
    {
        if (!_result.TryGetSelectionSetObject(
            target.Cursor,
            out var startCursor,
            out var selectionSetId,
            out var numberOfRows))
        {
            return false;
        }

        if (selectionSetId == primarySelectionSet.Id)
        {
            foreach (var leafValue in leafValues)
            {
                var offset = CompositeResultDocument.GetValueRowOffset(primarySelectionSet, leafValue.Selection);
                Debug.Assert(offset < numberOfRows);

                if (!_result.TryAssignLeafValue(startCursor + offset, leafValue.Value.Cursor))
                {
                    return false;
                }
            }

            return true;
        }

        if (!TryGetLeafRowOffsets(selectionSetId, leafValues, out var offsets))
        {
            return false;
        }

        for (var i = 0; i < offsets.Length; i++)
        {
            var offset = offsets[i];

            if (offset < 0)
            {
                continue;
            }

            Debug.Assert(offset < numberOfRows);

            if (!_result.TryAssignLeafValue(startCursor + offset, leafValues[i].Value.Cursor))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Resolves the row offsets of the collected leaf values in the selection set with the given
    /// ID, once per selection set and merge call. An offset of <c>-1</c> marks a leaf the selection
    /// set does not select.
    /// </summary>
    /// <returns>
    /// <c>true</c> if the selection set is a concrete object type whose leaves have the enum types
    /// of the collected leaves; otherwise, <c>false</c>.
    /// </returns>
    private bool TryGetLeafRowOffsets(
        int selectionSetId,
        ReadOnlySpan<LeafValue> leafValues,
        out ReadOnlySpan<int> offsets)
    {
        var entryCount = _leafRowOffsetEntryCount;

        for (var i = 0; i < entryCount; i++)
        {
            ref readonly var entry = ref _leafRowOffsetEntries[i];

            if (entry.SelectionSetId == selectionSetId)
            {
                offsets = entry.CanCopy ? _leafRowOffsets.AsSpan(entry.Offset, leafValues.Length) : default;
                return entry.CanCopy;
            }
        }

        var selectionSet = _operation.GetSelectionSetById(selectionSetId);
        var canCopy = selectionSet.Type.Kind is TypeKind.Object;
        var offsetStart = entryCount * leafValues.Length;

        // Every entry, rejected or not, owns the offset segment at its index.
        EnsureLength(ref _leafRowOffsets, offsetStart + leafValues.Length, offsetStart);

        if (canCopy)
        {
            var resolved = _leafRowOffsets.AsSpan(offsetStart, leafValues.Length);

            for (var i = 0; i < leafValues.Length; i++)
            {
                var leafSelection = leafValues[i].Selection;

                if (!selectionSet.TryGetSelection(leafSelection.Utf8ResponseName, out var selection))
                {
                    resolved[i] = -1;
                    continue;
                }

                // A completed enum value is only assigned to a field of the same enum type.
                if (selection.IsEnumValue != leafSelection.IsEnumValue
                    || (selection.IsEnumValue && !ReferenceEquals(selection.NamedType, leafSelection.NamedType)))
                {
                    canCopy = false;
                    break;
                }

                resolved[i] = CompositeResultDocument.GetValueRowOffset(selectionSet, selection);
            }
        }

        EnsureLength(ref _leafRowOffsetEntries, entryCount + 1, entryCount);
        _leafRowOffsetEntries[entryCount] = new LeafRowOffsetEntry(selectionSetId, offsetStart, canCopy);
        _leafRowOffsetEntryCount = entryCount + 1;

        offsets = canCopy ? _leafRowOffsets.AsSpan(offsetStart, leafValues.Length) : default;
        return canCopy;
    }

    private readonly record struct LeafRowOffsetEntry(int SelectionSetId, int Offset, bool CanCopy);

    private bool SaveSafeResult(
        CompositeResultElement resultData,
        CompactPath path,
        SourceResultElement dataElement,
        ErrorTrie? errorTrie,
        ResultSelectionSet resultSelectionSet)
    {
        if (resultData.IsNullOrInvalidated)
        {
            return false;
        }

        var element = path.IsRoot ? resultData : GetStartResult(path);
        return SaveSafeResult(resultData, element, dataElement, errorTrie, resultSelectionSet);
    }

    private bool SaveSafeResult(
        CompositeResultElement resultData,
        CompositeResultElement element,
        SourceResultElement dataElement,
        ErrorTrie? errorTrie,
        ResultSelectionSet resultSelectionSet)
    {
        if (resultData.IsNullOrInvalidated)
        {
            return false;
        }

        Debug.Assert(element.ValueKind is JsonValueKind.Object or JsonValueKind.Null or JsonValueKind.Undefined);

        if (element.IsNullOrInvalidated)
        {
            return true;
        }

        var canExecutionContinue =
            _valueCompletion.BuildResult(
                dataElement,
                element,
                errorTrie,
                resultSelectionSet);

        if (canExecutionContinue)
        {
            return true;
        }

        resultData.Invalidate();
        return false;
    }

    private bool SaveSafeResult(
        CompositeResultElement resultData,
        AdditionalTargets additionalTargets,
        int index,
        SourceResultElement dataElement,
        ErrorTrie? errorTrie,
        ResultSelectionSet resultSelectionSet)
    {
        if (resultData.IsNullOrInvalidated)
        {
            return false;
        }

        return SaveSafeResult(resultData, additionalTargets[index], dataElement, errorTrie, resultSelectionSet);
    }

    public ImmutableArray<VariableValues> CreateVariableValueSets(
        SelectionPath selectionSet,
        IReadOnlyList<ObjectFieldNode> requestVariables,
        ReadOnlySpan<OperationRequirement> requiredData)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(selectionSet);
        ArgumentNullException.ThrowIfNull(requestVariables);

        if (requiredData.Length == 0)
        {
            throw new ArgumentException(
                "The required data span must contain at least one requirement.",
                nameof(requiredData));
        }

        lock (_lock)
        {
            var elements = CollectTargetElementsUnsafe(selectionSet);

            if (elements.IsEmpty)
            {
                return [];
            }

            HashSet<CompactPath>? withheldPaths = null;
            return BuildVariableValueSetsUnsafe(
                elements,
                selectionSet,
                requestVariables,
                requiredData,
                ref withheldPaths);
        }
    }

    /// <summary>
    /// Creates a deduplicated set of variable values across multiple target selection paths.
    /// Elements from all targets are combined and deduplication is applied globally, so that
    /// entities at different target locations that produce identical variable values are merged
    /// into a single <see cref="VariableValues"/> entry via <see cref="VariableValues.AdditionalPaths"/>.
    /// </summary>
    public ImmutableArray<VariableValues> CreateVariableValueSets(
        ReadOnlySpan<SelectionPath> selectionSets,
        IReadOnlyList<ObjectFieldNode> requestVariables,
        ReadOnlySpan<OperationRequirement> requiredData)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(requestVariables);

        if (requiredData.Length == 0)
        {
            throw new ArgumentException(
                "The required data span must contain at least one requirement.",
                nameof(requiredData));
        }

        lock (_lock)
        {
            AssertEqualTargetDepth(selectionSets, requiredData);

            var combinedCount = CollectCombinedElementsUnsafe(selectionSets, ref _collectTargetCombined);

            if (combinedCount == 0)
            {
                return [];
            }

            HashSet<CompactPath>? withheldPaths = null;
            return BuildVariableValueSetsUnsafe(
                _collectTargetCombined.AsSpan(0, combinedCount),
                selectionSets[0],
                requestVariables,
                requiredData,
                ref withheldPaths);
        }
    }

    /// <summary>
    /// Creates the variable value sets of a lookup and fills the targets of entities that the
    /// result already holds at the paths of <paramref name="candidates"/>.
    /// </summary>
    /// <returns>
    /// The variable value sets of the entities that still have to be fetched.
    /// </returns>
    internal ImmutableArray<VariableValues> CreateVariableValueSets(
        ReadOnlySpan<SelectionPath> selectionSets,
        IReadOnlyList<ObjectFieldNode> requestVariables,
        ReadOnlySpan<OperationRequirement> requiredData,
        EntityReuseCandidateList candidates,
        out int reusedCount)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(requestVariables);
        ArgumentNullException.ThrowIfNull(candidates);

        reusedCount = 0;

        if (requiredData.Length == 0)
        {
            throw new ArgumentException(
                "The required data span must contain at least one requirement.",
                nameof(requiredData));
        }

        lock (_lock)
        {
            return CreateVariableValueSetsUnsafe(
                operationId: 0,
                selectionSets,
                requestVariables,
                requiredData,
                candidates,
                resultSelectionSet: null,
                out reusedCount);
        }
    }

    // A non-null resultSelectionSet tracks the targets that get no variable set.
    private ImmutableArray<VariableValues> CreateVariableValueSetsUnsafe(
        int operationId,
        ReadOnlySpan<SelectionPath> selectionSets,
        IReadOnlyList<ObjectFieldNode> requestVariables,
        ReadOnlySpan<OperationRequirement> requiredData,
        EntityReuseCandidateList candidates,
        ResultSelectionSet? resultSelectionSet,
        out int reusedCount)
    {
        reusedCount = 0;
        AssertEqualTargetDepth(selectionSets, requiredData);

        var targetCount = CollectCombinedCursorsUnsafe(selectionSets, ref _reuseTargetCursors);

        if (targetCount == 0)
        {
            return [];
        }

        HashSet<CompactPath>? withheldPaths = null;

        // Entities are only reused while the result has no errors and the requirements
        // read no context roots.
        if (_errors is { Count: > 0 }
            || _pocketedErrors is { Count: > 0 }
            || HasContextRoots(requiredData))
        {
            var allTargets = CreateElementsUnsafe(
                _reuseTargetCursors.AsSpan(0, targetCount),
                ref _collectTargetCombined);
            var allValueSets = BuildVariableValueSetsUnsafe(
                allTargets,
                selectionSets[0],
                requestVariables,
                requiredData,
                ref withheldPaths);

            TrackUnmappedTargetsUnsafe(
                operationId,
                selectionSets,
                CollectMappedPathsUnsafe(allTargets, allValueSets, resultSelectionSet),
                withheldPaths,
                resultSelectionSet);
            return allValueSets;
        }

        var candidateCount = CollectCombinedCursorsUnsafe(candidates.Paths, ref _reuseProducerCursors);

        if (requestVariables.Count == 0
            && TryReuseAllEntitiesUnsafe(
                _reuseTargetCursors.AsSpan(0, targetCount),
                _reuseProducerCursors.AsSpan(0, candidateCount),
                requiredData,
                candidates,
                out reusedCount))
        {
            return [];
        }

        var targets = CreateElementsUnsafe(
            _reuseTargetCursors.AsSpan(0, targetCount),
            ref _collectTargetCombined);
        var producers = CreateElementsUnsafe(
            _reuseProducerCursors.AsSpan(0, candidateCount),
            ref _collectProducerCombined);

        var variableValueSets = BuildVariableValueSetsUnsafe(
            targets,
            selectionSets[0],
            requestVariables,
            requiredData,
            ref withheldPaths);

        // The mapped paths are taken before the reuse compacts the value sets.
        var mappedPaths = CollectMappedPathsUnsafe(targets, variableValueSets, resultSelectionSet);

        if (!variableValueSets.IsEmpty)
        {
            var producerCount = FilterEntityReuseProducersUnsafe(producers, candidates);

            if (producerCount > 0)
            {
                // A producer that misses a required value is not reused, and it is not a target.
                HashSet<CompactPath>? withheldProducerPaths = null;
                var producerValueSets = BuildVariableValueSetsUnsafe(
                    producers[..producerCount],
                    selectionSets[0],
                    requestVariables,
                    requiredData,
                    ref withheldProducerPaths);

                variableValueSets = ReuseEntitiesUnsafe(
                    variableValueSets,
                    producerValueSets,
                    candidates.ResponseNames,
                    out reusedCount);
            }
        }

        TrackUnmappedTargetsUnsafe(operationId, selectionSets, mappedPaths, withheldPaths, resultSelectionSet);
        return variableValueSets;
    }

    private int CollectCombinedElementsUnsafe(
        ReadOnlySpan<SelectionPath> selectionSets,
        ref CompositeResultElement[] buffer)
    {
        var combinedCount = 0;

        foreach (var selectionSet in selectionSets)
        {
            var cursors = CollectTargetCursorsUnsafe(selectionSet);

            if (!cursors.IsEmpty)
            {
                EnsureCapacity(
                    ref buffer,
                    combinedCount + cursors.Length,
                    combinedCount);
                CreateElements(cursors, buffer.AsSpan(combinedCount));
                combinedCount += cursors.Length;
            }
        }

        return combinedCount;
    }

    /// <summary>
    /// Collects the cursors of the elements at every selection set into <paramref name="buffer"/>,
    /// in selection set order.
    /// </summary>
    /// <returns>
    /// The number of collected cursors.
    /// </returns>
    private int CollectCombinedCursorsUnsafe(
        ReadOnlySpan<SelectionPath> selectionSets,
        ref int[] buffer)
    {
        var combinedCount = 0;

        foreach (var selectionSet in selectionSets)
        {
            var cursors = CollectTargetCursorsUnsafe(selectionSet);

            if (!cursors.IsEmpty)
            {
                EnsureLength(ref buffer, combinedCount + cursors.Length, combinedCount);
                cursors.CopyTo(buffer.AsSpan(combinedCount));
                combinedCount += cursors.Length;
            }
        }

        return combinedCount;
    }

    /// <summary>
    /// Creates the elements at <paramref name="cursors"/> in <paramref name="buffer"/>.
    /// </summary>
    private Span<CompositeResultElement> CreateElementsUnsafe(
        ReadOnlySpan<int> cursors,
        ref CompositeResultElement[] buffer)
    {
        EnsureCapacity(ref buffer, cursors.Length, 0);
        var elements = buffer.AsSpan(0, cursors.Length);
        CreateElements(cursors, elements);
        return elements;
    }

    // Moves the candidate entities that hold a leaf value for every reused field and a key that is
    // not all null to the front of the producers.
    private static int FilterEntityReuseProducersUnsafe(
        Span<CompositeResultElement> producers,
        EntityReuseCandidateList candidates)
    {
        var producerCount = 0;

        for (var i = 0; i < producers.Length; i++)
        {
            if (HoldsLeafValuesUnsafe(producers[i], candidates.ResponseNames)
                && HasNonNullKeyValueUnsafe(producers[i], candidates.KeyResponseNames))
            {
                producers[producerCount++] = producers[i];
            }
        }

        return producerCount;
    }

    /// <summary>
    /// Fills every target that has a key from the producer with the same raw key values.
    /// The targets and the producers are cursors into the result.
    /// </summary>
    /// <returns>
    /// <c>true</c> if every target was filled or has no key; otherwise, <c>false</c> and the
    /// result is unchanged.
    /// </returns>
    private bool TryReuseAllEntitiesUnsafe(
        ReadOnlySpan<int> targets,
        ReadOnlySpan<int> producers,
        ReadOnlySpan<OperationRequirement> requiredData,
        EntityReuseCandidateList candidates,
        out int reusedCount)
    {
        reusedCount = 0;
        var layouts = candidates.Layouts;

        if (producers.IsEmpty || layouts.IsEmpty || requiredData.Length > MaxRawKeyRequirements)
        {
            return false;
        }

        Span<bool> nonNullKeys = stackalloc bool[MaxRawKeyRequirements];

        for (var i = 0; i < requiredData.Length; i++)
        {
            nonNullKeys[i] = requiredData[i].Type.Kind is SyntaxKind.NonNullType;
        }

        nonNullKeys = nonNullKeys[..requiredData.Length];

        var result = _result;
        var producerTable = _variableDedupTable;
        producerTable.Initialize(producers.Length);
        var producerCount = 0;

        // The reused field rows of the producers, fieldCount rows per producer. Every layout has
        // one row offset per reused field.
        var fieldCount = layouts[0].FieldRowOffsets.Length;
        EnsureLength(ref _reuseProducerRows, producers.Length * fieldCount);

        // The keys of the producers are kept back to back at the start of the key buffer; the
        // key of a target is written after them and compared in place.
        var producerKeysLength = 0;

        // Only entities that hold a leaf value for every reused field and a key that is not
        // all null can produce. The first producer of a key wins.
        foreach (var producer in producers)
        {
            var producerCursor = new CompositeResultDocument.Cursor(producer);

            if (result.IsNullOrInvalidated(producerCursor))
            {
                continue;
            }

            if (!result.TryGetSelectionSetObject(
                producerCursor,
                out var startCursor,
                out var selectionSetId,
                out var numberOfRows))
            {
                return false;
            }

            var layoutIndex = IndexOfLayout(layouts, selectionSetId);

            if (layoutIndex < 0)
            {
                return false;
            }

            var layout = layouts[layoutIndex];
            Debug.Assert(numberOfRows > layout.MaxRowOffset);

            var fieldRows = _reuseProducerRows.AsSpan(producerCount * fieldCount, fieldCount);

            switch (GetLeafValuesStateUnsafe(startCursor, layout.FieldRowOffsets, fieldRows))
            {
                case LeafValueState.NotALeaf:
                    continue;

                case LeafValueState.Unsupported:
                    return false;
            }

            if (!TryWriteRawKeyUnsafe(
                startCursor,
                layout.KeyRowOffsets,
                nonNullKeys,
                producerKeysLength,
                out var keyLength,
                out var hasKey,
                out var hasNonNullKeyValue))
            {
                return false;
            }

            if (!hasKey || !hasNonNullKeyValue)
            {
                continue;
            }

            var hash = GetRawKeyHashCode(_reuseKeys.AsSpan(producerKeysLength, keyLength));

            if (producerTable.TryGet(_reuseKeys, hash, producerKeysLength, keyLength, out _))
            {
                continue;
            }

            producerTable.Add(hash, producerCount++, producerKeysLength, keyLength);
            producerKeysLength += keyLength;
        }

        if (producerCount == 0)
        {
            return false;
        }

        EnsureLength(ref _reuseTargetObjects, targets.Length);
        EnsureLength(ref _reuseMatches, targets.Length);

        var targetObjects = _reuseTargetObjects.AsSpan(0, targets.Length);
        var matches = _reuseMatches.AsSpan(0, targets.Length);

        // Every target with a key must have a producer before anything is written.
        if (!result.TryGetSelectionSetObjects(targets, targetObjects)
            || !(HasSingleKey(layouts, nonNullKeys)
                ? TryFindProducersBySingleKeyUnsafe(targetObjects, matches, layouts, nonNullKeys[0], producerKeysLength)
                : TryFindProducersUnsafe(targetObjects, matches, layouts, nonNullKeys, producerKeysLength)))
        {
            return false;
        }

        EnsureLength(ref _reuseProducerHits, producerCount);
        var producerHits = _reuseProducerHits.AsSpan(0, producerCount);
        producerHits.Clear();

        ReadOnlySpan<CompositeResultDocument.DbRow> producerRows = _reuseProducerRows;
        ReadOnlySpan<int> fieldRowOffsets = default;
        var layoutSelectionSetId = -1;

        for (var i = 0; i < matches.Length; i++)
        {
            var producerIndex = matches[i];

            if (producerIndex < 0)
            {
                continue;
            }

            if (!producerHits[producerIndex])
            {
                producerHits[producerIndex] = true;
                reusedCount++;
            }

            ref readonly var target = ref targetObjects[i];

            if (target.IsInvalidated)
            {
                continue;
            }

            // The layout of the previous target applies while the selection set is the same.
            if (target.SelectionSetId != layoutSelectionSetId)
            {
                layoutSelectionSetId = target.SelectionSetId;
                fieldRowOffsets = layouts[IndexOfLayout(layouts, layoutSelectionSetId)].FieldRowOffsets;
            }

            var fieldRows = producerRows.Slice(producerIndex * fieldCount, fieldCount);

            for (var j = 0; j < fieldRowOffsets.Length; j++)
            {
                result.AssignLeafValue(target.StartCursor + fieldRowOffsets[j], fieldRows[j]);
            }
        }

        return true;
    }

    /// <summary>
    /// Writes the index of the producer with the same key to <paramref name="matches"/> for every
    /// target, or <c>-1</c> for a target without a key. The producer keys are the first
    /// <paramref name="producerKeysLength"/> bytes of the key buffer.
    /// </summary>
    /// <returns>
    /// <c>false</c> if a target has no layout, a key that cannot be compared or no producer;
    /// otherwise, <c>true</c>.
    /// </returns>
    private bool TryFindProducersUnsafe(
        ReadOnlySpan<CompositeResultDocument.SelectionSetObject> targets,
        Span<int> matches,
        ReadOnlySpan<EntityReuseLayout> layouts,
        ReadOnlySpan<bool> nonNullKeys,
        int producerKeysLength)
    {
        var producerTable = _variableDedupTable;
        ReadOnlySpan<int> keyRowOffsets = default;
        var layoutSelectionSetId = -1;

        for (var i = 0; i < targets.Length; i++)
        {
            ref readonly var target = ref targets[i];

            // The layout of the previous target applies while the selection set is the same.
            if (target.SelectionSetId != layoutSelectionSetId)
            {
                var layoutIndex = IndexOfLayout(layouts, target.SelectionSetId);

                if (layoutIndex < 0)
                {
                    return false;
                }

                layoutSelectionSetId = target.SelectionSetId;
                keyRowOffsets = layouts[layoutIndex].KeyRowOffsets;
            }

            if (!TryWriteRawKeyUnsafe(
                target.StartCursor,
                keyRowOffsets,
                nonNullKeys,
                producerKeysLength,
                out var keyLength,
                out var hasKey,
                out _))
            {
                return false;
            }

            if (!hasKey)
            {
                matches[i] = -1;
                continue;
            }

            var hash = GetRawKeyHashCode(_reuseKeys.AsSpan(producerKeysLength, keyLength));

            if (!producerTable.TryGet(_reuseKeys, hash, producerKeysLength, keyLength, out matches[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Does what <see cref="TryFindProducersUnsafe"/> does for entities that one key value identifies.
    /// </summary>
    private bool TryFindProducersBySingleKeyUnsafe(
        ReadOnlySpan<CompositeResultDocument.SelectionSetObject> targets,
        Span<int> matches,
        ReadOnlySpan<EntityReuseLayout> layouts,
        bool nonNullKey,
        int producerKeysLength)
    {
        const int prefixLength = sizeof(byte) + sizeof(int);
        var result = _result;
        var producerTable = _variableDedupTable;
        var keys = _reuseKeys;
        var layoutSelectionSetId = -1;
        var keyRowOffset = 0;

        for (var i = 0; i < targets.Length; i++)
        {
            ref readonly var target = ref targets[i];

            // The layout of the previous target applies while the selection set is the same.
            if (target.SelectionSetId != layoutSelectionSetId)
            {
                var layoutIndex = IndexOfLayout(layouts, target.SelectionSetId);

                if (layoutIndex < 0)
                {
                    return false;
                }

                layoutSelectionSetId = target.SelectionSetId;
                keyRowOffset = layouts[layoutIndex].KeyRowOffsets[0];
            }

            if (!result.TryGetRawLeafValue(target.StartCursor + keyRowOffset, out var tokenType, out var value))
            {
                return false;
            }

            if (tokenType is ElementTokenType.None || (tokenType is ElementTokenType.Null && nonNullKey))
            {
                matches[i] = -1;
                continue;
            }

            var keyLength = prefixLength + value.Length;

            if (producerKeysLength + keyLength > keys.Length)
            {
                EnsureLength(ref _reuseKeys, Math.Max((producerKeysLength + keyLength) * 2, 256), producerKeysLength);
                keys = _reuseKeys;
            }

            var key = keys.AsSpan(producerKeysLength, keyLength);
            key[0] = (byte)tokenType;
            BinaryPrimitives.WriteInt32LittleEndian(key[sizeof(byte)..], value.Length);
            value.CopyTo(key[prefixLength..]);

            if (!producerTable.TryGet(keys, GetRawKeyHashCode(key), producerKeysLength, keyLength, out matches[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Determines whether one key value identifies the entities of every layout.
    /// </summary>
    private static bool HasSingleKey(ReadOnlySpan<EntityReuseLayout> layouts, ReadOnlySpan<bool> nonNullKeys)
    {
        if (nonNullKeys.Length != 1)
        {
            return false;
        }

        foreach (var layout in layouts)
        {
            if (layout.KeyRowOffsets.Length != 1)
            {
                return false;
            }
        }

        return true;
    }

    // Hashes a raw key of the key buffer. Equal keys have equal hash codes.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetRawKeyHashCode(ReadOnlySpan<byte> key)
        => (int)(XxHash3.HashToUInt64(key) & 0x7FFFFFFF);

    /// <summary>
    /// Gets the index of the layout of a selection set, or <c>-1</c> if the selection set has no layout.
    /// </summary>
    private static int IndexOfLayout(ReadOnlySpan<EntityReuseLayout> layouts, int selectionSetId)
    {
        for (var i = 0; i < layouts.Length; i++)
        {
            if (layouts[i].SelectionSetId == selectionSetId)
            {
                return i;
            }
        }

        return -1;
    }

    // Classifies the reused fields of an entity: the state of the first field that cannot be
    // assigned, or Assignable when every field can, in which case rows holds the field rows.
    private LeafValueState GetLeafValuesStateUnsafe(
        CompositeResultDocument.Cursor startCursor,
        ReadOnlySpan<int> fieldRowOffsets,
        Span<CompositeResultDocument.DbRow> rows)
    {
        for (var i = 0; i < fieldRowOffsets.Length; i++)
        {
            var state = _result.GetLeafValueState(startCursor + fieldRowOffsets[i], out rows[i]);

            if (state is not LeafValueState.Assignable)
            {
                return state;
            }
        }

        return LeafValueState.Assignable;
    }

    /// <summary>
    /// Writes the entity's raw identity key and reports its byte length.
    /// <paramref name="hasKey"/> is <c>false</c> when a key is unset or null for a non-null
    /// requirement, and <paramref name="hasNonNullKeyValue"/> is <c>true</c> when at least one
    /// key is neither unset nor null.
    /// </summary>
    /// <returns>
    /// <c>true</c> if every key value can be compared by its raw bytes; otherwise, <c>false</c>.
    /// </returns>
    private bool TryWriteRawKeyUnsafe(
        CompositeResultDocument.Cursor startCursor,
        ReadOnlySpan<int> keyRowOffsets,
        ReadOnlySpan<bool> nonNullKeys,
        int start,
        out int length,
        out bool hasKey,
        out bool hasNonNullKeyValue)
    {
        const int prefixLength = sizeof(byte) + sizeof(int);
        var position = start;
        length = 0;
        hasKey = true;
        hasNonNullKeyValue = false;

        for (var i = 0; i < keyRowOffsets.Length; i++)
        {
            if (!_result.TryGetRawLeafValue(startCursor + keyRowOffsets[i], out var tokenType, out var value))
            {
                return false;
            }

            if (tokenType is ElementTokenType.None || (tokenType is ElementTokenType.Null && nonNullKeys[i]))
            {
                hasKey = false;
                return true;
            }

            hasNonNullKeyValue |= tokenType is not ElementTokenType.Null;

            var end = position + prefixLength + value.Length;

            if (end > _reuseKeys.Length)
            {
                EnsureLength(ref _reuseKeys, Math.Max(end * 2, 256), position);
            }

            var span = _reuseKeys.AsSpan(position, prefixLength + value.Length);
            span[0] = (byte)tokenType;
            BinaryPrimitives.WriteInt32LittleEndian(span[sizeof(byte)..], value.Length);
            value.CopyTo(span[prefixLength..]);
            position = end;
        }

        length = position - start;
        return true;
    }

    private static void EnsureLength<T>(ref T[] buffer, int required)
    {
        if (required > buffer.Length)
        {
            ReturnPooled(ref buffer);
            buffer = ArrayPool<T>.Shared.Rent(required);
        }
    }

    private static void EnsureLength<T>(ref T[] buffer, int required, int preservedCount)
    {
        if (required > buffer.Length)
        {
            var grown = ArrayPool<T>.Shared.Rent(required);
            buffer.AsSpan(0, preservedCount).CopyTo(grown);
            ReturnPooled(ref buffer);
            buffer = grown;
        }
    }

    private static void ReturnPooled<T>(ref T[] buffer)
    {
        if (buffer.Length > 0)
        {
            ArrayPool<T>.Shared.Return(buffer, clearArray: true);
            buffer = [];
        }
    }

    private ImmutableArray<VariableValues> ReuseEntitiesUnsafe(
        ImmutableArray<VariableValues> variableValueSets,
        ImmutableArray<VariableValues> producerValueSets,
        ReadOnlySpan<string> responseNames,
        out int reusedCount)
    {
        reusedCount = 0;

        if (producerValueSets.IsEmpty)
        {
            return variableValueSets;
        }

        // Both value set arrays were leased by this lookup and are not visible to any caller yet,
        // so the remaining value sets are compacted in place.
        var entries = ImmutableCollectionsMarshal.AsArray(variableValueSets)!;
        var remainingCount = 0;

        for (var i = 0; i < entries.Length; i++)
        {
            var variableValues = entries[i];

            if (TryFindProducerUnsafe(producerValueSets, variableValues.Values, out var producerPath)
                && TryFillTargetsUnsafe(variableValues, GetStartResult(producerPath), responseNames))
            {
                reusedCount++;
                continue;
            }

            entries[remainingCount++] = variableValues;
        }

        ReturnVariableValueArrayUnsafe(ImmutableCollectionsMarshal.AsArray(producerValueSets)!);

        if (reusedCount == 0)
        {
            return variableValueSets;
        }

        if (remainingCount == 0)
        {
            ReturnVariableValueArrayUnsafe(entries);
            return [];
        }

        var remaining = RentVariableValueArrayUnsafe(remainingCount);
        entries.AsSpan(0, remainingCount).CopyTo(remaining);
        ReturnVariableValueArrayUnsafe(entries);
        return ImmutableCollectionsMarshal.AsImmutableArray(remaining);
    }

    // Caller must pass the value sets of the last build, which the dedup table indexes.
    private bool TryFindProducerUnsafe(
        ImmutableArray<VariableValues> producerValueSets,
        JsonSegment values,
        out CompactPath producerPath)
    {
        if (producerValueSets.Length <= MaxLinearProducerScanLength)
        {
            foreach (var producer in producerValueSets)
            {
                if (producer.Values.Equals(values))
                {
                    producerPath = producer.Path;
                    return true;
                }
            }
        }
        else if (_variableDedupTable.TryGet(producerValueSets, values, out var index))
        {
            producerPath = producerValueSets[index].Path;
            return true;
        }

        producerPath = default;
        return false;
    }

    private bool TryFillTargetsUnsafe(
        VariableValues variableValues,
        CompositeResultElement producer,
        ReadOnlySpan<string> responseNames)
    {
        if (!TryFillTargetUnsafe(GetStartResult(variableValues.Path), producer, responseNames))
        {
            return false;
        }

        var additionalTargets = new AdditionalTargets(this, variableValues.AdditionalPaths);

        for (var i = 0; i < additionalTargets.Length; i++)
        {
            if (!TryFillTargetUnsafe(additionalTargets[i], producer, responseNames))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryFillTargetUnsafe(
        CompositeResultElement target,
        CompositeResultElement producer,
        ReadOnlySpan<string> responseNames)
    {
        if (target.IsNullOrInvalidated)
        {
            return true;
        }

        foreach (var responseName in responseNames)
        {
            if (!target.TryGetProperty(responseName, out var targetValue)
                || !producer.TryGetProperty(responseName, out var producerValue)
                || !targetValue.TrySetLeafValue(producerValue))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HoldsLeafValuesUnsafe(CompositeResultElement element, ReadOnlySpan<string> responseNames)
    {
        if (element.IsNullOrInvalidated)
        {
            return false;
        }

        foreach (var responseName in responseNames)
        {
            if (!element.TryGetProperty(responseName, out var value)
                || value.IsInvalidated
                || value.ValueKind is not (JsonValueKind.String
                    or JsonValueKind.Number
                    or JsonValueKind.True
                    or JsonValueKind.False))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasNonNullKeyValueUnsafe(CompositeResultElement element, ReadOnlySpan<string> keyResponseNames)
    {
        foreach (var responseName in keyResponseNames)
        {
            if (element.TryGetProperty(responseName, out var value)
                && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                return true;
            }
        }

        return false;
    }

    internal ImmutableArray<VariableValues> CreateVariableValueSetsFromSnapshot(
        ImmutableArray<VariableValues> importedEntries,
        HashSet<string> importedKeys,
        IReadOnlyList<ObjectFieldNode> requestVariables,
        ReadOnlySpan<OperationRequirement> requiredData)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(importedKeys);
        ArgumentNullException.ThrowIfNull(requestVariables);

        if (requiredData.Length == 0)
        {
            throw new ArgumentException(
                "The required data span must contain at least one requirement.",
                nameof(requiredData));
        }

        if (importedEntries.IsDefaultOrEmpty)
        {
            return [];
        }

        foreach (var requirement in requiredData)
        {
            if (!importedKeys.Contains(requirement.Key))
            {
                throw new InvalidOperationException(
                    "A deferred incremental plan fetch references a requirement that was not imported.");
            }
        }

        lock (_lock)
        {
            return BuildVariableValueSetsFromSnapshotUnsafe(importedEntries, requestVariables, requiredData);
        }
    }

    private ReadOnlySpan<CompositeResultElement> CollectTargetElementsUnsafe(SelectionPath selectionSet)
    {
        var cursors = CollectTargetCursorsUnsafe(selectionSet);
        EnsureCapacity(ref _collectTargetA, cursors.Length, 0);
        var elements = _collectTargetA.AsSpan(0, cursors.Length);
        CreateElements(cursors, elements);
        return elements;
    }

    private void CreateElements(ReadOnlySpan<int> cursors, Span<CompositeResultElement> elements)
    {
        var result = _result;

        for (var i = 0; i < cursors.Length; i++)
        {
            elements[i] = new CompositeResultElement(result, new CompositeResultDocument.Cursor(cursors[i]));
        }
    }

    private ReadOnlySpan<int> CollectTargetCursorsUnsafe(SelectionPath selectionSet)
    {
        PrepareCollectMemoUnsafe();

        // A field path continues from the elements of its longest prefix that an earlier walk
        // reached while the shape of the result was the same.
        var memoDepth = GetMemoizableDepth(selectionSet);
        var node = 0;
        var depth = 0;

        while (depth < memoDepth)
        {
            var child = FindCollectMemoChild(node, selectionSet[depth].Name);

            if (child == 0)
            {
                break;
            }

            node = child;
            depth++;
        }

        if (depth > 0 && depth == selectionSet.Length)
        {
            var entry = _collectMemoNodes[node];
            return _collectMemoCursors.AsSpan(entry.Start, entry.Length);
        }

        return WalkTargetCursorsUnsafe(selectionSet, depth, node, memoDepth);
    }

    // Forgets the kept elements when the result document or its shape changed.
    private void PrepareCollectMemoUnsafe()
    {
        var result = _result;
        var shapeVersion = result.ShapeVersion;

        if (ReferenceEquals(_collectMemoDocument, result) && _collectMemoShapeVersion == shapeVersion)
        {
            return;
        }

        _collectMemoDocument = result;
        _collectMemoShapeVersion = shapeVersion;

        if (_collectMemoNodes.Length == 0)
        {
            _collectMemoNodes = new CollectMemoNode[16];
        }

        // Clears the earlier walks so no field names stay referenced past the live nodes;
        // the first node is the root path, which has no kept elements.
        _collectMemoNodes.AsSpan(0, Math.Max(_collectMemoNodeCount, 1)).Clear();
        _collectMemoNodeCount = 1;
        _collectMemoCursorCount = 0;
    }

    // Gets the number of leading field segments before the first type condition.
    private static int GetMemoizableDepth(SelectionPath selectionSet)
    {
        for (var i = 0; i < selectionSet.Length; i++)
        {
            if (selectionSet[i].Kind is not SelectionPathSegmentKind.Field)
            {
                return i;
            }
        }

        return selectionSet.Length;
    }

    private int FindCollectMemoChild(int parent, string fieldName)
    {
        var nodes = _collectMemoNodes;
        var child = nodes[parent].FirstChild;

        while (child != 0)
        {
            if (string.Equals(nodes[child].FieldName, fieldName, StringComparison.Ordinal))
            {
                return child;
            }

            child = nodes[child].NextSibling;
        }

        return 0;
    }

    private int AddCollectMemoNode(int parent, string fieldName, ReadOnlySpan<int> cursors)
    {
        var index = _collectMemoNodeCount;

        if (index == _collectMemoNodes.Length)
        {
            Array.Resize(ref _collectMemoNodes, index * 2);
        }

        var start = _collectMemoCursorCount;
        EnsureLength(ref _collectMemoCursors, start + cursors.Length, start);
        cursors.CopyTo(_collectMemoCursors.AsSpan(start));

        ref var parentNode = ref _collectMemoNodes[parent];
        _collectMemoNodes[index] = new CollectMemoNode(fieldName, parentNode.FirstChild, start, cursors.Length);
        parentNode.FirstChild = index;

        _collectMemoNodeCount = index + 1;
        _collectMemoCursorCount = start + cursors.Length;
        return index;
    }

    // The cursors of the elements a field path from the root reached, kept at Start in the memo
    // cursor buffer. The children of a node extend its path by one field.
    private struct CollectMemoNode(string fieldName, int nextSibling, int start, int length)
    {
        public readonly string FieldName = fieldName;
        public readonly int NextSibling = nextSibling;
        public readonly int Start = start;
        public readonly int Length = length;
        public int FirstChild;
    }

    private ReadOnlySpan<int> WalkTargetCursorsUnsafe(
        SelectionPath selectionSet,
        int startDepth,
        int memoNode,
        int memoDepth)
    {
        int count;

        if (startDepth == 0)
        {
            _collectCursorsA[0] = _result.Data.Cursor.Value;
            count = 1;
        }
        else
        {
            var entry = _collectMemoNodes[memoNode];

            if (entry.Length == 0)
            {
                return [];
            }

            EnsureLength(ref _collectCursorsA, entry.Length);
            _collectMemoCursors.AsSpan(entry.Start, entry.Length).CopyTo(_collectCursorsA);
            count = entry.Length;
        }

        for (var i = startDepth; i < selectionSet.Length; i++)
        {
            var segment = selectionSet[i];
            var current = _collectCursorsA.AsSpan(0, count);
            var nextCount = 0;

            if (segment.Kind is SelectionPathSegmentKind.InlineFragment)
            {
                AppendTypeConditionMatchesUnsafe(segment.Name, current, ref _collectCursorsB, ref nextCount);
            }
            else if (segment.Kind is SelectionPathSegmentKind.Field)
            {
                AppendFieldValuesUnsafe(selectionSet, i, current, ref _collectCursorsB, ref nextCount);
            }

            (_collectCursorsA, _collectCursorsB) = (_collectCursorsB, _collectCursorsA);
            count = nextCount;

            if (i < memoDepth)
            {
                memoNode = AddCollectMemoNode(memoNode, segment.Name, _collectCursorsA.AsSpan(0, count));
            }

            if (count == 0)
            {
                return [];
            }
        }

        return _collectCursorsA.AsSpan(0, count);
    }

    private void AppendTypeConditionMatchesUnsafe(
        string typeName,
        ReadOnlySpan<int> current,
        ref int[] next,
        ref int nextCount)
    {
        IOutputTypeDefinition? segmentType = null;

        foreach (var cursor in current)
        {
            var element = new CompositeResultElement(_result, new CompositeResultDocument.Cursor(cursor));

            if (!element.TryGetProperty(IntrospectionFieldNames.TypeNameSpan, out var value)
                || value.ValueKind is not JsonValueKind.String)
            {
                continue;
            }

            // Fast path: the runtime __typename equals the type condition exactly.
            if (value.TextEqualsHelper(typeName, isPropertyName: false))
            {
                AddToBuffer(ref next, ref nextCount, cursor);
                continue;
            }

            // The type condition names an abstract type; accept elements whose
            // runtime type is a subtype of it.
            segmentType ??= _schema.Types.GetType<IOutputTypeDefinition>(typeName);

            if (segmentType.IsAssignableFrom(element.AssertSelectionSet().Type))
            {
                AddToBuffer(ref next, ref nextCount, cursor);
            }
        }
    }

    private void AppendFieldValuesUnsafe(
        SelectionPath selectionSet,
        int segmentIndex,
        ReadOnlySpan<int> current,
        ref int[] next,
        ref int nextCount)
    {
        var fieldName = selectionSet[segmentIndex].Name;
        var lookupMemo = default(PropertyLookupMemo);
        var index = 0;

        while (true)
        {
            index = _result.AppendFieldValues(current, index, fieldName, ref lookupMemo, ref next, ref nextCount);

            if (index == current.Length)
            {
                return;
            }

            // The object has no selection set or its field holds a leaf value.
            var element = new CompositeResultElement(_result, new CompositeResultDocument.Cursor(current[index++]));

            if (!element.TryGetProperty(fieldName, ref lookupMemo, out var value))
            {
                continue;
            }

            var valueKind = value.ValueKind;

            if (valueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                continue;
            }

            if (valueKind is JsonValueKind.Array)
            {
                AppendUnrolledListsUnsafe(value, ref next, ref nextCount);
                continue;
            }

            if (valueKind is JsonValueKind.Object)
            {
                AddToBuffer(ref next, ref nextCount, value.Cursor.Value);
                continue;
            }

            throw ThrowHelper.InvalidTargetValueKind(
                selectionSet.Slice(segmentIndex + 1),
                value.Path,
                valueKind);
        }
    }

    public ImmutableArray<CompactPath> GetResultPaths(SelectionPath selectionSet)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(selectionSet);

        lock (_lock)
        {
            if (selectionSet.IsRoot)
            {
                return [CompactPath.Root];
            }

            var elements = CollectTargetElementsUnsafe(selectionSet);

            if (elements.IsEmpty)
            {
                return [];
            }

            var paths = ImmutableArray.CreateBuilder<CompactPath>(elements.Length);

            foreach (var element in elements)
            {
                paths.Add(element.CompactPath);
            }

            return paths.MoveToImmutable();
        }
    }

    private ImmutableArray<VariableValues> BuildVariableValueSetsFromSnapshotUnsafe(
        ImmutableArray<VariableValues> importedEntries,
        IReadOnlyList<ObjectFieldNode> requestVariables,
        ReadOnlySpan<OperationRequirement> requiredData)
    {
        _variableDedupTable.Initialize(importedEntries.Length);

        VariableValues[]? variableValueSets = null;
        var additionalPaths = new AdditionalPathAccumulator(importedEntries.Length);
        var nextIndex = 0;
        var forwardedVariables = SerializeForwardedVariablesUnsafe(requestVariables, importedEntries.Length);

        foreach (var importedEntry in importedEntries)
        {
            if (importedEntry.IsEmpty)
            {
                continue;
            }

            _jsonWriter.Reset(GetVariableWriter());
            var startPosition = _variableWriter.Position;
            _jsonWriter.WriteStartObject();
            WriteForwardedVariablesUnsafe(requestVariables, forwardedVariables);

            if (!TryWriteRequestedRequirementValuesUnsafe(importedEntry.Values, requiredData))
            {
                _variableWriter.ResetTo(startPosition);
                continue;
            }

            _jsonWriter.WriteEndObject();

            var entry = TryCreateVariableValuesUnsafe(
                importedEntry.Path,
                startPosition,
                ref additionalPaths,
                nextIndex,
                out var dedupIndex);

            if (entry is null)
            {
                additionalPaths.AddRange(dedupIndex, importedEntry.AdditionalPaths.AsSpan());
                continue;
            }

            variableValueSets ??= s_variableValuePool.Rent(importedEntries.Length);
            variableValueSets[nextIndex] = entry.Value;
            additionalPaths.AddRange(nextIndex, importedEntry.AdditionalPaths.AsSpan());
            nextIndex++;
        }

        return FinalizeVariableValueSetsUnsafe(variableValueSets, ref additionalPaths, nextIndex);
    }

    // Adds the path of each element that misses a required value to withheldPaths.
    private ImmutableArray<VariableValues> BuildVariableValueSetsUnsafe(
        ReadOnlySpan<CompositeResultElement> elements,
        SelectionPath targetPath,
        IReadOnlyList<ObjectFieldNode> requestVariables,
        ReadOnlySpan<OperationRequirement> requiredData,
        ref HashSet<CompactPath>? withheldPaths)
    {
        _variableDedupTable.Initialize(elements.Length);
        PooledArrayWriter? buffer = null;
        var targetPathLength = targetPath.Length;
        var anchorSegmentCount = CountRequirementAnchorSegments(requiredData, targetPathLength);
        var hasContextRoots = HasContextRoots(requiredData);

        // The fast paths map requirements from the target elements, so requirements
        // anchored below the target or reading from context roots take the general path.
        if (requestVariables.Count == 0 && anchorSegmentCount == 0 && !hasContextRoots)
        {
            var fastPathResult = requiredData.Length switch
            {
                1 => BuildVariableValueSetsSingleRequirementUnsafe(
                    elements,
                    requiredData[0],
                    ref withheldPaths),

                2 => BuildVariableValueSetsTwoRequirementsUnsafe(
                    elements,
                    requiredData[0],
                    requiredData[1],
                    ref withheldPaths),

                3 => BuildVariableValueSetsThreeRequirementsUnsafe(
                    elements,
                    requiredData[0],
                    requiredData[1],
                    requiredData[2],
                    ref withheldPaths),
                _ => default
            };

            if (!fastPathResult.IsDefault)
            {
                if (buffer is not null)
                {
                    lock (_lock)
                    {
                        _memory.Add(buffer);
                    }
                }

                return fastPathResult;
            }
        }

        VariableValues[]? variableValueSets = null;
        var additionalPaths = new AdditionalPathAccumulator(elements.Length);
        var nextIndex = 0;
        var forwardedVariables = SerializeForwardedVariablesUnsafe(requestVariables, elements.Length);
        var anchorSegments = RentRequirementAnchorSegments(requiredData, targetPathLength, anchorSegmentCount);
        var contextRootResolvers = hasContextRoots
            ? CreateContextRootResolvers(requiredData, targetPath)
            : null;

        foreach (var result in elements)
        {
            variableValueSets ??= s_variableValuePool.Rent(elements.Length);

            _jsonWriter.Reset(GetVariableWriter());
            var startPosition = _variableWriter.Position;
            _jsonWriter.WriteStartObject();
            WriteForwardedVariablesUnsafe(requestVariables, forwardedVariables);

            var mapResult = MapRequirementsUnsafe(
                result,
                requiredData,
                targetPathLength,
                anchorSegments,
                contextRootResolvers,
                _jsonWriter);

            if (mapResult is not RequirementMapResult.Mapped)
            {
                _variableWriter.ResetTo(startPosition);
                AddWithheldPath(mapResult, result, ref withheldPaths);
                continue;
            }

            _jsonWriter.WriteEndObject();

            var entry = TryCreateVariableValuesUnsafe(
                result, startPosition, ref additionalPaths, nextIndex);

            if (entry is null)
            {
                continue;
            }

            variableValueSets[nextIndex++] = entry.Value;
        }

        if (anchorSegmentCount > 0)
        {
            ArrayPool<RequirementAnchorSegment>.Shared.Return(anchorSegments, clearArray: true);
        }

        if (buffer is not null)
        {
            lock (_lock)
            {
                _memory.Add(buffer);
            }
        }

        return FinalizeVariableValueSetsUnsafe(variableValueSets, ref additionalPaths, nextIndex);
    }

    /// <summary>
    /// Maps the requirements of <paramref name="result"/> as properties to <paramref name="writer"/>, or only
    /// classifies them when <paramref name="writer"/> is <c>null</c>. Requirements after a missing value are only
    /// classified, and a requirement that is not applicable ends the mapping.
    /// </summary>
    private RequirementMapResult MapRequirementsUnsafe(
        CompositeResultElement result,
        ReadOnlySpan<OperationRequirement> requiredData,
        int targetPathLength,
        RequirementAnchorSegment[] anchorSegments,
        ContextRootResolver?[]? contextRootResolvers,
        JsonWriter? writer)
    {
        var mapResult = RequirementMapResult.Mapped;
        var anchorSegmentOffset = 0;

        for (var i = 0; i < requiredData.Length; i++)
        {
            var requirement = requiredData[i];
            var requirementAnchorSegmentCount = Math.Max(requirement.Path.Length - targetPathLength, 0);
            var requirementAnchorSegments = anchorSegments.AsSpan(
                anchorSegmentOffset,
                requirementAnchorSegmentCount);
            anchorSegmentOffset += requirementAnchorSegmentCount;

            writer?.WritePropertyName(requirement.Key);

            var requirementResult = MapRequirementUnsafe(
                result,
                requirement,
                requirementAnchorSegments,
                contextRootResolvers?[i],
                writer);

            if (requirementResult is RequirementMapResult.NotApplicable)
            {
                return requirementResult;
            }

            if (requirementResult is RequirementMapResult.Missing)
            {
                mapResult = requirementResult;
                writer = null;
            }
        }

        return mapResult;
    }

    private RequirementMapResult MapRequirementUnsafe(
        CompositeResultElement result,
        OperationRequirement requirement,
        Span<RequirementAnchorSegment> anchorSegments,
        ContextRootResolver? contextRootResolver,
        JsonWriter? writer)
    {
        var contextRoots = ContextRootResolver.Resolve(contextRootResolver, result);

        return TryGetRequirementAnchor(result, anchorSegments, out var anchor)
            ? ResultDataMapper.Map(
                anchor,
                requirement.Map,
                requirement.Type,
                _schema,
                contextRoots,
                requirement.InternalAlias,
                writer)
            : RequirementMapResult.NotApplicable;
    }

    // Gets whether a target below a failed dependency misses a required value; a requirement that is not
    // applicable does not hide a missing one.
    private bool IsWithheldTargetUnsafe(
        CompositeResultElement target,
        ReadOnlySpan<OperationRequirement> requiredData,
        int targetPathLength,
        RequirementAnchorSegment[] anchorSegments,
        ContextRootResolver?[]? contextRootResolvers)
    {
        var isApplicable = true;
        var anchorSegmentOffset = 0;

        for (var i = 0; i < requiredData.Length; i++)
        {
            var requirement = requiredData[i];
            var requirementAnchorSegmentCount = Math.Max(requirement.Path.Length - targetPathLength, 0);
            var requirementAnchorSegments = anchorSegments.AsSpan(
                anchorSegmentOffset,
                requirementAnchorSegmentCount);
            anchorSegmentOffset += requirementAnchorSegmentCount;

            var requirementResult = MapRequirementUnsafe(
                target,
                requirement,
                requirementAnchorSegments,
                contextRootResolvers?[i],
                writer: null);

            if (requirementResult is RequirementMapResult.Missing)
            {
                return true;
            }

            isApplicable &= requirementResult is not RequirementMapResult.NotApplicable;
        }

        return isApplicable;
    }

    // Gets the paths of the targets below a failed dependency that miss a requirement, or null when there
    // is none; a target whose requirements all apply counts even where the result holds the values.
    private HashSet<CompactPath>? CollectWithheldTargetPathsUnsafe(
        ReadOnlySpan<CompositeResultElement> targets,
        SelectionPath targetPath,
        ReadOnlySpan<OperationRequirement> requiredData)
    {
        var targetPathLength = targetPath.Length;
        var anchorSegmentCount = CountRequirementAnchorSegments(requiredData, targetPathLength);
        var anchorSegments = RentRequirementAnchorSegments(requiredData, targetPathLength, anchorSegmentCount);
        var contextRootResolvers = HasContextRoots(requiredData)
            ? CreateContextRootResolvers(requiredData, targetPath)
            : null;
        HashSet<CompactPath>? withheldPaths = null;

        foreach (var target in targets)
        {
            if (target.ValueKind is JsonValueKind.Object
                && IsWithheldTargetUnsafe(
                    target,
                    requiredData,
                    targetPathLength,
                    anchorSegments,
                    contextRootResolvers))
            {
                (withheldPaths ??= []).Add(target.CompactPath);
            }
        }

        if (anchorSegmentCount > 0)
        {
            ArrayPool<RequirementAnchorSegment>.Shared.Return(anchorSegments, clearArray: true);
        }

        return withheldPaths;
    }

    [Conditional("DEBUG")]
    private static void AssertEqualTargetDepth(
        ReadOnlySpan<SelectionPath> selectionSets,
        ReadOnlySpan<OperationRequirement> requiredData)
    {
        if (selectionSets.Length < 2 || !HasContextRoots(requiredData))
        {
            return;
        }

        var depth = CountFieldSegments(selectionSets[0]);

        foreach (var selectionSet in selectionSets[1..])
        {
            Debug.Assert(
                CountFieldSegments(selectionSet) == depth,
                "The targets of a requirement with context roots must have the same number of field segments.");
        }
    }

    private static bool HasContextRoots(ReadOnlySpan<OperationRequirement> requiredData)
    {
        foreach (var requirement in requiredData)
        {
            if (!requirement.ContextRoots.IsDefaultOrEmpty)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Creates a resolver for each requirement that reads from context roots. The entry of a
    /// requirement without context roots is <c>null</c>.
    /// </summary>
    private static ContextRootResolver?[] CreateContextRootResolvers(
        ReadOnlySpan<OperationRequirement> requiredData,
        SelectionPath targetPath)
    {
        var resolvers = new ContextRootResolver?[requiredData.Length];
        var targetDepth = CountFieldSegments(targetPath);

        for (var i = 0; i < requiredData.Length; i++)
        {
            var contextRoots = requiredData[i].ContextRoots;

            if (!contextRoots.IsDefaultOrEmpty)
            {
                resolvers[i] = new ContextRootResolver(contextRoots, targetDepth);
            }
        }

        return resolvers;
    }

    private static int CountFieldSegments(SelectionPath path)
    {
        var count = 0;

        for (var i = 0; i < path.Length; i++)
        {
            if (path[i].Kind is SelectionPathSegmentKind.Field)
            {
                count++;
            }
        }

        return count;
    }

    private static int CountRequirementAnchorSegments(
        ReadOnlySpan<OperationRequirement> requiredData,
        int targetPathLength)
    {
        var count = 0;

        foreach (var requirement in requiredData)
        {
            count += Math.Max(requirement.Path.Length - targetPathLength, 0);
        }

        return count;
    }

    private RequirementAnchorSegment[] RentRequirementAnchorSegments(
        ReadOnlySpan<OperationRequirement> requiredData,
        int targetPathLength,
        int anchorSegmentCount)
    {
        if (anchorSegmentCount == 0)
        {
            return [];
        }

        var anchorSegments = ArrayPool<RequirementAnchorSegment>.Shared.Rent(anchorSegmentCount);
        var next = 0;

        foreach (var requirement in requiredData)
        {
            for (var i = targetPathLength; i < requirement.Path.Length; i++)
            {
                var segment = requirement.Path[i];

                anchorSegments[next++] = new RequirementAnchorSegment
                {
                    Name = segment.Name,
                    TypeCondition = segment.Kind is SelectionPathSegmentKind.InlineFragment
                        ? _schema.Types.GetType<IOutputTypeDefinition>(segment.Name)
                        : null
                };
            }
        }

        return anchorSegments;
    }

    /// <summary>
    /// Follows <paramref name="segments"/> from <paramref name="target"/> to the element a requirement
    /// is anchored at, and returns <c>false</c> when the target has no object at that path.
    /// </summary>
    private static bool TryGetRequirementAnchor(
        CompositeResultElement target,
        Span<RequirementAnchorSegment> segments,
        out CompositeResultElement anchor)
    {
        anchor = target;

        for (var i = 0; i < segments.Length; i++)
        {
            ref var segment = ref segments[i];

            if (segment.TypeCondition is not null)
            {
                if (!segment.TypeCondition.IsAssignableFrom(anchor.AssertSelectionSet().Type))
                {
                    return false;
                }

                continue;
            }

            if (!anchor.TryGetProperty(segment.Name, ref segment.LookupMemo, out var value)
                || value.ValueKind is not JsonValueKind.Object)
            {
                return false;
            }

            anchor = value;
        }

        return true;
    }

    private ImmutableArray<VariableValues> BuildVariableValueSetsSingleRequirementUnsafe(
        ReadOnlySpan<CompositeResultElement> elements,
        OperationRequirement requirement,
        ref HashSet<CompactPath>? withheldPaths)
    {
        // The fast path copies values verbatim and only guards top-level nulls,
        // so list-typed requirements take the slow path where the mapper checks
        // element nullability.
        if (TryGetSimpleRequirementFieldName(requirement, out var fieldName)
            && !requirement.Type.IsListType())
        {
            return BuildVariableValueSetsSingleRequirementFastPathUnsafe(
                elements,
                requirement,
                fieldName,
                ref withheldPaths);
        }

        return BuildVariableValueSetsSingleRequirementSlowPathUnsafe(elements, requirement, ref withheldPaths);
    }

    private ImmutableArray<VariableValues> BuildVariableValueSetsSingleRequirementFastPathUnsafe(
        ReadOnlySpan<CompositeResultElement> elements,
        OperationRequirement requirement,
        string fieldName,
        ref HashSet<CompactPath>? withheldPaths)
    {
        ResetLeafKeysUnsafe(elements.Length);
        VariableValues[]? variableValueSets = null;
        var additionalPaths = new AdditionalPathAccumulator(elements.Length);
        var nextIndex = 0;
        var lookupName = requirement.InternalAlias ?? fieldName;
        var lookupMemo = default(PropertyLookupMemo);

        for (var i = 0; i < elements.Length; i++)
        {
            var result = elements[i];
            var mapResult = ResolveSimpleRequirement(result, requirement, lookupName, ref lookupMemo, out var value);

            if (mapResult is not RequirementMapResult.Mapped)
            {
                AddWithheldPath(mapResult, result, ref withheldPaths);
                continue;
            }

            variableValueSets ??= s_variableValuePool.Rent(elements.Length);

            var leafKey = StartLeafKeyUnsafe();

            if (TryAppendLeafKeyUnsafe(ref leafKey, value)
                && TryGetLeafKeyDuplicateUnsafe(ref leafKey, out var duplicateIndex))
            {
                additionalPaths.Add(duplicateIndex, result);
                continue;
            }

            _jsonWriter.Reset(GetVariableWriter());
            var startPosition = _variableWriter.Position;

            // Write variable JSON: {"key":rawValue}
            _jsonWriter.WriteStartObject();
            _jsonWriter.WritePropertyName(requirement.Key);
            WriteCompositeResultValueUnsafe(value);
            _jsonWriter.WriteEndObject();

            // we try to create a VariableValues object,
            // if that fails the variables already were created and we move on.
            var entry = TryCreateVariableValuesUnsafe(
                result,
                startPosition,
                ref additionalPaths,
                nextIndex,
                out var dedupIndex);
            AddLeafKeyUnsafe(ref leafKey, dedupIndex);

            if (entry is null)
            {
                continue;
            }

            variableValueSets[nextIndex++] = entry.Value;
        }

        return FinalizeVariableValueSetsUnsafe(variableValueSets, ref additionalPaths, nextIndex);
    }

    private ImmutableArray<VariableValues> BuildVariableValueSetsSingleRequirementSlowPathUnsafe(
        ReadOnlySpan<CompositeResultElement> elements,
        OperationRequirement requirement,
        ref HashSet<CompactPath>? withheldPaths)
    {
        VariableValues[]? variableValueSets = null;
        var additionalPaths = new AdditionalPathAccumulator(elements.Length);
        var nextIndex = 0;

        foreach (var result in elements)
        {
            variableValueSets ??= s_variableValuePool.Rent(elements.Length);

            _jsonWriter.Reset(GetVariableWriter());
            var startPosition = _variableWriter.Position;
            _jsonWriter.WriteStartObject();

            var mapResult = MapNextRequirementUnsafe(RequirementMapResult.Mapped, result, requirement);

            if (mapResult is not RequirementMapResult.Mapped)
            {
                _variableWriter.ResetTo(startPosition);
                AddWithheldPath(mapResult, result, ref withheldPaths);
                continue;
            }

            _jsonWriter.WriteEndObject();

            var entry = TryCreateVariableValuesUnsafe(
                result, startPosition, ref additionalPaths, nextIndex);

            if (entry is null)
            {
                continue;
            }

            variableValueSets[nextIndex++] = entry.Value;
        }

        return FinalizeVariableValueSetsUnsafe(variableValueSets, ref additionalPaths, nextIndex);
    }

    private ImmutableArray<VariableValues> BuildVariableValueSetsTwoRequirementsUnsafe(
        ReadOnlySpan<CompositeResultElement> elements,
        OperationRequirement requirement1,
        OperationRequirement requirement2,
        ref HashSet<CompactPath>? withheldPaths)
    {
        // The fast path copies values verbatim and only guards top-level nulls,
        // so list-typed requirements take the slow path where the mapper checks
        // element nullability.
        if (TryGetSimpleRequirementFieldName(requirement1, out var fieldName1)
            && !requirement1.Type.IsListType()
            && TryGetSimpleRequirementFieldName(requirement2, out var fieldName2)
            && !requirement2.Type.IsListType())
        {
            return BuildVariableValueSetsTwoRequirementsFastPathUnsafe(
                elements,
                requirement1,
                fieldName1,
                requirement2,
                fieldName2,
                ref withheldPaths);
        }

        return BuildVariableValueSetsTwoRequirementsSlowPathUnsafe(
            elements,
            requirement1,
            requirement2,
            ref withheldPaths);
    }

    private ImmutableArray<VariableValues> BuildVariableValueSetsTwoRequirementsFastPathUnsafe(
        ReadOnlySpan<CompositeResultElement> elements,
        OperationRequirement requirement1,
        string fieldName1,
        OperationRequirement requirement2,
        string fieldName2,
        ref HashSet<CompactPath>? withheldPaths)
    {
        ResetLeafKeysUnsafe(elements.Length);
        VariableValues[]? variableValueSets = null;
        var additionalPaths = new AdditionalPathAccumulator(elements.Length);
        var nextIndex = 0;
        var lookupName1 = requirement1.InternalAlias ?? fieldName1;
        var lookupName2 = requirement2.InternalAlias ?? fieldName2;
        var lookupMemo1 = default(PropertyLookupMemo);
        var lookupMemo2 = default(PropertyLookupMemo);

        foreach (var result in elements)
        {
            var mapResult = CombineRequirementResults(
                ResolveSimpleRequirement(result, requirement1, lookupName1, ref lookupMemo1, out var value1),
                ResolveSimpleRequirement(result, requirement2, lookupName2, ref lookupMemo2, out var value2));

            if (mapResult is not RequirementMapResult.Mapped)
            {
                AddWithheldPath(mapResult, result, ref withheldPaths);
                continue;
            }

            variableValueSets ??= s_variableValuePool.Rent(elements.Length);

            var leafKey = StartLeafKeyUnsafe();

            if (TryAppendLeafKeyUnsafe(ref leafKey, value1)
                && TryAppendLeafKeyUnsafe(ref leafKey, value2)
                && TryGetLeafKeyDuplicateUnsafe(ref leafKey, out var duplicateIndex))
            {
                additionalPaths.Add(duplicateIndex, result);
                continue;
            }

            _jsonWriter.Reset(GetVariableWriter());
            var startPosition = _variableWriter.Position;
            _jsonWriter.WriteStartObject();
            _jsonWriter.WritePropertyName(requirement1.Key);
            WriteCompositeResultValueUnsafe(value1);
            _jsonWriter.WritePropertyName(requirement2.Key);
            WriteCompositeResultValueUnsafe(value2);
            _jsonWriter.WriteEndObject();

            var entry = TryCreateVariableValuesUnsafe(
                result, startPosition, ref additionalPaths, nextIndex, out var dedupIndex);
            AddLeafKeyUnsafe(ref leafKey, dedupIndex);

            if (entry is null)
            {
                continue;
            }

            variableValueSets[nextIndex++] = entry.Value;
        }

        return FinalizeVariableValueSetsUnsafe(variableValueSets, ref additionalPaths, nextIndex);
    }

    private ImmutableArray<VariableValues> BuildVariableValueSetsTwoRequirementsSlowPathUnsafe(
        ReadOnlySpan<CompositeResultElement> elements,
        OperationRequirement requirement1,
        OperationRequirement requirement2,
        ref HashSet<CompactPath>? withheldPaths)
    {
        VariableValues[]? variableValueSets = null;
        var additionalPaths = new AdditionalPathAccumulator(elements.Length);
        var nextIndex = 0;

        foreach (var result in elements)
        {
            variableValueSets ??= s_variableValuePool.Rent(elements.Length);

            _jsonWriter.Reset(GetVariableWriter());
            var startPosition = _variableWriter.Position;
            _jsonWriter.WriteStartObject();

            var mapResult = MapNextRequirementUnsafe(RequirementMapResult.Mapped, result, requirement1);
            mapResult = MapNextRequirementUnsafe(mapResult, result, requirement2);

            if (mapResult is not RequirementMapResult.Mapped)
            {
                _variableWriter.ResetTo(startPosition);
                AddWithheldPath(mapResult, result, ref withheldPaths);
                continue;
            }

            _jsonWriter.WriteEndObject();

            var entry = TryCreateVariableValuesUnsafe(result, startPosition, ref additionalPaths, nextIndex);

            if (entry is null)
            {
                continue;
            }

            variableValueSets[nextIndex++] = entry.Value;
        }

        return FinalizeVariableValueSetsUnsafe(variableValueSets, ref additionalPaths, nextIndex);
    }

    private ImmutableArray<VariableValues> BuildVariableValueSetsThreeRequirementsUnsafe(
        ReadOnlySpan<CompositeResultElement> elements,
        OperationRequirement requirement1,
        OperationRequirement requirement2,
        OperationRequirement requirement3,
        ref HashSet<CompactPath>? withheldPaths)
    {
        // The fast path copies values verbatim and only guards top-level nulls,
        // so list-typed requirements take the slow path where the mapper checks
        // element nullability.
        if (TryGetSimpleRequirementFieldName(requirement1, out var fieldName1)
            && !requirement1.Type.IsListType()
            && TryGetSimpleRequirementFieldName(requirement2, out var fieldName2)
            && !requirement2.Type.IsListType()
            && TryGetSimpleRequirementFieldName(requirement3, out var fieldName3)
            && !requirement3.Type.IsListType())
        {
            return BuildVariableValueSetsThreeRequirementsFastPathUnsafe(
                elements,
                requirement1,
                fieldName1,
                requirement2,
                fieldName2,
                requirement3,
                fieldName3,
                ref withheldPaths);
        }

        return BuildVariableValueSetsThreeRequirementsSlowPathUnsafe(
            elements,
            requirement1,
            requirement2,
            requirement3,
            ref withheldPaths);
    }

    private ImmutableArray<VariableValues> BuildVariableValueSetsThreeRequirementsFastPathUnsafe(
        ReadOnlySpan<CompositeResultElement> elements,
        OperationRequirement requirement1,
        string fieldName1,
        OperationRequirement requirement2,
        string fieldName2,
        OperationRequirement requirement3,
        string fieldName3,
        ref HashSet<CompactPath>? withheldPaths)
    {
        ResetLeafKeysUnsafe(elements.Length);
        VariableValues[]? variableValueSets = null;
        var additionalPaths = new AdditionalPathAccumulator(elements.Length);
        var nextIndex = 0;
        var lookupName1 = requirement1.InternalAlias ?? fieldName1;
        var lookupName2 = requirement2.InternalAlias ?? fieldName2;
        var lookupName3 = requirement3.InternalAlias ?? fieldName3;
        var lookupMemo1 = default(PropertyLookupMemo);
        var lookupMemo2 = default(PropertyLookupMemo);
        var lookupMemo3 = default(PropertyLookupMemo);

        foreach (var result in elements)
        {
            var mapResult = CombineRequirementResults(
                CombineRequirementResults(
                    ResolveSimpleRequirement(result, requirement1, lookupName1, ref lookupMemo1, out var value1),
                    ResolveSimpleRequirement(result, requirement2, lookupName2, ref lookupMemo2, out var value2)),
                ResolveSimpleRequirement(result, requirement3, lookupName3, ref lookupMemo3, out var value3));

            if (mapResult is not RequirementMapResult.Mapped)
            {
                AddWithheldPath(mapResult, result, ref withheldPaths);
                continue;
            }

            variableValueSets ??= s_variableValuePool.Rent(elements.Length);

            var leafKey = StartLeafKeyUnsafe();

            if (TryAppendLeafKeyUnsafe(ref leafKey, value1)
                && TryAppendLeafKeyUnsafe(ref leafKey, value2)
                && TryAppendLeafKeyUnsafe(ref leafKey, value3)
                && TryGetLeafKeyDuplicateUnsafe(ref leafKey, out var duplicateIndex))
            {
                additionalPaths.Add(duplicateIndex, result);
                continue;
            }

            _jsonWriter.Reset(GetVariableWriter());
            var startPosition = _variableWriter.Position;
            _jsonWriter.WriteStartObject();
            _jsonWriter.WritePropertyName(requirement1.Key);
            WriteCompositeResultValueUnsafe(value1);
            _jsonWriter.WritePropertyName(requirement2.Key);
            WriteCompositeResultValueUnsafe(value2);
            _jsonWriter.WritePropertyName(requirement3.Key);
            WriteCompositeResultValueUnsafe(value3);
            _jsonWriter.WriteEndObject();

            var entry = TryCreateVariableValuesUnsafe(
                result, startPosition, ref additionalPaths, nextIndex, out var dedupIndex);
            AddLeafKeyUnsafe(ref leafKey, dedupIndex);

            if (entry is null)
            {
                continue;
            }

            variableValueSets[nextIndex++] = entry.Value;
        }

        return FinalizeVariableValueSetsUnsafe(variableValueSets, ref additionalPaths, nextIndex);
    }

    private ImmutableArray<VariableValues> BuildVariableValueSetsThreeRequirementsSlowPathUnsafe(
        ReadOnlySpan<CompositeResultElement> elements,
        OperationRequirement requirement1,
        OperationRequirement requirement2,
        OperationRequirement requirement3,
        ref HashSet<CompactPath>? withheldPaths)
    {
        VariableValues[]? variableValueSets = null;
        var additionalPaths = new AdditionalPathAccumulator(elements.Length);
        var nextIndex = 0;

        foreach (var result in elements)
        {
            variableValueSets ??= s_variableValuePool.Rent(elements.Length);

            _jsonWriter.Reset(GetVariableWriter());
            var startPosition = _variableWriter.Position;
            _jsonWriter.WriteStartObject();

            var mapResult = MapNextRequirementUnsafe(RequirementMapResult.Mapped, result, requirement1);
            mapResult = MapNextRequirementUnsafe(mapResult, result, requirement2);
            mapResult = MapNextRequirementUnsafe(mapResult, result, requirement3);

            if (mapResult is not RequirementMapResult.Mapped)
            {
                _variableWriter.ResetTo(startPosition);
                AddWithheldPath(mapResult, result, ref withheldPaths);
                continue;
            }

            _jsonWriter.WriteEndObject();

            var entry = TryCreateVariableValuesUnsafe(result, startPosition, ref additionalPaths, nextIndex);

            if (entry is null)
            {
                continue;
            }

            variableValueSets[nextIndex++] = entry.Value;
        }

        return FinalizeVariableValueSetsUnsafe(variableValueSets, ref additionalPaths, nextIndex);
    }

    /// <summary>
    /// Maps <paramref name="requirement"/> of <paramref name="result"/> after the previous requirements
    /// of the element produced <paramref name="previousResult"/>. A requirement after a missing value is
    /// only classified, and none is mapped after one that is not applicable.
    /// </summary>
    private RequirementMapResult MapNextRequirementUnsafe(
        RequirementMapResult previousResult,
        CompositeResultElement result,
        OperationRequirement requirement)
    {
        if (previousResult is RequirementMapResult.NotApplicable)
        {
            return previousResult;
        }

        JsonWriter? writer = null;

        if (previousResult is RequirementMapResult.Mapped)
        {
            writer = _jsonWriter;
            writer.WritePropertyName(requirement.Key);
        }

        var mapResult = ResultDataMapper.Map(
            result,
            requirement.Map,
            requirement.Type,
            _schema,
            [],
            requirement.InternalAlias,
            writer);

        return mapResult is RequirementMapResult.Mapped ? previousResult : mapResult;
    }

    /// <summary>
    /// Reads the value of a requirement that selects the field <paramref name="lookupName"/> of
    /// <paramref name="result"/>, which is missing when the field was never written.
    /// </summary>
    private static RequirementMapResult ResolveSimpleRequirement(
        CompositeResultElement result,
        OperationRequirement requirement,
        string lookupName,
        ref PropertyLookupMemo lookupMemo,
        out CompositeResultElement value)
    {
        if (!result.TryGetProperty(lookupName, ref lookupMemo, out value))
        {
            return RequirementMapResult.NotApplicable;
        }

        var valueKind = value.ValueKind;

        if (valueKind is JsonValueKind.Undefined)
        {
            return RequirementMapResult.Missing;
        }

        if (valueKind is JsonValueKind.Null && requirement.Type.Kind is SyntaxKind.NonNullType)
        {
            return RequirementMapResult.NotApplicable;
        }

        return RequirementMapResult.Mapped;
    }

    /// <summary>
    /// Combines the results of two requirements of one element: a requirement that is not applicable
    /// rules the element out, and otherwise a missing value withholds it.
    /// </summary>
    private static RequirementMapResult CombineRequirementResults(
        RequirementMapResult first,
        RequirementMapResult second)
    {
        if (first is RequirementMapResult.NotApplicable || second is RequirementMapResult.NotApplicable)
        {
            return RequirementMapResult.NotApplicable;
        }

        return first is RequirementMapResult.Missing ? first : second;
    }

    private static void AddWithheldPath(
        RequirementMapResult mapResult,
        CompositeResultElement result,
        ref HashSet<CompactPath>? withheldPaths)
    {
        if (mapResult is RequirementMapResult.Missing)
        {
            (withheldPaths ??= []).Add(result.CompactPath);
        }
    }

    /// <summary>
    /// Gets the variable writer, which writes to the memory arena of the current request or event.
    /// </summary>
    private ArenaBufferWriter GetVariableWriter()
    {
        if (!_variableWriterHasArena)
        {
            _variableWriter.Reset(_arena);
            _variableWriterHasArena = true;
        }

        return _variableWriter;
    }

    /// <summary>
    /// Clears the leaf keys of the previous lookup and sizes the key table for
    /// <paramref name="capacity"/> targets. The keys are written to the memory arena of the request.
    /// </summary>
    private void ResetLeafKeysUnsafe(int capacity)
    {
        if (_leafKeyWriter is null || _leafKeyDedupTable is null)
        {
            _leafKeyWriter = new ArenaBufferWriter(_arena);
            _leafKeyDedupTable = new VariableDedupTable();
        }
        else if (_leafKeyWriterHasArena)
        {
            _leafKeyWriter.Reset();
        }
        else
        {
            _leafKeyWriter.Reset(_arena);
        }

        _leafKeyWriterHasArena = true;
        _leafKeyDedupTable.Initialize(capacity);
    }

    private LeafKey StartLeafKeyUnsafe()
    {
        Debug.Assert(_leafKeyWriter is not null && _leafKeyDedupTable is not null);
        return new LeafKey(_leafKeyWriter, _leafKeyDedupTable, _leafKeyWriter.Position);
    }

    /// <summary>
    /// Appends the kind marker, length and raw bytes of a leaf value to the key.
    /// Discards the key and returns <c>false</c> when the value is not a non-null leaf.
    /// </summary>
    private static bool TryAppendLeafKeyUnsafe(ref LeafKey key, CompositeResultElement value)
    {
        if (!value.TryGetLeafValueKey(out var kind, out var raw))
        {
            DiscardLeafKeyUnsafe(ref key);
            return false;
        }

        AppendLeafKeyUnsafe(ref key, kind, raw);
        return true;
    }

    /// <summary>
    /// Appends the kind marker, length and raw bytes of a non-null leaf value to the key.
    /// </summary>
    private static void AppendLeafKeyUnsafe(ref LeafKey key, byte kind, ReadOnlySpan<byte> raw)
    {
        var length = raw.Length + LeafKeyMarkerLength;
        var span = key.Writer.GetSpan(length);
        span[0] = kind;
        BinaryPrimitives.WriteInt32LittleEndian(span[sizeof(byte)..], raw.Length);
        raw.CopyTo(span[LeafKeyMarkerLength..]);
        key.Writer.Advance(length);
        key.Hasher.Add(kind);
        key.Hasher.AddBytes(raw);
    }

    /// <summary>
    /// Returns the variable set index of an earlier target with the same key and discards the key,
    /// or keeps the key so it can be registered with <see cref="AddLeafKeyUnsafe"/>.
    /// </summary>
    private static bool TryGetLeafKeyDuplicateUnsafe(ref LeafKey key, out int index)
    {
        var length = key.Writer.Position - key.Start;
        key.Hash = key.Hasher.ToHashCode();
        key.Length = length;

        if (key.Table.TryGet(key.Writer, key.Hash, key.Start, length, out index))
        {
            DiscardLeafKeyUnsafe(ref key);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Removes the bytes of the key from the writer and marks the key as invalid.
    /// </summary>
    private static void DiscardLeafKeyUnsafe(ref LeafKey key)
    {
        key.Writer.ResetTo(key.Start);
        key.IsValid = false;
    }

    private static void AddLeafKeyUnsafe(ref LeafKey key, int index)
    {
        if (key.IsValid)
        {
            key.Table.Add(key.Hash, index, key.Start, key.Length);
        }
    }

    internal static bool TryGetSimpleRequirementFieldName(
        OperationRequirement requirement,
        [NotNullWhen(true)] out string? fieldName)
    {
        if (requirement.Map is PathNode
            {
                ContextName: null,
                TypeName: null,
                PathSegment:
                {
                    TypeName: null,
                    PathSegment: null
                } pathSegment
            })
        {
            fieldName = requirement.InternalAlias ?? pathSegment.FieldName.Value;
            return true;
        }

        fieldName = null;
        return false;
    }

    /// <summary>
    /// Creates the paths of the elements at the given cursors of <paramref name="document"/>,
    /// which must be the result document of the current request.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="document"/> is no longer the result document of this store.
    /// </exception>
    internal CompactPath[] CreateCompactPaths(CompositeResultDocument document, ReadOnlySpan<int> cursors)
    {
        lock (_lock)
        {
            if (_disposed || !ReferenceEquals(_result, document))
            {
                throw ThrowHelper.LookupTargetPathsReleased();
            }

            var paths = new CompactPath[cursors.Length];

            for (var i = 0; i < cursors.Length; i++)
            {
                paths[i] = document.CreateCompactPath(new CompositeResultDocument.Cursor(cursors[i]), pooled: false);
            }

            return paths;
        }
    }

    /// <summary>
    /// Creates the path of the element at the given cursor of <paramref name="document"/>,
    /// which must be the result document of the current request.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="document"/> is no longer the result document of this store.
    /// </exception>
    internal CompactPath CreateCompactPath(CompositeResultDocument document, int cursor)
    {
        lock (_lock)
        {
            if (_disposed || !ReferenceEquals(_result, document))
            {
                throw ThrowHelper.LookupTargetPathsReleased();
            }

            return document.CreateCompactPath(new CompositeResultDocument.Cursor(cursor), pooled: false);
        }
    }

    /// <summary>
    /// Gets the source that creates the paths of targets from their cursors in the current layout
    /// of the result document.
    /// </summary>
    private TargetCursorPathSource GetTargetPathSourceUnsafe()
    {
        if (_targetPathSource is not { IsCurrent: true } source
            || !ReferenceEquals(source.Document, _result))
        {
            _targetPathSource = source = new TargetCursorPathSource(this, _result);
        }

        return source;
    }

    private VariableValues? TryCreateVariableValuesUnsafe(
        CompositeResultElement target,
        int startPosition,
        ref AdditionalPathAccumulator additionalPaths,
        int nextIndex)
        => TryCreateVariableValuesUnsafe(target, startPosition, ref additionalPaths, nextIndex, out _);

    private VariableValues? TryCreateVariableValuesUnsafe(
        CompositeResultElement target,
        int startPosition,
        ref AdditionalPathAccumulator additionalPaths,
        int nextIndex,
        out int dedupIndex)
    {
        var length = _variableWriter.Position - startPosition;
        var hash = _variableWriter.GetHashCode(startPosition, length);

        // A target whose variables were already written for an earlier target is merged from
        // the same fetch, so it is tracked as an additional target of the existing entry.
        if (_variableDedupTable.TryGet(_variableWriter, hash, startPosition, length, out var existingIndex))
        {
            dedupIndex = existingIndex;
            additionalPaths.Add(existingIndex, target);
            _variableWriter.ResetTo(startPosition);
            return null;
        }

        dedupIndex = nextIndex;
        _variableDedupTable.Add(hash, nextIndex, startPosition, length);
        return new VariableValues(
            target.CompactPath,
            JsonSegment.Create(_variableWriter.GetSequence(startPosition, length)));
    }

    private VariableValues? TryCreateVariableValuesUnsafe(
        CompactPath path,
        int startPosition,
        ref AdditionalPathAccumulator additionalPaths,
        int nextIndex,
        out int dedupIndex)
    {
        var length = _variableWriter.Position - startPosition;
        var hash = _variableWriter.GetHashCode(startPosition, length);

        // we already track the same variables we will track them as additional paths
        // on the existing index.
        //
        // this allows us to fetch once and then insert the data at different locations.
        if (_variableDedupTable.TryGet(_variableWriter, hash, startPosition, length, out var existingIndex))
        {
            dedupIndex = existingIndex;
            additionalPaths.Add(existingIndex, path);
            _variableWriter.ResetTo(startPosition);
            return null;
        }

        dedupIndex = nextIndex;
        _variableDedupTable.Add(hash, nextIndex, startPosition, length);
        return new VariableValues(path, JsonSegment.Create(_variableWriter.GetSequence(startPosition, length)));
    }

    private bool TryWriteRequestedRequirementValuesUnsafe(
        JsonSegment values,
        ReadOnlySpan<OperationRequirement> requiredData)
    {
        if (values.IsEmpty)
        {
            return false;
        }

        var sequence = values.AsSequence();

        foreach (var requirement in requiredData)
        {
            if (!TryWriteRequirementValueUnsafe(sequence, requirement.Key))
            {
                return false;
            }
        }

        return true;
    }

    private bool TryWriteRequirementValueUnsafe(ReadOnlySequence<byte> values, string key)
    {
        var reader = new Utf8JsonReader(values);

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

            var matches = reader.ValueTextEquals(key);

            if (!reader.Read())
            {
                return false;
            }

            var start = reader.TokenStartIndex;
            reader.Skip();
            var length = reader.BytesConsumed - start;

            if (matches)
            {
                _jsonWriter.WritePropertyName(key);
                WriteRawJsonValue(values.Slice(start, length));
                return true;
            }
        }

        return false;
    }

    private void WriteRawJsonValue(ReadOnlySequence<byte> value)
    {
        if (value.IsSingleSegment)
        {
            _jsonWriter.WriteRawValue(value.FirstSpan);
            return;
        }

        _jsonWriter.WriteRawValue(value.ToArray());
    }

    private ReadOnlySpan<byte> SerializeForwardedVariablesUnsafe(
        IReadOnlyList<ObjectFieldNode> requestVariables,
        int entityCount)
    {
        if (entityCount < 2 || requestVariables.Count == 0)
        {
            return [];
        }

        var writer = _forwardedVariableWriter ??= new PooledArrayWriter();
        writer.Reset();
        _jsonWriter.Reset(writer);
        _jsonWriter.WriteStartObject();

        for (var i = 0; i < requestVariables.Count; i++)
        {
            var field = requestVariables[i];
            _jsonWriter.WritePropertyName(field.Name.Value);
            WriteValueNode(field.Value);
        }

        _jsonWriter.WriteEndObject();
        _jsonWriter.Reset(GetVariableWriter());

        return writer.WrittenSpan[1..^1];
    }

    private void WriteForwardedVariablesUnsafe(
        IReadOnlyList<ObjectFieldNode> requestVariables,
        ReadOnlySpan<byte> serialized)
    {
        if (!serialized.IsEmpty)
        {
            _jsonWriter.WriteRawProperties(serialized);
            return;
        }

        for (var i = 0; i < requestVariables.Count; i++)
        {
            var field = requestVariables[i];
            _jsonWriter.WritePropertyName(field.Name.Value);
            WriteValueNode(field.Value);
        }
    }

    private void WriteValueNode(IValueNode value)
    {
        switch (value)
        {
            case NullValueNode:
                _jsonWriter.WriteNullValue();
                break;

            case StringValueNode sv:
                _jsonWriter.WriteStringValue(sv.AsSpan());
                break;

            case IntValueNode iv:
                _jsonWriter.WriteRawValue(iv.AsSpan());
                break;

            case FloatValueNode fv:
                _jsonWriter.WriteRawValue(fv.AsSpan());
                break;

            case BooleanValueNode bv:
                _jsonWriter.WriteBooleanValue(bv.Value);
                break;

            case EnumValueNode ev:
                _jsonWriter.WriteStringValue(ev.AsSpan());
                break;

            case ObjectValueNode ov:
                _jsonWriter.WriteStartObject();
                foreach (var field in ov.Fields)
                {
                    _jsonWriter.WritePropertyName(field.Name.Value);
                    WriteValueNode(field.Value);
                }
                _jsonWriter.WriteEndObject();
                break;

            case ListValueNode lv:
                _jsonWriter.WriteStartArray();
                foreach (var item in lv.Items)
                {
                    WriteValueNode(item);
                }
                _jsonWriter.WriteEndArray();
                break;

            default:
                _jsonWriter.WriteNullValue();
                break;
        }
    }

    private void WriteCompositeResultValueUnsafe(CompositeResultElement value)
        => value.WriteTo(_jsonWriter);

    internal VariableValues CreateVariableValueSets(
        CompactPath path,
        IVariableValueCollection variables,
        ReadOnlySpan<string> forwardedVariables)
    {
        _jsonWriter.Reset(GetVariableWriter());
        var startPosition = _variableWriter.Position;
        _jsonWriter.WriteStartObject();

        if (!variables.IsEmpty)
        {
            foreach (var name in forwardedVariables)
            {
                if (variables.TryGetValue<IValueNode>(name, out var value))
                {
                    _jsonWriter.WritePropertyName(name);
                    WriteValueNode(value);
                }
            }
        }

        _jsonWriter.WriteEndObject();
        var length = _variableWriter.Position - startPosition;
        return new VariableValues(path, JsonSegment.Create(_variableWriter.GetSequence(startPosition, length)));
    }

    internal VariableValues CreateVariableValueSets(
        CompactPath path,
        IReadOnlyList<ObjectFieldNode> fields)
    {
        _jsonWriter.Reset(GetVariableWriter());
        var startPosition = _variableWriter.Position;
        _jsonWriter.WriteStartObject();

        for (var i = 0; i < fields.Count; i++)
        {
            var field = fields[i];
            _jsonWriter.WritePropertyName(field.Name.Value);
            WriteValueNode(field.Value);
        }

        _jsonWriter.WriteEndObject();
        var length = _variableWriter.Position - startPosition;
        return new VariableValues(path, JsonSegment.Create(_variableWriter.GetSequence(startPosition, length)));
    }

    /// <summary>
    /// Collects requirement values with target paths resolved against the child operation.
    /// </summary>
    internal ImmutableArray<VariableValues> CreateIncrementalVariableValues(
        SelectionPath anchor,
        ReadOnlySpan<OperationRequirement> requirements,
        Operation childOperation)
    {
        var values = CreateVariableValueSets(anchor, requestVariables: [], requirements);
        if (values.IsEmpty)
        {
            return values;
        }

        var translated = ImmutableArray.CreateBuilder<VariableValues>(values.Length);
        foreach (var entry in values)
        {
            translated.Add(entry with
            {
                Path = TranslatePath(entry.Path, childOperation),
                AdditionalPaths = TranslateAdditionalPaths(entry.AdditionalPaths, childOperation)
            });
        }

        return translated.MoveToImmutable();
    }

    private CompactPath TranslatePath(CompactPath source, Operation childOperation)
    {
        if (source.IsRoot)
        {
            return CompactPath.Root;
        }

        var segments = source.Segments;
        var translated = new int[segments.Length + 1];
        translated[0] = segments.Length;
        Selection? childSelection = null;

        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (segment < 0)
            {
                translated[i + 1] = segment;
                continue;
            }

            var parentSelection = _operation.GetSelectionById(segment);
            var childSelectionSet = childSelection is null
                ? childOperation.RootSelectionSet
                : childOperation.GetSelectionSet(childSelection, parentSelection.DeclaringSelectionSet.Type);

            if (!childSelectionSet.TryGetSelection(parentSelection.ResponseName, out childSelection))
            {
                throw ThrowHelper.DeferredRequirementNotImported();
            }

            translated[i + 1] = childSelection.Id;
        }

        return new CompactPath(translated);
    }

    private CompactPathSegment TranslateAdditionalPaths(CompactPathSegment source, Operation childOperation)
    {
        if (source.IsDefaultOrEmpty)
        {
            return default;
        }

        var paths = source.AsSpan();
        var translated = new CompactPath[paths.Length];
        for (var i = 0; i < paths.Length; i++)
        {
            translated[i] = TranslatePath(paths[i], childOperation);
        }

        return new CompactPathSegment(translated, 0, translated.Length);
    }

    /// <summary>
    /// Imports variable values for a child incremental plan. Target paths must already
    /// be resolved against this store's operation and own their backing storage.
    /// </summary>
    internal ImmutableArray<VariableValues> ImportVariableValues(
        ImmutableArray<VariableValues> source)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (source.IsDefaultOrEmpty)
        {
            return [];
        }

        var builder = ImmutableArray.CreateBuilder<VariableValues>(source.Length);

        ImmutableArray<VariableValues> imported;

        lock (_lock)
        {
            foreach (var entry in source)
            {
                builder.Add(entry with { Values = ImportJsonSegmentUnsafe(entry.Values) });
            }

            imported = builder.MoveToImmutable();
        }

        InitializeTargetPaths(imported);

        return imported;
    }

    private JsonSegment ImportJsonSegmentUnsafe(JsonSegment source)
    {
        if (source.IsEmpty)
        {
            return JsonSegment.Empty;
        }

        var writer = GetVariableWriter();
        var startPosition = writer.Position;
        foreach (var memory in source.AsSequence())
        {
            var span = writer.GetSpan(memory.Length);
            memory.Span.CopyTo(span);
            writer.Advance(memory.Length);
        }

        var length = writer.Position - startPosition;
        return JsonSegment.Create(writer.GetSequence(startPosition, length));
    }

    private static void AppendUnrolledListsUnsafe(
        CompositeResultElement list,
        ref int[] destination,
        ref int destinationCount)
    {
        foreach (var element in list.EnumerateArray())
        {
            var elementValueKind = element.ValueKind;

            if (elementValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                continue;
            }

            if (elementValueKind is JsonValueKind.Array)
            {
                AppendUnrolledListsUnsafe(element, ref destination, ref destinationCount);
            }
            else
            {
                AddToBuffer(ref destination, ref destinationCount, element.Cursor.Value);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddToBuffer(ref int[] buffer, ref int count, int value)
    {
        if (count == buffer.Length)
        {
            EnsureLength(ref buffer, buffer.Length * 2, count);
        }

        buffer[count++] = value;
    }

    private static void EnsureCapacity(
        ref CompositeResultElement[] buffer,
        int required,
        int count)
    {
        if (required > buffer.Length)
        {
            var newBuffer = ArrayPool<CompositeResultElement>.Shared.Rent(required);
            buffer.AsSpan(0, count).CopyTo(newBuffer);
            ArrayPool<CompositeResultElement>.Shared.Return(buffer, clearArray: true);
            buffer = newBuffer;
        }
    }

    public PooledArrayWriter CreateRentedBuffer()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var buffer = new PooledArrayWriter();

        lock (_lock)
        {
            _memory.Add(buffer);
        }

        return buffer;
    }

    private SourceResultElement GetDataElement(SelectionPath sourcePath, SourceSchemaResult result)
    {
        // A source schema client can resolve the root field of a response while it reads it. The
        // element it hands over with the result stands in for the first segment of the source
        // path, so the walk continues after that segment.
        var lookupData = result.LookupData;
        var current = lookupData ?? result.Data;

        for (var i = lookupData is null ? 0 : 1; i < sourcePath.Length; i++)
        {
            if (current.ValueKind != JsonValueKind.Object)
            {
                // An intermediate value on the path is not an object. If it is null, the target
                // value null-propagates from here, so we surface the null element (not Undefined)
                // and let value completion integrate it together with any source error.
                return current.ValueKind is JsonValueKind.Null ? current : default;
            }

            var segment = sourcePath[i];

            switch (segment.Kind)
            {
                case SelectionPathSegmentKind.Root or SelectionPathSegmentKind.Field:
                    if (!current.TryGetProperty(segment.Name, out current))
                    {
                        return default;
                    }

                    break;

                case SelectionPathSegmentKind.InlineFragment:
                    if (!TryMatchInlineFragmentType(current, segment.Name))
                    {
                        return default;
                    }

                    break;

                default:
                    throw new NotImplementedException(
                        $"Segment kind '{segment.Kind}' is not supported.");
            }
        }

        return current;
    }

    /// <summary>
    /// Same as <see cref="GetDataElement(SelectionPath, SourceSchemaResult)"/>, but uses
    /// pre-encoded segment names so a batch merge encodes the path once and every result
    /// reuses it.
    /// </summary>
    private SourceResultElement GetDataElement(
        SelectionPath sourcePath,
        ReadOnlySpan<byte> utf8FieldNames,
        ReadOnlySpan<int> utf8FieldNameEnds,
        SourceSchemaResult result)
    {
        var lookupData = result.LookupData;
        var current = lookupData ?? result.Data;
        var firstSegment = lookupData is null ? 0 : 1;
        var start = firstSegment > 0 && sourcePath.Length > 0
            ? utf8FieldNameEnds[firstSegment - 1]
            : 0;

        for (var i = firstSegment; i < sourcePath.Length; i++)
        {
            if (current.ValueKind != JsonValueKind.Object)
            {
                return current.ValueKind is JsonValueKind.Null ? current : default;
            }

            var segment = sourcePath[i];

            switch (segment.Kind)
            {
                case SelectionPathSegmentKind.Root or SelectionPathSegmentKind.Field:
                    var end = utf8FieldNameEnds[i];

                    if (!current.TryGetProperty(utf8FieldNames[start..end], out current))
                    {
                        return default;
                    }

                    start = end;
                    break;

                case SelectionPathSegmentKind.InlineFragment:
                    if (!TryMatchInlineFragmentType(current, segment.Name))
                    {
                        return default;
                    }

                    break;

                default:
                    throw new NotImplementedException(
                        $"Segment kind '{segment.Kind}' is not supported.");
            }
        }

        return current;
    }

    private bool TryMatchInlineFragmentType(SourceResultElement current, string typeCondition)
    {
        if (!current.TryGetProperty(IntrospectionFieldNames.TypeNameSpan, out var typeNameProperty)
            || typeNameProperty.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        // Fast path: exact __typename match. On a miss the type condition may name an
        // abstract type, so accept the element when its runtime type is a subtype.
        return typeNameProperty.TextEqualsHelper(typeCondition, isPropertyName: false)
            || IsRuntimeTypeAssignableTo(typeCondition, typeNameProperty.GetString());
    }

    /// <summary>
    /// Returns the total byte length of all root and field segment names in the path.
    /// GraphQL names are ASCII, so one character is one byte. Inline fragment segments
    /// are skipped.
    /// </summary>
    private static int ComputeAsciiFieldNameBytes(SelectionPath sourcePath)
    {
        var byteCount = 0;

        for (var i = 0; i < sourcePath.Length; i++)
        {
            var segment = sourcePath[i];

            if (segment.Kind is SelectionPathSegmentKind.Root or SelectionPathSegmentKind.Field)
            {
                byteCount += segment.Name.Length;
            }
        }

        return byteCount;
    }

    /// <summary>
    /// Encodes all root and field segment names into <paramref name="utf8FieldNames"/>.
    /// <paramref name="utf8FieldNameEnds"/> holds each segment's exclusive end offset.
    /// Inline fragment segments write no bytes and repeat the previous offset.
    /// </summary>
    private static void TranscodeFieldSegments(
        SelectionPath sourcePath,
        Span<byte> utf8FieldNames,
        Span<int> utf8FieldNameEnds)
    {
        var offset = 0;

        for (var i = 0; i < sourcePath.Length; i++)
        {
            var segment = sourcePath[i];

            if (segment.Kind is SelectionPathSegmentKind.Root or SelectionPathSegmentKind.Field)
            {
                var status = Ascii.FromUtf16(segment.Name, utf8FieldNames[offset..], out var written);
                Debug.Assert(status is OperationStatus.Done, "GraphQL names are ASCII.");
                offset += written;
            }

            utf8FieldNameEnds[i] = offset;
        }
    }

    private bool IsRuntimeTypeAssignableTo(string typeCondition, string? runtimeTypeName)
    {
        if (runtimeTypeName is null
            || !_schema.Types.TryGetType<IOutputTypeDefinition>(typeCondition, out var conditionType)
            || !_schema.Types.TryGetType<IOutputTypeDefinition>(runtimeTypeName, out var runtimeType))
        {
            return false;
        }

        return conditionType.IsAssignableFrom(runtimeType);
    }

    private static ErrorTrie? GetErrorTrie(SelectionPath sourcePath, ErrorTrie? errorTrie)
    {
        if (errorTrie is null || sourcePath.IsRoot)
        {
            return errorTrie;
        }

        for (var i = 0; i < sourcePath.Length; i++)
        {
            var segment = sourcePath[i];

            // Source schema error paths only carry response names and list indices, never type
            // conditions, so inline-fragment segments have no corresponding level in the trie.
            if (segment.Kind is SelectionPathSegmentKind.InlineFragment)
            {
                continue;
            }

            if (!errorTrie.TryGetValue(segment.Name, out var childErrorTrie))
            {
                if (errorTrie.Error is not { } error)
                {
                    return null;
                }

                return errorTrie.Count == 0 ? errorTrie : new ErrorTrie { Error = error };
            }

            errorTrie = childErrorTrie;
        }

        return errorTrie;
    }

    private CompositeResultElement GetStartObjectResultUnsafe(Path path)
    {
        var result = GetStartResult(path);
        Debug.Assert(result.ValueKind is JsonValueKind.Object or JsonValueKind.Null or JsonValueKind.Undefined);
        return result.ValueKind is JsonValueKind.Object or JsonValueKind.Null ? result : default;
    }

    private CompositeResultElement GetStartObjectResultUnsafe(CompactPath path)
    {
        var result = GetStartResult(path);
        Debug.Assert(result.ValueKind is JsonValueKind.Object or JsonValueKind.Null or JsonValueKind.Undefined);
        return result.ValueKind is JsonValueKind.Object or JsonValueKind.Null ? result : default;
    }

    private CompositeResultElement GetStartResult(Path path)
    {
        if (path.IsRoot)
        {
            return _result.Data;
        }

        var parent = path.Parent;
        var element = GetStartResult(parent);
        var elementKind = element.ValueKind;

        if (elementKind is JsonValueKind.Null)
        {
            return element;
        }

        if (elementKind is JsonValueKind.Object && path is NamePathSegment nameSegment)
        {
            return element.TryGetProperty(nameSegment.Name, out var field) ? field : default;
        }

        if (elementKind is JsonValueKind.Array && path is IndexerPathSegment indexSegment)
        {
            if (element.GetArrayLength() <= indexSegment.Index)
            {
                throw new InvalidOperationException(
                    $"The path segment '{indexSegment}' does not exist in the data.");
            }

            return element[indexSegment.Index];
        }

        throw new InvalidOperationException(
            $"The path segment '{parent}' does not exist in the data.");
    }

    private CompositeResultElement GetStartResult(CompactPath path)
    {
        var element = _result.Data;

        for (var i = 0; i < path.Length; i++)
        {
            var segment = path[i];

            if (element.ValueKind is JsonValueKind.Null)
            {
                return element;
            }

            if (segment >= 0)
            {
                if (element.ValueKind is not JsonValueKind.Object)
                {
                    throw new InvalidOperationException(
                        $"The path segment '{segment}' does not exist in the data.");
                }

                element = element.GetPropertyBySelectionId(segment);
            }
            else
            {
                var index = ~segment;
                element = element[index];
            }
        }

        return element;
    }

    private void InitializeTargetPaths(ImmutableArray<VariableValues> importedValues)
    {
        if (importedValues.IsDefaultOrEmpty)
        {
            return;
        }

        lock (_lock)
        {
            // Track list containers that need imported elements.
            Dictionary<int, (CompositeResultElement Container, int MaxIndex)>? containers = null;

            foreach (var entry in importedValues)
            {
                TrackListContainerUnsafe(entry.Path, ref containers);
                foreach (var additional in entry.AdditionalPaths.AsSpan())
                {
                    TrackListContainerUnsafe(additional, ref containers);
                }
            }

            if (containers is null)
            {
                return;
            }

            foreach (var (_, (container, maxIndex)) in containers)
            {
                if (container.ValueKind is JsonValueKind.Undefined)
                {
                    container.SetArrayValue(maxIndex + 1);
                }
                else if (container.ValueKind is JsonValueKind.Array)
                {
                    if (container.GetArrayLength() <= maxIndex)
                    {
                        throw new InvalidOperationException(
                            $"The target path list container is shorter than required for index {maxIndex}.");
                    }
                }
                else if (container.ValueKind is not JsonValueKind.Null)
                {
                    throw new InvalidOperationException(
                        "The target path list container does not exist in the data.");
                }
            }
        }
    }

    private void TrackListContainerUnsafe(
        CompactPath path,
        ref Dictionary<int, (CompositeResultElement Container, int MaxIndex)>? containers)
    {
        if (path.IsRoot)
        {
            return;
        }

        var element = _result.Data;
        var segments = path.Segments;

        for (var i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];

            if (element.ValueKind is JsonValueKind.Null)
            {
                return;
            }

            if (seg >= 0)
            {
                var hasListAnchor = HasListAnchor(segments, i + 1);

                if (element.ValueKind is JsonValueKind.Undefined)
                {
                    if (!hasListAnchor)
                    {
                        return;
                    }

                    InitializeIntermediateObjectUnsafe(element);
                }

                if (element.ValueKind is not JsonValueKind.Object)
                {
                    if (!hasListAnchor)
                    {
                        return;
                    }

                    throw new InvalidOperationException(
                        $"The path segment '{seg}' does not exist in the data.");
                }

                element = element.GetPropertyBySelectionId(seg);
            }
            else
            {
                // Negative segment encodes a list index as ~index.
                var index = ~seg;
                var cursorKey = element.Cursor.Index;

                containers ??= [];

                if (containers.TryGetValue(cursorKey, out var existing))
                {
                    if (index > existing.MaxIndex)
                    {
                        containers[cursorKey] = (existing.Container, index);
                    }
                }
                else
                {
                    containers[cursorKey] = (element, index);
                }

                // Only process the outermost list anchor; stop here.
                return;
            }
        }
    }

    private static bool HasListAnchor(ReadOnlySpan<int> segments, int start)
    {
        for (var i = start; i < segments.Length; i++)
        {
            if (segments[i] < 0)
            {
                return true;
            }
        }

        return false;
    }

    private void InitializeIntermediateObjectUnsafe(CompositeResultElement element)
    {
        var selection = element.Selection
            ?? throw new InvalidOperationException(
                "Cannot initialize an intermediate target object without selection metadata.");

        // An interface-typed named type is an @interfaceObject stand-in position that has not yet
        // recovered its concrete identity; it initializes interface-typed against the interface's
        // declared fields. Unions carry no such single type context and remain unsupported here.
        if (selection.Type.NamedType() is not IComplexTypeDefinition complexType)
        {
            throw new InvalidOperationException(
                "Cannot initialize an intermediate target object for an abstract selection.");
        }

        var selectionSet = selection.DeclaringSelectionSet.DeclaringOperation
            .GetSelectionSet(selection, complexType);

        element.SetObjectValue(selectionSet);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        ArrayPool<CompositeResultElement>.Shared.Return(_collectTargetA, clearArray: true);
        ArrayPool<int>.Shared.Return(_collectCursorsA);
        ArrayPool<int>.Shared.Return(_collectCursorsB);
        ReturnPooled(ref _collectMemoCursors);
        ArrayPool<CompositeResultElement>.Shared.Return(_collectTargetCombined, clearArray: true);
        ArrayPool<CompositeResultElement>.Shared.Return(_collectProducerCombined, clearArray: true);
        ReturnPooled(ref _reuseTargetCursors);
        ReturnPooled(ref _reuseProducerCursors);
        ReturnPooled(ref _reuseTargetObjects);
        ReturnPooled(ref _reuseMatches);
        ReturnPooled(ref _reuseProducerHits);
        ReturnPooled(ref _reuseProducerRows);
        ReturnPooled(ref _reuseKeys);
        ReturnPooled(ref _leafRowOffsets);
        ReturnPooled(ref _leafRowOffsetEntries);

        foreach (var memory in _memory)
        {
            memory.Dispose();
        }

        _memory.Clear();

        _variableDedupTable.Dispose();
        _producerDedupTable?.Dispose();
        _variableWriter.Dispose();
        _leafKeyDedupTable?.Dispose();
        _leafKeyWriter?.Dispose();
        _forwardedVariableWriter?.Dispose();
        _pathPool?.Dispose();
        ReleaseVariableValueArrays();
        _valueCompletion.Clean();
    }

    private void ReturnPathSegmentsUnsafe(ReadOnlySpan<SourceSchemaResult> results)
    {
        for (var i = 0; i < results.Length; i++)
        {
            ReturnPathSegmentsUnsafe(results[i], _seenPaths);
        }

        _seenPaths.Clear();
    }

    private void ReturnPathSegmentsUnsafe(SourceSchemaResult result)
    {
        ReturnPathSegmentsUnsafe(result, _seenPaths);
        _seenPaths.Clear();
    }

    private void ReturnPathSegmentsUnsafe(SourceSchemaResult result, HashSet<int[]> seen)
    {
        ReturnPathSegmentsUnsafe(result.Path, seen);

        // Paths created on first access are not rented from the path pool, so they are not returned.
        if (result.AdditionalPaths.Source is not null)
        {
            return;
        }

        foreach (var additionalPath in result.AdditionalPaths)
        {
            ReturnPathSegmentsUnsafe(additionalPath, seen);
        }
    }

    private void ReturnPathSegmentsUnsafe(CompactPath path, HashSet<int[]> seen)
    {
        var array = path.UnsafeGetBackingArray();

        if (array is not null && seen.Add(array))
        {
            _pathPool.Return(array);
        }
    }

    private ImmutableArray<VariableValues> FinalizeVariableValueSetsUnsafe(
        VariableValues[]? variableValueSets,
        ref AdditionalPathAccumulator additionalPaths,
        int nextIndex)
    {
        if (variableValueSets is null || nextIndex == 0)
        {
            if (variableValueSets is not null)
            {
                s_variableValuePool.Return(variableValueSets, clearArray: true);
            }

            additionalPaths.Dispose();
            return [];
        }

        additionalPaths.ApplyTo(variableValueSets, nextIndex, this, _result);
        additionalPaths.Dispose();

        var span = variableValueSets.AsSpan(0, nextIndex);
        var result = RentVariableValueArrayUnsafe(nextIndex);
        span.CopyTo(result);
        span.Clear();
        s_variableValuePool.Return(variableValueSets);

        return ImmutableCollectionsMarshal.AsImmutableArray(result);
    }

    /// <summary>
    /// Resolves, for the target elements of a requirement, the elements that set the contexts
    /// the requirement reads from.
    /// </summary>
    private sealed class ContextRootResolver
    {
        private readonly ContextRootCandidates[] _contexts;
        private readonly ContextRootElement[] _resolved;

        public ContextRootResolver(ImmutableArray<RequirementContextRoot> contextRoots, int targetDepth)
        {
            var contexts = new List<ContextRootCandidates>();

            foreach (var contextRoot in contextRoots)
            {
                // A context root is an ancestor of the target or the target itself.
                var levelsUp = targetDepth - CountFieldSegments(contextRoot.Path);

                if (levelsUp < 0)
                {
                    continue;
                }

                var candidate = new ContextRootCandidate(levelsUp, contextRoot.TypeNames);
                var index = contexts.FindIndex(t => t.Name.Equals(contextRoot.Name, StringComparison.Ordinal));

                if (index < 0)
                {
                    contexts.Add(new ContextRootCandidates(contextRoot.Name, [candidate]));
                }
                else
                {
                    contexts[index].Candidates.Add(candidate);
                }
            }

            _contexts = [.. contexts];
            _resolved = new ContextRootElement[_contexts.Length];
        }

        /// <summary>
        /// Resolves the context roots of <paramref name="target"/>. A context that no candidate
        /// resolves for is not part of the result. The result is valid until the next call.
        /// </summary>
        public ReadOnlySpan<ContextRootElement> Resolve(CompositeResultElement target)
        {
            var count = 0;

            foreach (var context in _contexts)
            {
                foreach (var candidate in context.Candidates)
                {
                    if (TryGetRoot(target, candidate, out var root))
                    {
                        _resolved[count++] = new ContextRootElement(context.Name, root);
                        break;
                    }
                }
            }

            return _resolved.AsSpan(0, count);
        }

        /// <summary>
        /// Resolves the context roots of <paramref name="target"/> with <paramref name="resolver"/>,
        /// or returns no roots when the requirement has no resolver.
        /// </summary>
        public static ReadOnlySpan<ContextRootElement> Resolve(
            ContextRootResolver? resolver,
            CompositeResultElement target)
            => resolver is null ? default : resolver.Resolve(target);

        private static bool TryGetRoot(
            CompositeResultElement target,
            ContextRootCandidate candidate,
            out CompositeResultElement root)
        {
            root = target;

            for (var i = 0; i < candidate.LevelsUp; i++)
            {
                // A list level has no field segment, so the walk passes over it.
                do
                {
                    root = root.Parent;
                }
                while (root.ValueKind is JsonValueKind.Array);

                if (root.ValueKind is not JsonValueKind.Object)
                {
                    return false;
                }
            }

            if (candidate.TypeNames.IsDefaultOrEmpty)
            {
                return true;
            }

            var runtimeType = root.SelectionSet?.Type.Name;

            return runtimeType is not null && candidate.TypeNames.Contains(runtimeType);
        }

        private readonly record struct ContextRootCandidates(string Name, List<ContextRootCandidate> Candidates);

        private readonly record struct ContextRootCandidate(int LevelsUp, ImmutableArray<string> TypeNames);
    }

    private readonly record struct LeafValue(Selection Selection, CompositeResultElement Value);

    /// <summary>
    /// A segment of the path from a lookup target to the element a requirement is anchored at.
    /// </summary>
    private struct RequirementAnchorSegment
    {
        /// <summary>
        /// The response name of a field segment, or the type name of a type condition segment.
        /// </summary>
        public string Name;

        /// <summary>
        /// The type of a type condition segment, or <c>null</c> for a field segment.
        /// </summary>
        public IOutputTypeDefinition? TypeCondition;

        public PropertyLookupMemo LookupMemo;
    }

    /// <summary>
    /// Resolves the additional targets of a source schema result to the elements currently at their
    /// paths.
    /// </summary>
    private readonly ref struct AdditionalTargets
    {
        private readonly FetchResultStore _store;
        private readonly CompactPathSegment _segment;
        private readonly DuplicateTargetCompactPathSource? _cursors;

        public AdditionalTargets(FetchResultStore store, CompactPathSegment segment)
        {
            _store = store;
            _segment = segment;
            _cursors = segment.Source is DuplicateTargetCompactPathSource cursors
                && ReferenceEquals(cursors.Document, store._result)
                    ? cursors
                    : null;
        }

        public int Length => _segment.Length;

        public CompositeResultElement this[int index]
            => _cursors is { IsCurrent: true } cursors
                ? cursors.GetElement(_segment.Offset + index)
                : _store.GetStartResult(_segment[index]);
    }

    /// <summary>
    /// A key built from the raw leaf values of a lookup target. Targets with equal keys have
    /// equal variable values. The default key is invalid.
    /// </summary>
    private struct LeafKey(ArenaBufferWriter writer, VariableDedupTable table, int start)
    {
        public readonly ArenaBufferWriter Writer = writer;
        public readonly VariableDedupTable Table = table;
        public readonly int Start = start;
        public HashCode Hasher;
        public int Length;
        public int Hash;
        public bool IsValid = true;
    }

    private sealed class VariableDedupTable : IDisposable
    {
        private const int DefaultBucketSize = 4;
        private const int DefaultBucketCount = 16;
        private const int TrackedSlotCapacity = 16;

        /// <summary>
        /// The number of buckets that can hold an entry: the bucket of its hash and the neighbor
        /// of that bucket, which takes the entry when the bucket is full.
        /// </summary>
        private const int ProbeCount = 2;

        /// <summary>
        /// 2^32 divided by the golden ratio.
        /// </summary>
        private const uint BucketMultiplier = 0x9E3779B9;

        private Entry[] _table = RentClearedTable(DefaultBucketCount * DefaultBucketSize);
        private int[] _writtenSlots = [];
        private int _bucketCount = DefaultBucketCount;
        private int _bucketShift = GetBucketShift(DefaultBucketCount);
        private readonly int _bucketSize = DefaultBucketSize;
        private int _count;
        private int _writtenCount;
        private bool _clearFullTable;

        public void Initialize(int capacity)
        {
            var bucketCount = NextPowerOfTwo(Math.Max(capacity, DefaultBucketCount));
            var totalSize = bucketCount * _bucketSize;

            ClearPreviousEntries();

            if (_table.Length < totalSize)
            {
                Resize(totalSize);
            }

            SetBucketCount(bucketCount);
        }

        /// <summary>
        /// Gets the index of an entry whose bytes in <paramref name="buffer"/> equal the
        /// <paramref name="length"/> bytes at <paramref name="location"/>.
        /// </summary>
        public bool TryGet(
            ReadOnlySpan<byte> buffer,
            int hash,
            int location,
            int length,
            out int existingIndex)
        {
            var bucket = GetBucket(hash);
            var key = buffer.Slice(location, length);

            for (var probe = 0; probe < ProbeCount; probe++)
            {
                var start = bucket * _bucketSize;
                var end = start + _bucketSize;

                for (var s = start; s < end; s++)
                {
                    ref var entry = ref _table[s];

                    if (entry.Index == 0)
                    {
                        existingIndex = -1;
                        return false;
                    }

                    if (entry.Hash == hash
                        && entry.Length == length
                        && buffer.Slice(entry.Location, length).SequenceEqual(key))
                    {
                        existingIndex = entry.Index - 1;
                        return true;
                    }
                }

                // a full bucket continues in its neighbor
                bucket ^= 1;
            }

            existingIndex = -1;
            return false;
        }

        /// <summary>
        /// Gets the index of an entry whose bytes in <paramref name="writer"/> equal the
        /// <paramref name="length"/> bytes at <paramref name="location"/>.
        /// </summary>
        public bool TryGet(
            ArenaBufferWriter writer,
            int hash,
            int location,
            int length,
            out int existingIndex)
        {
            var bucket = GetBucket(hash);

            for (var probe = 0; probe < ProbeCount; probe++)
            {
                var start = bucket * _bucketSize;
                var end = start + _bucketSize;

                for (var s = start; s < end; s++)
                {
                    ref var entry = ref _table[s];

                    if (entry.Index == 0)
                    {
                        existingIndex = -1;
                        return false;
                    }

                    if (entry.Hash == hash
                        && entry.Length == length
                        && writer.SequenceEqual(entry.Location, location, length))
                    {
                        existingIndex = entry.Index - 1;
                        return true;
                    }
                }

                // a full bucket continues in its neighbor
                bucket ^= 1;
            }

            existingIndex = -1;
            return false;
        }

        /// <summary>
        /// Gets the index of an entry whose bytes in <paramref name="writer"/> equal the
        /// <paramref name="length"/> bytes at <paramref name="location"/>.
        /// </summary>
        public bool TryGet(
            ChunkedArrayWriter writer,
            int hash,
            int location,
            int length,
            out int existingIndex)
        {
            var bucket = GetBucket(hash);

            for (var probe = 0; probe < ProbeCount; probe++)
            {
                var start = bucket * _bucketSize;
                var end = start + _bucketSize;

                for (var s = start; s < end; s++)
                {
                    ref var entry = ref _table[s];

                    if (entry.Index == 0)
                    {
                        existingIndex = -1;
                        return false;
                    }

                    if (entry.Hash == hash
                        && entry.Length == length
                        && writer.SequenceEqual(entry.Location, location, length))
                    {
                        existingIndex = entry.Index - 1;
                        return true;
                    }
                }

                // a full bucket continues in its neighbor
                bucket ^= 1;
            }

            existingIndex = -1;
            return false;
        }

        /// <summary>
        /// Gets the index of an entry whose variable value set in <paramref name="valueSets"/>
        /// has <paramref name="values"/>.
        /// </summary>
        public bool TryGet(
            ImmutableArray<VariableValues> valueSets,
            JsonSegment values,
            out int existingIndex)
        {
            var hash = values.GetHashCode();
            var length = values.Length;
            var bucket = GetBucket(hash);

            for (var probe = 0; probe < ProbeCount; probe++)
            {
                var start = bucket * _bucketSize;
                var end = start + _bucketSize;

                for (var s = start; s < end; s++)
                {
                    ref var entry = ref _table[s];

                    if (entry.Index == 0)
                    {
                        existingIndex = -1;
                        return false;
                    }

                    if (entry.Hash == hash
                        && entry.Length == length
                        && valueSets[entry.Index - 1].Values.Equals(values))
                    {
                        existingIndex = entry.Index - 1;
                        return true;
                    }
                }

                // a full bucket continues in its neighbor
                bucket ^= 1;
            }

            existingIndex = -1;
            return false;
        }

        /// <summary>
        /// Adds an entry. The entry is not added when its bucket and the neighbor of that bucket are
        /// full and the table already has at least two buckets per entry, so a later lookup of the
        /// same key misses.
        /// </summary>
        public void Add(int hash, int index, int location, int length)
        {
            while (!TryInsert(hash, index, location, length))
            {
                if (_bucketCount >= 2 * _count)
                {
                    return;
                }

                Grow();
            }

            _count++;
        }

        /// <summary>
        /// Replaces the table with one of the default size when its slot capacity exceeds
        /// <paramref name="maxEntryCount"/>.
        /// </summary>
        public void Trim(int maxEntryCount)
        {
            if (_table.Length <= maxEntryCount)
            {
                return;
            }

            ArrayPool<Entry>.Shared.Return(_table);
            _table = RentClearedTable(DefaultBucketCount * _bucketSize);
            SetBucketCount(DefaultBucketCount);
            _count = 0;
            ResetClearState();
        }

        public void Dispose()
        {
            if (_table.Length > 0)
            {
                ArrayPool<Entry>.Shared.Return(_table);
                _table = [];
            }

            if (_writtenSlots.Length > 0)
            {
                ArrayPool<int>.Shared.Return(_writtenSlots);
                _writtenSlots = [];
            }

            _count = 0;
            ResetClearState();
        }

        /// <summary>
        /// Gets the bucket that an entry with <paramref name="hash"/> is added to first. Its neighbor
        /// is the bucket whose index differs in the lowest bit.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int GetBucket(int hash)
            => (int)(((uint)hash * BucketMultiplier) >> _bucketShift);

        /// <summary>
        /// Sets the number of buckets, which must be a power of two.
        /// </summary>
        private void SetBucketCount(int bucketCount)
        {
            Debug.Assert(BitOperations.IsPow2(bucketCount) && bucketCount >= ProbeCount);

            _bucketCount = bucketCount;
            _bucketShift = GetBucketShift(bucketCount);
        }

        /// <summary>
        /// Gets the number of bits by which a multiplied hash is shifted to get a bucket of a
        /// table with <paramref name="bucketCount"/> buckets.
        /// </summary>
        private static int GetBucketShift(int bucketCount)
            => 32 - BitOperations.Log2((uint)bucketCount);

        private bool TryInsert(int hash, int index, int location, int length)
        {
            var bucket = GetBucket(hash);

            for (var probe = 0; probe < ProbeCount; probe++)
            {
                var start = bucket * _bucketSize;
                var end = start + _bucketSize;

                for (var s = start; s < end; s++)
                {
                    ref var entry = ref _table[s];

                    if (entry.Index == 0)
                    {
                        RecordWrittenSlot(s);

                        entry.Hash = hash;
                        entry.Index = index + 1;
                        entry.Location = location;
                        entry.Length = length;
                        return true;
                    }
                }

                // a full bucket continues in its neighbor
                bucket ^= 1;
            }

            return false;
        }

        private void Grow()
        {
            var oldTable = _table;
            var oldTotal = _bucketCount * _bucketSize;
            var newBucketCount = _bucketCount * 2;
            var newTotal = newBucketCount * _bucketSize;
            var newTable = RentClearedTable(newTotal);

            SetBucketCount(newBucketCount);
            _table = newTable;
            _clearFullTable = true;
            _writtenCount = 0;

            try
            {
                for (var i = 0; i < oldTotal; i++)
                {
                    var entry = oldTable[i];

                    if (entry.Index != 0)
                    {
                        // the two buckets that replace an old bucket receive its entries only
                        var inserted = TryInsert(entry.Hash, entry.Index - 1, entry.Location, entry.Length);
                        Debug.Assert(inserted, "The buckets that replace an old bucket have room for its entries.");
                    }
                }
            }
            finally
            {
                ArrayPool<Entry>.Shared.Return(oldTable);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void Resize(int totalSize)
        {
            var newTable = RentClearedTable(totalSize);
            var oldTable = _table;
            _table = newTable;
            ArrayPool<Entry>.Shared.Return(oldTable);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void RecordWrittenSlot(int slot)
        {
            if (_clearFullTable)
            {
                return;
            }

            if (_writtenCount == TrackedSlotCapacity)
            {
                _clearFullTable = true;
                _writtenCount = 0;
                return;
            }

            if (_writtenSlots.Length == 0)
            {
                RentWrittenSlots();
            }

            _writtenSlots[_writtenCount++] = slot;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void RentWrittenSlots()
            => _writtenSlots = ArrayPool<int>.Shared.Rent(TrackedSlotCapacity);

        private void ClearPreviousEntries()
        {
            if (_clearFullTable)
            {
                _table.AsSpan(0, _bucketCount * _bucketSize).Clear();
            }
            else
            {
                for (var i = 0; i < _writtenCount; i++)
                {
                    _table[_writtenSlots[i]] = default;
                }
            }

            _count = 0;
            ResetClearState();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void ResetClearState()
        {
            _writtenCount = 0;
            _clearFullTable = false;
        }

        private static Entry[] RentClearedTable(int minimumLength)
        {
            var table = ArrayPool<Entry>.Shared.Rent(minimumLength);
            table.AsSpan().Clear();
            return table;
        }

        private static int NextPowerOfTwo(int n)
        {
            n--;
            n |= n >> 1;
            n |= n >> 2;
            n |= n >> 4;
            n |= n >> 8;
            n |= n >> 16;
            return n + 1;
        }

        private struct Entry
        {
            public int Hash;
            public int Index;    // 1-based (0 = empty)
            public int Location;
            public int Length;
        }
    }

    /// <summary>
    /// The targets of a lookup that ran without a variable set for each of them.
    /// </summary>
    private readonly record struct UnmappedTargets(
        int OperationId,
        SelectionPath[] SelectionSets,
        HashSet<CompactPath> MappedPaths,
        HashSet<CompactPath>? WithheldPaths,
        ResultSelectionSet ResultSelectionSet);
}
