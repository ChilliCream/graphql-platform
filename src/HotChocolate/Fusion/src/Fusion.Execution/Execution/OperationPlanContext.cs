using System.Buffers;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Features;
using HotChocolate.Fusion.Diagnostics;
using HotChocolate.Fusion.Execution.ApolloFederation;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Execution.Results;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Execution;

/// <summary>
/// Provides the execution context for a single Fusion operation plan execution.
/// </summary>
public sealed partial class OperationPlanContext : IFeatureProvider, IAsyncDisposable
{
    private static readonly JsonOperationPlanFormatter s_planFormatter = new();
    private static readonly TimeSpan s_clientScopeMaxAge = TimeSpan.FromHours(4);
    private NodeCompletionSet?[] _nodesToComplete = [];
    private int _dependentBitsetWordCount;
    private string?[] _schemaNames = [];
    private ImmutableArray<VariableValues>[] _variableValueSets = [];
    private Uri?[] _transportUris = [];
    private string?[] _transportContentTypes = [];
    private List<IOperationPlanNode>?[] _skippedDefinitions = [];
    private bool[] _nothingToFetch = [];
    private Dictionary<int, Exception>?[] _batchRequestErrors = [];
    private readonly IFusionExecutionDiagnosticEvents _diagnosticEvents;
    private readonly FetchResultStore _resultStore;
    private ImmutableArray<VariableValues> _requirementValues;
    private HashSet<string>? _requirementKeys;
    private readonly ExecutionState _executionState;
    private readonly INodeIdParser _nodeIdParser;
    private readonly IErrorHandler _errorHandler;
    private bool _collectTelemetry;
    private EntityReuseCandidateMap? _entityReuseCandidateMap;
    private bool _usesDynamicSchemaNames;
    private bool _usesBatchNodes;
#pragma warning disable IDE0370 // Remove unnecessary suppression
    private ISourceSchemaClientScope _clientScope = default!;
#pragma warning restore IDE0370 // Remove unnecessary suppression
    private string? _traceId;
    private long _start;
    private long _clientScopeCreatedAt;
    private int _disposed;
    private int _activeNodeSlotCount;
    private int _nodeSlotCapacity;
    private int _variableIndex;
    private MemoryArena? _memory;
    private readonly FixedMemoryArenaSource _memorySource = new();
#pragma warning disable IDE0370 // Remove unnecessary suppression
    private IMemoryArenaSource _currentMemorySource = default!;
#pragma warning restore IDE0370 // Remove unnecessary suppression
    internal OperationPlanContextPool? _pool;

    /// <summary>
    /// Gets the operation plan being executed.
    /// </summary>
#pragma warning disable IDE0370 // Remove unnecessary suppression
    public IOperationPlan OperationPlan { get; private set; } = default!;
#pragma warning restore IDE0370 // Remove unnecessary suppression

    /// <summary>
    /// Gets the coerced variable values for the current request.
    /// </summary>
#pragma warning disable IDE0370 // Remove unnecessary suppression
    public IVariableValueCollection Variables { get; private set; } = default!;
#pragma warning restore IDE0370 // Remove unnecessary suppression

    /// <summary>
    /// Gets the policy evaluation result of the variable set being executed.
    /// </summary>
    internal PolicyEvaluationResult PolicyEvaluationResult { get; private set; } = PolicyEvaluationResult.Empty;

    /// <summary>
    /// Gets the schema definition associated with this execution.
    /// </summary>
    public ISchemaDefinition Schema => RequestContext.Schema;

    /// <summary>
    /// Gets the request context for the current request.
    /// </summary>
#pragma warning disable IDE0370 // Remove unnecessary suppression
    public RequestContext RequestContext { get; private set; } = default!;
#pragma warning restore IDE0370 // Remove unnecessary suppression

    /// <summary>
    /// Gets the source schema client scope used to obtain HTTP clients for downstream subgraphs.
    /// </summary>
    public ISourceSchemaClientScope ClientScope => _clientScope;

    /// <summary>
    /// Gets the memory arena that backs the documents produced during this operation plan execution.
    /// </summary>
    internal MemoryArena Memory
    {
        get
        {
            if (_memory is null)
            {
                throw new InvalidOperationException(
                    "The operation plan context is not associated with a memory arena.");
            }

            return _memory;
        }
    }

    /// <summary>
    /// Gets the memory arena source for the request-scoped streams produced during this execution.
    /// The source returns the arena that backs the documents produced during this operation plan
    /// execution.
    /// </summary>
    internal IMemoryArenaSource MemorySource
    {
        get
        {
            if (_currentMemorySource is null)
            {
                throw new InvalidOperationException(
                    "The operation plan context is not associated with a memory arena.");
            }

            return _currentMemorySource;
        }
    }

    internal void SetActiveEventArena(IMemoryArena eventArena)
    {
        ArgumentNullException.ThrowIfNull(eventArena);
        var memory = _memory = (MemoryArena)eventArena;
        _memorySource.Set(memory);
        _resultStore.Reset(memory);
        _currentMemorySource = _memorySource;
    }

    internal void SetActiveEventArenaSource(IMemoryArenaSource eventArenaSource)
    {
        ArgumentNullException.ThrowIfNull(eventArenaSource);
        _currentMemorySource = eventArenaSource;
    }

    internal ExecutionState ExecutionState => _executionState;

    /// <summary>
    /// Gets the error handler of the schema this context executes against.
    /// </summary>
    internal IErrorHandler ErrorHandler => _errorHandler;

    internal bool IsNodeSkipped(int nodeId)
        => _executionState.IsNodeSkipped(nodeId);

    /// <summary>
    /// Gets the include condition flags for the current request.
    /// </summary>
    public ConditionFlags IncludeConditionFlags { get; private set; }

    /// <summary>
    /// Gets the defer condition flags for the current request.
    /// </summary>
    public ConditionFlags DeferConditionFlags { get; private set; }

    /// <summary>
    /// Gets include condition flags word 0 for the current request.
    /// This property exposes conditions 0-63 only.
    /// </summary>
    [Obsolete("Use IncludeConditionFlags instead. This property only exposes conditions 0-63.")]
    public ulong IncludeFlags => IncludeConditionFlags.Word0;

    /// <summary>
    /// Gets defer condition flags word 0 for the current request.
    /// This property exposes conditions 0-63 only.
    /// </summary>
    [Obsolete("Use DeferConditionFlags instead. This property only exposes conditions 0-63.")]
    public ulong DeferFlags => DeferConditionFlags.Word0;

    /// <summary>
    /// Gets a value indicating whether operation plan telemetry is being collected for this request.
    /// </summary>
    public bool CollectTelemetry => _collectTelemetry;

    /// <summary>
    /// Gets or sets whether the execution token is canceled within <see cref="ExecutionDeadline.MaxTimeout"/>
    /// of the start of any source schema request that this execution sends.
    /// </summary>
    internal bool HasExecutionDeadline { get; set; }

    /// <summary>
    /// Gets the feature collection associated with the current request.
    /// </summary>
    public IFeatureCollection Features => RequestContext.Features;

    /// <summary>
    /// Gets the execution traces collected during plan execution.
    /// Only populated when <see cref="CollectTelemetry"/> is <c>true</c>.
    /// </summary>
    public ImmutableDictionary<int, ExecutionNodeTrace> Traces { get; internal set; } = [];

    /// <summary>
    /// Gets the diagnostic events handler for the Fusion execution pipeline.
    /// </summary>
    public IFusionExecutionDiagnosticEvents DiagnosticEvents => _diagnosticEvents;

    internal void EnqueueForExecution(ExecutionNode node, ExecutionNode dependentNode)
    {
        var nodeId = node.Id;
        var nodeCompletionSet = _nodesToComplete[nodeId];

        if (nodeCompletionSet is null)
        {
            var newSet = new NodeCompletionSet(_dependentBitsetWordCount);
            nodeCompletionSet = Interlocked.CompareExchange(ref _nodesToComplete[nodeId], newSet, null) ?? newSet;
        }

        nodeCompletionSet.Add(dependentNode);
    }

    internal ImmutableArray<ExecutionNode> GetDependentsToExecute(ExecutionNode node)
    {
        var nodeCompletionSet = _nodesToComplete[node.Id];
        return nodeCompletionSet?.GetSnapshot() ?? default;
    }

    internal void TrackSkippedDefinition(ExecutionNode node, IOperationPlanNode skippedDefinition)
    {
        var nodeId = node.Id;
        var list = _skippedDefinitions[nodeId];

        if (list is null)
        {
            list = [];
            _skippedDefinitions[nodeId] = list;
        }

        list.Add(skippedDefinition);
    }

    internal ImmutableArray<IOperationPlanNode> GetSkippedDefinitions(ExecutionNode node)
    {
        var list = _skippedDefinitions[node.Id];

        if (list is null or { Count: 0 })
        {
            return [];
        }

        var array = new IOperationPlanNode[list.Count];

        for (var i = 0; i < list.Count; i++)
        {
            array[i] = list[i];
        }

        return ImmutableCollectionsMarshal.AsImmutableArray(array);
    }

    /// <summary>
    /// Records that the node completes without a request because none of its targets has an entity to fetch.
    /// The node must report <see cref="ExecutionStatus.Skipped"/> right after.
    /// </summary>
    internal void TrackNothingToFetch(ExecutionNode node)
        => _nothingToFetch[node.Id] = true;

    /// <summary>
    /// Returns whether the node had nothing to fetch, and clears the record.
    /// </summary>
    internal bool TakeNothingToFetch(ExecutionNode node)
    {
        ref var nothingToFetch = ref _nothingToFetch[node.Id];

        if (!nothingToFetch)
        {
            return false;
        }

        nothingToFetch = false;
        return true;
    }

    // Records a transport failure that a batch fallback isolated to a single
    // request. The consuming batch node surfaces the recorded cause for the
    // request that has no result, instead of reporting a generic protocol error.
    internal void TrackBatchRequestError(ExecutionNode node, int requestIndex, Exception error)
    {
        var nodeId = node.Id;
        var errors = _batchRequestErrors[nodeId];

        if (errors is null)
        {
            errors = [];
            _batchRequestErrors[nodeId] = errors;
        }

        errors[requestIndex] = error;
    }

    internal bool TryGetBatchRequestError(
        ExecutionNode node,
        int requestIndex,
        [NotNullWhen(true)] out Exception? error)
    {
        var errors = _batchRequestErrors[node.Id];

        if (errors is not null && errors.TryGetValue(requestIndex, out error))
        {
            return true;
        }

        error = null;
        return false;
    }

    internal void SetDynamicSchemaName(ExecutionNode node, string schemaName)
        => _schemaNames[node.Id] = schemaName;

    /// <summary>
    /// Gets the dynamically resolved schema name for the specified execution node.
    /// </summary>
    /// <param name="node">The execution node whose schema name to retrieve.</param>
    /// <returns>The schema name assigned to the node.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no schema name has been assigned to the node.
    /// </exception>
    public string GetDynamicSchemaName(ExecutionNode node)
    {
        var schemaName = _schemaNames[node.Id];

        if (!string.IsNullOrEmpty(schemaName))
        {
            return schemaName;
        }

        throw new InvalidOperationException(
            $"Expected to find a schema name for a dynamic operation node '{node.Id}'.");
    }

    internal bool TryGetNodeLookupSchemaForType(string typeName, [NotNullWhen(true)] out string? schemaName)
        => RequestContext.Schema.Features.GetRequired<NodeFallbackLookup>()
            .TryGetNodeLookupSchemaForType(typeName, out schemaName);

    internal void TrackVariableValueSets(ExecutionNode node, ImmutableArray<VariableValues> variableValueSets)
    {
        if (!CollectTelemetry || variableValueSets.IsEmpty)
        {
            return;
        }

        // The paths of these variable value sets wrap pooled segment arrays that the
        // result store reclaims once the node's results are merged, after which a later
        // node rents and overwrites them, and the values live in memory that the variable
        // writer of the result store may write again. The trace outlives both, so it must
        // own detached copies of the paths and values.
        var memory = Memory;
        var detached = new VariableValues[variableValueSets.Length];

        for (var i = 0; i < variableValueSets.Length; i++)
        {
            var variableValueSet = variableValueSets[i];
            detached[i] = variableValueSet with
            {
                Path = variableValueSet.Path.Detach(),
                AdditionalPaths = variableValueSet.AdditionalPaths.Detach(),
                Values = variableValueSet.Values.Detach(memory)
            };
        }

        _variableValueSets[node.Id] = ImmutableCollectionsMarshal.AsImmutableArray(detached);
    }

    internal ImmutableArray<VariableValues> GetVariableValueSets(ExecutionNode node)
    {
        if (!CollectTelemetry)
        {
            return [];
        }

        var variableValueSets = _variableValueSets[node.Id];
        return variableValueSets.IsDefault ? [] : variableValueSets;
    }

    internal void TrackTransport(ExecutionNode node, Uri? uri, string? contentType)
    {
        if (!CollectTelemetry)
        {
            return;
        }

        _transportUris[node.Id] = uri;
        _transportContentTypes[node.Id] = contentType;
    }

    internal (Uri? Uri, string? ContentType) GetTransportDetails(ExecutionNode node)
    {
        if (!CollectTelemetry)
        {
            return (null, null);
        }

        return (_transportUris[node.Id], _transportContentTypes[node.Id]);
    }

    internal void CompleteNode(ExecutionNodeResult result)
        => _executionState.EnqueueForCompletion(result);

    internal void EnqueuePendingMerge(PendingMerge merge)
        => _executionState.EnqueueMerge(merge);

    /// <summary>
    /// Enqueues a pending merge without signaling the executor.
    /// The node must report its completion afterwards, which signals the executor.
    /// </summary>
    internal void EnqueuePendingMergeBeforeCompletion(PendingMerge merge)
        => _executionState.EnqueueMergeBeforeCompletion(merge);

    internal ImmutableArray<VariableValues> CreateVariableValueSets(
        SelectionPath selectionSet,
        ReadOnlySpan<string> forwardedVariables,
        ReadOnlySpan<OperationRequirement> requirements)
    {
        ArgumentNullException.ThrowIfNull(selectionSet);

        if (requirements.Length == 0)
        {
            if (forwardedVariables.Length == 0)
            {
                if (selectionSet.IsRoot)
                {
                    return [];
                }

                return [_resultStore.CreateVariableValueSets(ToResultPath(selectionSet), [])];
            }

            return [_resultStore.CreateVariableValueSets(CompactPath.Root, Variables, forwardedVariables)];
        }
        else
        {
            var importedMatchCount = CountImportedRequirementKeys(requirements);

            if (importedMatchCount == 0)
            {
                var variableValues = GetPathThroughVariables(forwardedVariables);
                return _resultStore.CreateVariableValueSets(selectionSet, variableValues, requirements);
            }

            if (importedMatchCount != requirements.Length)
            {
                // Planner-invariant guard. CollectParentScopeRequirements makes _requirementKeys
                // the union of every parent-dependent node's full requirement list, so a single
                // node's requirements are either all imported or none imported. A partial overlap
                // means the planner produced a shape this routing layer is not built to handle.
                throw CreateMixedScopeException(requirements);
            }

            if (forwardedVariables.Length == 0 && requirements.Length == _requirementKeys!.Count)
            {
                return _requirementValues;
            }

            var variableValuesFromSnapshot = GetPathThroughVariables(forwardedVariables);
            return _resultStore.CreateVariableValueSetsFromSnapshot(
                _requirementValues,
                _requirementKeys!,
                variableValuesFromSnapshot,
                requirements);
        }
    }

    /// <summary>
    /// Gets the reuse candidates of a lookup in the executing plan, or <c>null</c> if the
    /// lookup always fetches its entities.
    /// </summary>
    internal EntityReuseCandidateList? GetEntityReuseCandidates(int lookupId)
        => _entityReuseCandidateMap?.GetCandidates(lookupId);

    /// <summary>
    /// Creates the variable value sets of a lookup and fills the targets whose entity the result
    /// already holds. <paramref name="reusedCount"/> is the number of entities that were filled.
    /// </summary>
    internal ImmutableArray<VariableValues> CreateVariableValueSets(
        ReadOnlySpan<SelectionPath> selectionSets,
        ReadOnlySpan<string> forwardedVariables,
        ReadOnlySpan<OperationRequirement> requiredData,
        EntityReuseCandidateList? candidates,
        out int reusedCount)
    {
        reusedCount = 0;

        if (candidates is null
            || requiredData.Length == 0
            || forwardedVariables.Length > 0
            || CountImportedRequirementKeys(requiredData) > 0)
        {
            return CreateVariableValueSets(selectionSets, forwardedVariables, requiredData);
        }

        return _resultStore.CreateVariableValueSets(
            selectionSets,
            GetPathThroughVariables(forwardedVariables),
            requiredData,
            candidates,
            out reusedCount);
    }

    internal ImmutableArray<VariableValues> CreateVariableValueSets(
        ReadOnlySpan<SelectionPath> selectionSets,
        ReadOnlySpan<string> forwardedVariables,
        ReadOnlySpan<OperationRequirement> requiredData)
    {
        if (requiredData.Length == 0)
        {
            if (forwardedVariables.Length == 0)
            {
                return [];
            }

            return [_resultStore.CreateVariableValueSets(CompactPath.Root, Variables, forwardedVariables)];
        }
        else
        {
            var importedMatchCount = CountImportedRequirementKeys(requiredData);

            if (importedMatchCount == 0)
            {
                var variableValues = GetPathThroughVariables(forwardedVariables);
                return _resultStore.CreateVariableValueSets(selectionSets, variableValues, requiredData);
            }

            if (importedMatchCount != requiredData.Length)
            {
                // Planner-invariant guard. CollectParentScopeRequirements makes _requirementKeys
                // the union of every parent-dependent node's full requirement list, so a single
                // node's requirements are either all imported or none imported. A partial overlap
                // means the planner produced a shape this routing layer is not built to handle.
                throw CreateMixedScopeException(requiredData);
            }

            if (forwardedVariables.Length == 0 && requiredData.Length == _requirementKeys!.Count)
            {
                return _requirementValues;
            }

            var variableValuesFromSnapshot = GetPathThroughVariables(forwardedVariables);
            return _resultStore.CreateVariableValueSetsFromSnapshot(
                _requirementValues,
                _requirementKeys!,
                variableValuesFromSnapshot,
                requiredData);
        }
    }

    internal RepresentationValue CreateRepresentationVariableValue(
        SelectionPath selectionSet,
        ReadOnlySpan<string> forwardedVariables,
        ReadOnlySpan<OperationRequirement> requirements,
        ImmutableArray<RepresentationShapeNode> requiredShape,
        string entityTypeName,
        string representationsVariableName)
    {
        ArgumentNullException.ThrowIfNull(selectionSet);

        if (requirements.Length == 0)
        {
            if (forwardedVariables.Length == 0)
            {
                return RepresentationValue.Empty;
            }

            var variableValues = GetPathThroughVariables(forwardedVariables);
            return _resultStore.CreateRepresentationVariableValue(
                selectionSet,
                variableValues,
                requirements,
                requiredShape,
                entityTypeName,
                representationsVariableName);
        }

        var importedMatchCount = CountImportedRequirementKeys(requirements);

        if (importedMatchCount == 0)
        {
            var variableValues = GetPathThroughVariables(forwardedVariables);
            return _resultStore.CreateRepresentationVariableValue(
                selectionSet,
                variableValues,
                requirements,
                requiredShape,
                entityTypeName,
                representationsVariableName);
        }

        if (importedMatchCount != requirements.Length)
        {
            // Planner-invariant guard. CollectParentScopeRequirements makes _requirementKeys
            // the union of every parent-dependent node's full requirement list, so a single
            // node's requirements are either all imported or none imported. A partial overlap
            // means the planner produced a shape this routing layer is not built to handle.
            throw CreateMixedScopeException(requirements);
        }

        var variableValuesFromSnapshot = GetPathThroughVariables(forwardedVariables);
        return _resultStore.CreateRepresentationVariableValueFromSnapshot(
            _requirementValues,
            _requirementKeys!,
            variableValuesFromSnapshot,
            requirements,
            requiredShape,
            entityTypeName,
            representationsVariableName);
    }

    internal RepresentationValue CreateRepresentationVariableValue(
        ReadOnlySpan<SelectionPath> selectionSets,
        ReadOnlySpan<string> forwardedVariables,
        ReadOnlySpan<OperationRequirement> requirements,
        ImmutableArray<RepresentationShapeNode> requiredShape,
        string entityTypeName,
        string representationsVariableName)
    {
        if (requirements.Length == 0)
        {
            return RepresentationValue.Empty;
        }

        var importedMatchCount = CountImportedRequirementKeys(requirements);

        if (importedMatchCount == 0)
        {
            var variableValues = GetPathThroughVariables(forwardedVariables);
            return _resultStore.CreateRepresentationVariableValue(
                selectionSets,
                variableValues,
                requirements,
                requiredShape,
                entityTypeName,
                representationsVariableName);
        }

        if (importedMatchCount != requirements.Length)
        {
            // Planner-invariant guard, see the single-target overload.
            throw CreateMixedScopeException(requirements);
        }

        var variableValuesFromSnapshot = GetPathThroughVariables(forwardedVariables);
        return _resultStore.CreateRepresentationVariableValueFromSnapshot(
            _requirementValues,
            _requirementKeys!,
            variableValuesFromSnapshot,
            requirements,
            requiredShape,
            entityTypeName,
            representationsVariableName);
    }

    /// <summary>
    /// Creates the representations variable of an entity lookup and fills the targets whose entity
    /// the result already holds. <paramref name="reusedCount"/> is the number of entities that were filled.
    /// </summary>
    internal RepresentationValue CreateRepresentationVariableValue(
        ReadOnlySpan<SelectionPath> selectionSets,
        ReadOnlySpan<string> forwardedVariables,
        ReadOnlySpan<OperationRequirement> requirements,
        ImmutableArray<RepresentationShapeNode> requiredShape,
        string entityTypeName,
        string representationsVariableName,
        EntityReuseCandidateList? candidates,
        out int reusedCount)
    {
        reusedCount = 0;

        if (candidates is null
            || requirements.Length == 0
            || forwardedVariables.Length > 0
            || CountImportedRequirementKeys(requirements) > 0)
        {
            return CreateRepresentationVariableValue(
                selectionSets,
                forwardedVariables,
                requirements,
                requiredShape,
                entityTypeName,
                representationsVariableName);
        }

        return _resultStore.CreateRepresentationVariableValue(
            selectionSets,
            GetPathThroughVariables(forwardedVariables),
            requirements,
            requiredShape,
            entityTypeName,
            representationsVariableName,
            candidates,
            out reusedCount);
    }

    /// <summary>
    /// Creates the representations variables of an entity lookup whose requirements read from
    /// contexts. The entities are grouped by equal context values, and every group gets its own
    /// variables.
    /// </summary>
    internal ImmutableArray<RepresentationValue> CreateRepresentationVariableValues(
        ReadOnlySpan<SelectionPath> selectionSets,
        ReadOnlySpan<string> forwardedVariables,
        ReadOnlySpan<OperationRequirement> requirements,
        ImmutableArray<RepresentationShapeNode> requiredShape,
        string entityTypeName,
        string representationsVariableName)
    {
        if (requirements.Length == 0)
        {
            return [];
        }

        var importedMatchCount = CountImportedRequirementKeys(requirements);

        if (importedMatchCount == 0)
        {
            return _resultStore.CreateRepresentationVariableValues(
                selectionSets,
                GetPathThroughVariables(forwardedVariables),
                requirements,
                requiredShape,
                entityTypeName,
                representationsVariableName);
        }

        if (importedMatchCount != requirements.Length)
        {
            // Planner-invariant guard, see the single-target overload.
            throw CreateMixedScopeException(requirements);
        }

        return _resultStore.CreateRepresentationVariableValuesFromSnapshot(
            _requirementValues,
            _requirementKeys!,
            GetPathThroughVariables(forwardedVariables),
            requirements,
            requiredShape,
            entityTypeName,
            representationsVariableName);
    }

    private InvalidOperationException CreateMixedScopeException(
        ReadOnlySpan<OperationRequirement> requirements)
    {
        var imported = new List<string>();
        var local = new List<string>();

        foreach (var requirement in requirements)
        {
            if (_requirementKeys!.Contains(requirement.Key))
            {
                imported.Add(requirement.Key);
            }
            else
            {
                local.Add(requirement.Key);
            }
        }

        return new InvalidOperationException(
            "A deferred incremental plan fetch references a mix of imported parent-sourced and local "
            + "requirement keys. The planner is expected to keep these scopes separate so that "
            + "each fetch sources its requirements from a single scope. Imported parent keys: ["
            + string.Join(", ", imported.Select(static k => $"'{k}'"))
            + "]. Local requested keys: ["
            + string.Join(", ", local.Select(static k => $"'{k}'"))
            + "].");
    }

    private int CountImportedRequirementKeys(ReadOnlySpan<OperationRequirement> requirements)
    {
        if (_requirementKeys is null || _requirementValues.IsDefaultOrEmpty)
        {
            return 0;
        }

        var count = 0;

        foreach (var requirement in requirements)
        {
            if (_requirementKeys.Contains(requirement.Key))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// Sets parent-scope requirement values for this context. Values are copied
    /// into this context and can be resolved without accessing the enclosing
    /// plan scope.
    /// </summary>
    internal void SetRequirements(
        ImmutableArray<VariableValues> parentValues,
        HashSet<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);

        if (parentValues.IsDefaultOrEmpty || keys.Count == 0)
        {
            return;
        }

        _requirementValues = _resultStore.ImportVariableValues(parentValues);
        _requirementKeys = keys;
    }

    /// <summary>
    /// Gets the result store used to resolve requirements for child
    /// incremental plans.
    /// </summary>
    internal FetchResultStore GetResultStoreForChildDefer() => _resultStore;

    /// <summary>
    /// Transfers retained result resources to the supplied
    /// <see cref="OperationResult"/>.
    /// </summary>
    internal void TransferRetainedMemoryTo(OperationResult operationResult)
        => _resultStore.TransferMemoryOwnersTo(operationResult);

    private CompactPath ToResultPath(SelectionPath selectionSet)
    {
        if (selectionSet.IsRoot)
        {
            return CompactPath.Root;
        }

        // CompactPathBuilder can run concurrently across nodes; avoid using the request-local
        // pool here since that pool is synchronized through FetchResultStore's lock.
        Span<int> buffer = stackalloc int[32];
        var builder = new CompactPathBuilder(buffer, pool: null);
        var operation = OperationPlan.Operation;
        var currentSelectionSet = operation.RootSelectionSet;
        Selection? currentSelection = null;

        for (var i = 0; i < selectionSet.Length; i++)
        {
            var segment = selectionSet[i];

            if (segment.Kind is SelectionPathSegmentKind.Root)
            {
                continue;
            }

            if (segment.Kind is SelectionPathSegmentKind.InlineFragment)
            {
                if (currentSelection is null)
                {
                    continue;
                }

                var objectType = Schema.Types.GetType<IObjectTypeDefinition>(segment.Name);
                currentSelectionSet = operation.GetSelectionSet(currentSelection, objectType);
                continue;
            }

            if (!currentSelectionSet.TryGetSelection(segment.Name, out var selection))
            {
                throw new InvalidOperationException(
                    $"Could not resolve selection path segment '{segment.Name}'.");
            }

            builder.AppendField(selection.Id);
            currentSelection = selection;

            if (selection.Type.NamedType() is IObjectTypeDefinition objectTypeForSelection)
            {
                currentSelectionSet = operation.GetSelectionSet(selection, objectTypeForSelection);
            }
        }

        return builder.ToPath();
    }

    internal void AddPartialResult(
        SelectionPath sourcePath,
        SourceSchemaResult result,
        ResultSelectionSet resultSelectionSet,
        bool containsErrors)
    {
        var canExecutionContinue =
            _resultStore.AddPartialResult(sourcePath, result, resultSelectionSet, containsErrors);

        if (!canExecutionContinue)
        {
            ExecutionState.CancelProcessing();
        }
    }

    internal void AddPartialResults(
        SelectionPath sourcePath,
        ReadOnlySpan<SourceSchemaResult> results,
        ResultSelectionSet resultSelectionSet,
        bool containsErrors)
    {
        var canExecutionContinue =
            _resultStore.AddPartialResults(sourcePath, results, resultSelectionSet, containsErrors);

        if (!canExecutionContinue)
        {
            ExecutionState.CancelProcessing();
        }
    }

    internal void AddPartialResults(SourceResultDocument result, ResultSelectionSet resultSelectionSet)
    {
        var canExecutionContinue = _resultStore.AddPartialResults(result, resultSelectionSet);

        if (!canExecutionContinue)
        {
            ExecutionState.CancelProcessing();
        }
    }

    internal void AddRepresentationResult(
        SelectionPath sourcePath,
        SourceSchemaResult result,
        RepresentationValue representation,
        ResultSelectionSet resultSelectionSet,
        bool containsErrors)
    {
        var canExecutionContinue =
            _resultStore.AddRepresentationResult(
                sourcePath,
                result,
                representation,
                resultSelectionSet,
                containsErrors);

        if (!canExecutionContinue)
        {
            ExecutionState.CancelProcessing();
        }
    }

    internal void AddErrors(
        IError error,
        ResultSelectionSet resultSelectionSet,
        params ReadOnlySpan<Path> paths)
    {
        var canExecutionContinue = _resultStore.AddErrors(error, resultSelectionSet, paths);

        if (!canExecutionContinue)
        {
            ExecutionState.CancelProcessing();
        }
    }

    internal void AddErrors(IError error, ResultSelectionSet resultSelectionSet, ReadOnlySpan<CompactPath> paths)
    {
        var canExecutionContinue = _resultStore.AddErrors(error, resultSelectionSet, paths);

        if (!canExecutionContinue)
        {
            ExecutionState.CancelProcessing();
        }
    }

    /// <summary>
    /// Creates the variable value sets of a lookup and completes every target that gets no variable set:
    /// each field of <paramref name="resultSelectionSet"/> on a target that misses a required value
    /// reports that the requirement is not available, and every other non-null field reports a non-null
    /// violation.
    /// </summary>
    /// <returns>
    /// <c>true</c>, if the execution can continue.
    /// <c>false</c>, if the execution was halted.
    /// </returns>
    internal bool TryCreateLookupVariableValueSets(
        ReadOnlySpan<SelectionPath> selectionSets,
        ReadOnlySpan<string> forwardedVariables,
        ReadOnlySpan<OperationRequirement> requirements,
        EntityReuseCandidateList? candidates,
        ResultSelectionSet resultSelectionSet,
        out ImmutableArray<VariableValues> variableValueSets,
        out int reusedCount)
    {
        // Imported requirements carry the variable sets of the enclosing scope, which this
        // result's targets cannot be matched against.
        if (requirements.Length == 0 || CountImportedRequirementKeys(requirements) > 0)
        {
            variableValueSets = CreateVariableValueSets(
                selectionSets,
                forwardedVariables,
                requirements,
                candidates,
                out reusedCount);
            return true;
        }

        variableValueSets = _resultStore.CreateLookupVariableValueSets(
            selectionSets,
            GetPathThroughVariables(forwardedVariables),
            requirements,
            forwardedVariables.Length == 0 ? candidates : null,
            resultSelectionSet,
            out reusedCount,
            out var canExecutionContinue);

        if (!canExecutionContinue)
        {
            ExecutionState.CancelProcessing();
        }

        return canExecutionContinue;
    }

    /// <summary>
    /// Completes the lookup targets of <paramref name="node"/>, which a skipped or failed dependency kept
    /// from running: below a failed dependency, each field reports that its requirement is not available.
    /// </summary>
    internal void CompleteSkippedTargets(ExecutionNode node)
    {
        switch (node)
        {
            case OperationExecutionNode operation:
                if (!ExecutionNode.IsSkipped(Variables, operation.Conditions, operation.ConditionAlternatives))
                {
                    CompleteSkippedTargets(
                        [operation.Target],
                        operation.Requirements,
                        operation.ResultSelectionSet,
                        _executionState.HasFailedDependency(operation));
                }

                break;

            case OperationBatchExecutionNode batch:
                foreach (var operation in batch.Operations)
                {
                    if (!CompleteSkippedTargets(operation))
                    {
                        return;
                    }
                }

                break;
        }
    }

    /// <summary>
    /// Completes the lookup targets of <paramref name="operation"/>, which a skipped or failed dependency
    /// kept from running: below a failed dependency, each field reports that its requirement is not available.
    /// </summary>
    /// <returns>
    /// <c>true</c>, if the execution can continue.
    /// <c>false</c>, if the execution was halted.
    /// </returns>
    internal bool CompleteSkippedTargets(OperationDefinition operation)
    {
        if (ExecutionNode.IsSkipped(Variables, operation.Conditions, operation.ConditionAlternatives))
        {
            return true;
        }

        var hasFailedDependency = _executionState.HasFailedDependency(operation);

        return operation switch
        {
            SingleOperationDefinition single
                => CompleteSkippedTargets(
                    [single.Target],
                    single.Requirements,
                    single.ResultSelectionSet,
                    hasFailedDependency),
            BatchOperationDefinition batch
                => CompleteSkippedTargets(
                    batch.Targets,
                    batch.Requirements,
                    batch.ResultSelectionSet,
                    hasFailedDependency),
            _ => true
        };
    }

    private bool CompleteSkippedTargets(
        ReadOnlySpan<SelectionPath> selectionSets,
        ReadOnlySpan<OperationRequirement> requirements,
        ResultSelectionSet resultSelectionSet,
        bool hasFailedDependency)
    {
        if (requirements.Length == 0 || CountImportedRequirementKeys(requirements) > 0)
        {
            return true;
        }

        if (!_resultStore.CompleteSkippedTargets(selectionSets, requirements, resultSelectionSet, hasFailedDependency))
        {
            ExecutionState.CancelProcessing();
            return false;
        }

        return true;
    }

    internal ImmutableArray<CompactPath> GetResultPaths(SelectionPath selectionSet)
        => _resultStore.GetResultPaths(selectionSet);

    internal PooledArrayWriter CreateRentedBuffer()
        => _resultStore.CreateRentedBuffer();

    internal void Begin(long? start = null, string? traceId = null)
    {
        ResetNodeState();

        if (_collectTelemetry)
        {
            _start = start ?? Stopwatch.GetTimestamp();
            _traceId = traceId ?? Activity.Current?.TraceId.ToHexString();
        }
    }

    internal OperationResult Complete(bool reusable = false, bool retainMemoryForDefer = false)
    {
        _resultStore.FinalizePocketedErrors();

        if (PolicyEvaluationResult.RequiresFinalization)
        {
            _resultStore.FinalizeDeniedSelections(PolicyEvaluationResult);
        }

        _resultStore.FinalizeFailedPaths();

        var environment = Schema.TryGetEnvironment();

        var trace = _collectTelemetry
            ? new OperationPlanTrace
            {
                TraceId = _traceId,
                AppId = environment?.AppId,
                EnvironmentName = environment?.Name,
                Duration = Stopwatch.GetElapsedTime(_start),
                Nodes = Traces
            }
            : null;

        var resultDocument = _resultStore.Result;

        // Deferred responses keep result resources available for incremental
        // plans. If no delivery groups remain active, ownership is transferred
        // to the completed result.
        var operationResult = new OperationResult(
            new OperationResultData(
                resultDocument,
                resultDocument.Data.IsNullOrInvalidated || resultDocument.Data.IsNullMarker,
                resultDocument,
                retainMemoryForDefer ? null : resultDocument),
            _resultStore.Errors?.ToImmutableList())
        {
            RequestIndex = RequestContext.RequestIndex > -1 ? RequestContext.RequestIndex : null,
            VariableIndex = _variableIndex > -1 ? _variableIndex : null
        };

        if (!retainMemoryForDefer)
        {
            // Seal only arenas owned by this completion, like a subscription event arena.
            // Shared request arenas are sealed once at the response boundary.
            if (_memory is { } memory && !ReferenceEquals(memory, RequestContext.Memory))
            {
                memory.Seal();
            }

            // we take over the memory owners from the result context
            // and store them on the response so that the server can
            // dispose them when it disposes of the result itself.
            _resultStore.TransferMemoryOwnersTo(operationResult);
        }

        operationResult.Features.Set(OperationPlan);

        if (OperationPlan is OperationPlan rootPlan
            && RequestContext.ContextData.ContainsKey(ExecutionContextData.IncludeOperationPlan)
            && RequestContext.AllowOperationPlanRequests())
        {
            var writer = new PooledArrayWriter();
            s_planFormatter.Format(writer, rootPlan, trace);
            var value = new RawJsonValue(writer.WrittenMemory);
            operationResult.Extensions = operationResult.Extensions.SetItem(
                "fusion",
                new Dictionary<string, object?> { { "operationPlan", value } });
            operationResult.RegisterForCleanup(writer);
        }

        if (trace is not null)
        {
            operationResult.Features.Set(trace);
        }

        Debug.Assert(
            !resultDocument.Data.IsInvalidated
                || operationResult.Errors.Count > 0,
            "Expected to either valid data or errors");

        // Reuse the child-fetch scope until it ages out; dispose the retired scope with
        // the last result it served.
        if (reusable && Stopwatch.GetElapsedTime(_clientScopeCreatedAt) >= s_clientScopeMaxAge)
        {
            operationResult.RegisterForCleanup(_clientScope);
            _clientScope = RequestContext.CreateClientScope();
            _clientScopeCreatedAt = Stopwatch.GetTimestamp();
        }

        return operationResult;
    }

    private ObjectFieldNode[] GetPathThroughVariables(
        ReadOnlySpan<string> forwardedVariables)
    {
        if (Variables.IsEmpty || forwardedVariables.Length == 0)
        {
            return [];
        }

        var buffer = new ObjectFieldNode[forwardedVariables.Length];
        var count = 0;

        foreach (var variableName in forwardedVariables)
        {
            if (Variables.TryGetValue<IValueNode>(variableName, out var variableValue))
            {
                buffer[count++] = new ObjectFieldNode(variableName, variableValue);
            }
        }

        if (count == 0)
        {
            return [];
        }

        if (count == buffer.Length)
        {
            return buffer;
        }

        return buffer.AsMemory(0, count).ToArray();
    }

    /// <summary>
    /// Gets or creates a source schema client for the specified schema and operation type.
    /// </summary>
    /// <param name="schemaName">The name of the downstream subgraph schema.</param>
    /// <param name="operationType">The GraphQL operation type (query, mutation, subscription).</param>
    /// <returns>The source schema client for communicating with the downstream subgraph.</returns>
    public ISourceSchemaClient GetClient(string schemaName, OperationType operationType)
    {
        ArgumentException.ThrowIfNullOrEmpty(schemaName);

        return ClientScope.GetClient(schemaName, operationType);
    }

    /// <summary>
    /// Tries to extract the type name from a relay-style global node identifier.
    /// </summary>
    /// <param name="id">The global node identifier to parse.</param>
    /// <param name="typeName">When successful, the extracted type name.</param>
    /// <returns><c>true</c> if the type name was successfully extracted; otherwise, <c>false</c>.</returns>
    public bool TryParseTypeNameFromId(string id, [NotNullWhen(true)] out string? typeName)
        => _nodeIdParser.TryParseTypeName(id, out typeName);

    private void ResetNodeState()
    {
        var activeNodeSlotCount = _activeNodeSlotCount;

        if (_usesDynamicSchemaNames)
        {
            Array.Clear(_schemaNames, 0, activeNodeSlotCount);
        }

        if (_usesBatchNodes)
        {
            Array.Clear(_skippedDefinitions, 0, activeNodeSlotCount);
            Array.Clear(_batchRequestErrors, 0, activeNodeSlotCount);
        }

        if (_collectTelemetry)
        {
            Array.Clear(_variableValueSets, 0, activeNodeSlotCount);
            Array.Clear(_transportUris, 0, activeNodeSlotCount);
            Array.Clear(_transportContentTypes, 0, activeNodeSlotCount);
        }

        for (var i = 0; i < activeNodeSlotCount; i++)
        {
            _nodesToComplete[i]?.Reset();
        }
    }

    private void DisposeNodeState(int activeNodeSlotCount)
    {
        for (var i = 0; i < activeNodeSlotCount; i++)
        {
            _nodesToComplete[i]?.Dispose();
        }
    }

    private sealed class NodeCompletionSet(int bitsetWordCount) : IDisposable
    {
        private readonly Lock _sync = new();
        private ExecutionNode[] _dependents = [];
        private ulong[]? _seenDependents;
        private int _count;

        public void Add(ExecutionNode node)
        {
            lock (_sync)
            {
                _seenDependents ??= RentBitset(bitsetWordCount);

                var nodeId = node.Id;
                var index = nodeId >> 6;
                var bit = 1UL << (nodeId & 63);

                if ((_seenDependents[index] & bit) != 0)
                {
                    return;
                }

                _seenDependents[index] |= bit;

                if (_dependents.Length == 0)
                {
                    _dependents = new ExecutionNode[2];
                }
                else if (_count == _dependents.Length)
                {
                    Array.Resize(ref _dependents, _dependents.Length * 2);
                }

                _dependents[_count++] = node;
            }
        }

        public ImmutableArray<ExecutionNode> GetSnapshot()
        {
            lock (_sync)
            {
                if (_count == 0)
                {
                    return [];
                }

                return ImmutableArray.Create(_dependents, 0, _count);
            }
        }

        public void Reset()
        {
            lock (_sync)
            {
                _count = 0;

                if (_seenDependents is not null)
                {
                    Array.Clear(_seenDependents, 0, bitsetWordCount);
                }
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_seenDependents is not null)
                {
                    ArrayPool<ulong>.Shared.Return(_seenDependents, clearArray: true);
                    _seenDependents = null;
                }

                _count = 0;
                _dependents = [];
            }
        }

        private static ulong[] RentBitset(int bitsetWordCount)
        {
            var seenDependents = ArrayPool<ulong>.Shared.Rent(bitsetWordCount);
            Array.Clear(seenDependents, 0, bitsetWordCount);
            return seenDependents;
        }
    }
}
