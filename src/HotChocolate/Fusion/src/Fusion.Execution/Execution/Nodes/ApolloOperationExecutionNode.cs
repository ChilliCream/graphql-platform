using System.Buffers;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.ApolloFederation;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Execution.Nodes;

public sealed class ApolloOperationExecutionNode : ExecutionNode
{
    private static readonly SelectionPath s_entitiesSource =
        SelectionPath.Root.AppendField("_entities");

    private readonly OperationRequirement[] _requirements;
    private readonly string[] _forwardedVariables;
    private readonly ResultSelectionSet _resultSelectionSet;
    private readonly ExecutionNodeCondition[] _conditions;
    private readonly ExecutionNodeCondition[][] _conditionAlternatives;
    private readonly bool _requiresFileUpload;
    private readonly ApolloEntityLookup _lookup;
    private readonly string _schemaName;
    private readonly SelectionPath _target;
    private readonly bool _hasContextRequirements;
    private OperationResultShape? _resultShape;

    private ApolloOperationExecutionNode(
        int id,
        ApolloEntityLookup lookup,
        string schemaName,
        SelectionPath target,
        OperationRequirement[] requirements,
        string[] forwardedVariables,
        ResultSelectionSet resultSelectionSet,
        ExecutionNodeCondition[] conditions,
        ExecutionNodeCondition[][] conditionAlternatives,
        bool requiresFileUpload,
        FusionSchemaDefinition schema)
    {
        ArgumentException.ThrowIfNullOrEmpty(schemaName);

        if (!lookup.RepresentationShape.IsDefault)
        {
            throw new ArgumentException(
                "An Apollo entity lookup must be unmaterialized before node construction.",
                nameof(lookup));
        }

        Id = id;
        lookup = lookup with
        {
            RepresentationShape =
                RepresentationShapeBuilder.Build(
                    lookup.Operation,
                    lookup.EntityTypeName,
                    target,
                    requirements,
                    resultSelectionSet,
                    schema)
        };

        _lookup = lookup;
        _schemaName = schemaName;
        _target = target;
        _requirements = requirements;
        _forwardedVariables = forwardedVariables;
        _resultSelectionSet = resultSelectionSet;
        _conditions = conditions;
        _conditionAlternatives = conditionAlternatives;
        _requiresFileUpload = requiresFileUpload;
        _hasContextRequirements = HasContextRequirements(requirements);
    }

    internal static ApolloOperationExecutionNode CreateFromLookup(
        int id,
        OperationSourceText lookupOperation,
        string schemaName,
        SelectionPath target,
        OperationRequirement[] requirements,
        string[] forwardedVariables,
        ResultSelectionSet resultSelectionSet,
        ExecutionNodeCondition[] conditions,
        ExecutionNodeCondition[][] conditionAlternatives,
        bool requiresFileUpload,
        FusionSchemaDefinition schema)
    {
        var rewritten = LookupEntityQueryRewriter.Rewrite(schema, schemaName, lookupOperation);
        var lookup = new ApolloEntityLookup(
            rewritten.SourceText,
            Utf8GraphQLOperationParser.Parse(rewritten.SourceText.Value, ParserOptions.Trusted),
            rewritten.EntityTypeName,
            rewritten.RepresentationsVariableName,
            RepresentationShape: default);

        return new ApolloOperationExecutionNode(
            id,
            lookup,
            schemaName,
            target,
            requirements,
            forwardedVariables,
            resultSelectionSet,
            conditions,
            conditionAlternatives,
            requiresFileUpload,
            schema);
    }

    internal static ApolloOperationExecutionNode CreateFromParser(
        int id,
        OperationSourceText operation,
        string entityTypeName,
        string schemaName,
        SelectionPath target,
        OperationRequirement[] requirements,
        string[] forwardedVariables,
        ResultSelectionSet resultSelectionSet,
        ExecutionNodeCondition[] conditions,
        ExecutionNodeCondition[][] conditionAlternatives,
        bool requiresFileUpload,
        FusionSchemaDefinition schema)
    {
        ArgumentException.ThrowIfNullOrEmpty(schemaName);

        return new(
            id,
            new ApolloEntityLookup(
                operation,
                Utf8GraphQLOperationParser.Parse(operation.Value, ParserOptions.Trusted),
                entityTypeName,
                LookupEntityQueryRewriter.GetRepresentationsVariableName(operation),
                RepresentationShape: default),
            schemaName,
            target,
            requirements,
            forwardedVariables,
            resultSelectionSet,
            conditions,
            conditionAlternatives,
            requiresFileUpload,
            schema);
    }

    /// <inheritdoc />
    public override int Id { get; }

    /// <inheritdoc />
    public override ExecutionNodeType Type => ExecutionNodeType.Operation;

    /// <inheritdoc />
    public override ReadOnlySpan<ExecutionNodeCondition> Conditions => _conditions;

    /// <inheritdoc />
    public override ReadOnlySpan<ExecutionNodeCondition[]> ConditionAlternatives => _conditionAlternatives;

    /// <summary>
    /// Gets the operation definition that this execution node represents.
    /// </summary>
    public OperationSourceText Operation => _lookup.Operation;

    /// <summary>
    /// Gets the entity lookup that this operation resolves.
    /// </summary>
    internal ApolloEntityLookup Lookup => _lookup;

    /// <summary>
    /// Gets the result selection set fulfilled by this operation.
    /// </summary>
    internal ResultSelectionSet ResultSelectionSet => _resultSelectionSet;

    /// <inheritdoc />
    public override string SchemaName => _schemaName;

    /// <summary>
    /// Gets the path to the selection set for which this operation fetches data.
    /// </summary>
    public SelectionPath Target => _target;

    /// <summary>
    /// Gets the path to the local selection set (the selection set within the source schema request)
    /// to extract the data from.
    /// </summary>
    public SelectionPath Source => s_entitiesSource;

    /// <summary>
    /// Gets the data requirements that are needed to execute this operation.
    /// </summary>
    public ReadOnlySpan<OperationRequirement> Requirements => _requirements;

    internal ImmutableArray<OperationRequirement> GetRequirementsArray()
        => ImmutableCollectionsMarshal.AsImmutableArray(_requirements);

    /// <summary>
    /// Gets the variables that are needed to execute this operation.
    /// </summary>
    public ReadOnlySpan<string> ForwardedVariables => _forwardedVariables;

    /// <summary>
    /// Gets whether this operation contains one or more variables
    /// that contain the Upload scalar.
    /// </summary>
    public bool RequiresFileUpload => _requiresFileUpload;

    protected override ValueTask<ExecutionStatus> OnExecuteAsync(
        OperationPlanContext context,
        CancellationToken cancellationToken = default)
    {
        if (_hasContextRequirements)
        {
            var contextGroups = CreateContextGroups(context, out var withheldPaths);

            if (!withheldPaths.IsEmpty)
            {
                context.AddErrors(
                    ErrorHelper.RequirementNotAvailable(),
                    _resultSelectionSet,
                    withheldPaths.AsSpan());
            }

            if (contextGroups.IsEmpty)
            {
                return ValueTask.FromResult(ExecutionStatus.Skipped);
            }

            return contextGroups.Length > 1
                ? ExecuteContextGroupsAsync(context, contextGroups, cancellationToken)
                : ExecuteEntitiesAsync(context, contextGroups[0], cancellationToken);
        }

        var reusedCount = 0;
        var representation = context.GetEntityReuseCandidates(Id) is { } candidates
            ? context.CreateRepresentationVariableValue(
                [_target],
                _forwardedVariables,
                _requirements,
                _lookup.RepresentationShape,
                _lookup.EntityTypeName,
                _lookup.RepresentationsVariableName,
                candidates,
                out reusedCount)
            : context.CreateRepresentationVariableValue(
                _target,
                _forwardedVariables,
                _requirements,
                _lookup.RepresentationShape,
                _lookup.EntityTypeName,
                _lookup.RepresentationsVariableName);

        if (!representation.WithheldPaths.IsEmpty)
        {
            context.AddErrors(
                ErrorHelper.RequirementNotAvailable(),
                _resultSelectionSet,
                representation.WithheldPaths.AsSpan());
        }

        if (representation.IsEmpty)
        {
            // When every entity was taken from the result, the node completed its work.
            return ValueTask.FromResult(reusedCount > 0 ? ExecutionStatus.Success : ExecutionStatus.Skipped);
        }

        return ExecuteEntitiesAsync(context, representation, cancellationToken);
    }

    private async ValueTask<ExecutionStatus> ExecuteEntitiesAsync(
        OperationPlanContext context,
        RepresentationValue representation,
        CancellationToken cancellationToken)
    {
        var diagnosticEvents = context.DiagnosticEvents;
        var schemaName = _schemaName;

        // The combined representations object must be the request's single
        // variable set so the request is routed as a single operation. The
        // per-entity variable value sets are only created for error attribution.
        var requestVariables = ImmutableArray.Create(
            new VariableValues(CompactPath.Root, representation.Value));
        context.TrackVariableValueSets(this, requestVariables);

        var request = new SourceSchemaClientRequest
        {
            Node = this,
            SchemaName = schemaName,
            OperationType = _lookup.Operation.Type,
            OperationSourceText = _lookup.Operation,
            Variables = requestVariables,
            RequiresFileUpload = false,
            OperationDocument = _lookup.OperationDocument,
            LookupTypeName = _lookup.EntityTypeName,
            ResultShape = _resultShape ?? InitializeResultShape()
        };

        var results = new SourceSchemaResultCollector(initialCapacity: 2);

        try
        {
            var client = context.GetClient(schemaName, _lookup.Operation.Type);
            using var clientScope = diagnosticEvents.ExecuteSourceSchemaRequest(context, this, schemaName);

            if (client is HttpSourceSchemaClient httpClient
                && HttpSourceSchemaClient.CanExecuteBuffered(_lookup.Operation.Type, requiresFileUpload: false))
            {
                await httpClient
                    .ExecuteBufferedAsync(context, request, results, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await foreach (var current in client.ExecuteAsync(context, request, cancellationToken).ConfigureAwait(false))
                {
                    // A second result ends the read, so a source that keeps its stream open is not awaited.
                    if (results.Count > 0)
                    {
                        current.Dispose();
                        throw ThrowHelper.ApolloEntityFetchProducedMultipleResults();
                    }

                    results.OnResult(0, current);
                }
            }

            if (results.Count > 1)
            {
                throw ThrowHelper.ApolloEntityFetchProducedMultipleResults();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // If the execution of the node was cancelled, either the entire request was cancelled
            // or the execution was halted. In both cases we do not want to produce any errors
            // and just exit the node as quickly as possible.
            results.DisposeResults();
            return ExecutionStatus.Failed;
        }
        catch (Exception exception)
        {
            diagnosticEvents.SourceSchemaTransportError(context, this, schemaName, exception);
            results.DisposeResults();

            context.AddErrors(exception, representation.ToVariableValues(), _resultSelectionSet);
            return ExecutionStatus.Failed;
        }

        var result = results.Single;
        var hasSomeErrors = results.HasErrors;
        var pendingMerge = default(PendingMerge);
        var hasPendingMerge = false;

        try
        {
            if (result is not null)
            {
                pendingMerge = PendingMerge.RepresentationSingle(
                    this,
                    schemaName,
                    s_entitiesSource,
                    _resultSelectionSet,
                    representation,
                    result,
                    hasSomeErrors);
                hasPendingMerge = true;

                // ExecuteAsync reports the completion of this node right after we return,
                // and that signal wakes the executor for the merge as well.
                context.EnqueuePendingMergeBeforeCompletion(pendingMerge);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // If the execution of the node was cancelled, either the entire request was cancelled
            // or the execution was halted. In both cases we do not want to produce any errors
            // and just exit the node as quickly as possible.
            if (hasPendingMerge)
            {
                pendingMerge.DisposeUnmerged();
            }

            return ExecutionStatus.Failed;
        }
        catch (Exception exception)
        {
            if (hasPendingMerge)
            {
                pendingMerge.DisposeUnmerged();
            }
            else
            {
                results.DisposeResults();
            }

            diagnosticEvents.SourceSchemaStoreError(context, this, schemaName, exception);
            context.AddErrors(exception, representation.ToVariableValues(), _resultSelectionSet);
            return ExecutionStatus.Failed;
        }

        return hasSomeErrors ? ExecutionStatus.PartialSuccess : ExecutionStatus.Success;
    }

    /// <summary>
    /// Creates one representation per distinct combination of context values of the entities.
    /// </summary>
    private ImmutableArray<RepresentationValue> CreateContextGroups(
        OperationPlanContext context,
        out ImmutableArray<CompactPath> withheldPaths)
    {
        // A lookup that reads a context is never reused, so the planner assigns it no candidates.
        Debug.Assert(
            context.GetEntityReuseCandidates(Id) is null,
            "A lookup that reads a context must not have entity reuse candidates.");

        return context.CreateRepresentationVariableValues(
            [_target],
            _forwardedVariables,
            _requirements,
            _lookup.RepresentationShape,
            _lookup.EntityTypeName,
            _lookup.RepresentationsVariableName,
            out withheldPaths);
    }

    /// <summary>
    /// Sends one <c>_entities</c> request per context group in one transport batch, and merges
    /// the result of each group into the paths of its entities.
    /// </summary>
    private async ValueTask<ExecutionStatus> ExecuteContextGroupsAsync(
        OperationPlanContext context,
        ImmutableArray<RepresentationValue> representations,
        CancellationToken cancellationToken)
    {
        var diagnosticEvents = context.DiagnosticEvents;
        var schemaName = _schemaName;
        var count = representations.Length;
        var resultShape = _resultShape ?? InitializeResultShape();
        var requests = new SourceSchemaClientRequest[count];

        // The combined representations object of a group must be the single variable
        // set of its request so the request is routed as a single operation.
        for (var i = 0; i < requests.Length; i++)
        {
            requests[i] = new SourceSchemaClientRequest
            {
                Node = this,
                SchemaName = schemaName,
                OperationType = _lookup.Operation.Type,
                OperationSourceText = _lookup.Operation,
                Variables = [new VariableValues(CompactPath.Root, representations[i].Value)],
                RequiresFileUpload = false,
                OperationDocument = _lookup.OperationDocument,
                LookupTypeName = _lookup.EntityTypeName,
                ResultShape = resultShape
            };
        }

        if (context.CollectTelemetry)
        {
            var variableValueSets = new VariableValues[count];

            for (var i = 0; i < variableValueSets.Length; i++)
            {
                variableValueSets[i] = requests[i].Variables[0];
            }

            context.TrackVariableValueSets(this, ImmutableCollectionsMarshal.AsImmutableArray(variableValueSets));
        }

        var requestBatch = ImmutableCollectionsMarshal.AsImmutableArray(requests);
        var receivedResults = ArrayPool<bool>.Shared.Rent(count);
        receivedResults.AsSpan(0, count).Clear();
        Exception? transportError = null;

        try
        {
            var sink = new ContextGroupResultSink(
                this,
                context,
                representations,
                receivedResults,
                cancellationToken);

            try
            {
                var client = context.GetClient(schemaName, _lookup.Operation.Type);
                using var clientScope = diagnosticEvents.ExecuteSourceSchemaRequest(context, this, schemaName);

                if (client is HttpSourceSchemaClient httpClient && httpClient.CanExecuteBatchBuffered(requestBatch))
                {
                    await httpClient
                        .ExecuteBatchBufferedAsync(context, requestBatch, sink, cancellationToken)
                        .ConfigureAwait(false);
                }
                else
                {
                    await foreach (var batchResult in client
                        .ExecuteBatchAsync(context, requestBatch, cancellationToken)
                        .ConfigureAwait(false))
                    {
                        if (!sink.OnResult(batchResult.RequestIndex, batchResult.Result))
                        {
                            break;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // If the execution of the node was cancelled, either the entire request was cancelled
                // or the execution was halted. In both cases we do not want to produce any errors
                // and just exit the node as quickly as possible.
                return ExecutionStatus.Failed;
            }
            catch (Exception exception)
            {
                diagnosticEvents.SourceSchemaTransportError(context, this, schemaName, exception);
                transportError = exception;
            }

            if (sink.IsCanceled)
            {
                return ExecutionStatus.Failed;
            }

            // A group without a result failed with the transport, or the source schema
            // did not honor the batch protocol. Groups whose result arrived keep their status.
            var missingCount = 0;

            for (var i = 0; i < count; i++)
            {
                if (receivedResults[i])
                {
                    continue;
                }

                missingCount++;

                if (transportError is not null)
                {
                    context.AddErrors(transportError, representations[i].ToVariableValues(), _resultSelectionSet);
                }
                else if (context.TryGetBatchRequestError(this, i, out var requestError))
                {
                    diagnosticEvents.SourceSchemaTransportError(context, this, schemaName, requestError);
                    context.AddErrors(requestError, representations[i].ToVariableValues(), _resultSelectionSet);
                }
                else
                {
                    context.AddErrors(
                        ThrowHelper.MissingBatchResult(Id),
                        representations[i].ToVariableValues(),
                        _resultSelectionSet);
                }
            }

            if (missingCount == 0)
            {
                return sink.Status;
            }

            return missingCount == count ? ExecutionStatus.Failed : ExecutionStatus.PartialSuccess;
        }
        finally
        {
            ArrayPool<bool>.Shared.Return(receivedResults);
        }
    }

    private static bool HasContextRequirements(OperationRequirement[] requirements)
    {
        foreach (var requirement in requirements)
        {
            if (!requirement.ContextRoots.IsDefaultOrEmpty)
            {
                return true;
            }
        }

        return false;
    }

    private OperationResultShape InitializeResultShape()
    {
        var created = OperationResultShape.Create(_lookup.OperationDocument);
        return Interlocked.CompareExchange(ref _resultShape, created, null) ?? created;
    }

    protected override IDisposable CreateScope(OperationPlanContext context)
    {
        return context.DiagnosticEvents.ExecuteApolloOperationExecutionNode(context, this, _schemaName);
    }

    /// <summary>
    /// Queues the merge of the result of each context group as it arrives and records which
    /// groups received a result. A result that cannot be queued fails its group but not the batch.
    /// </summary>
    private sealed class ContextGroupResultSink(
        ApolloOperationExecutionNode node,
        OperationPlanContext context,
        ImmutableArray<RepresentationValue> representations,
        bool[] receivedResults,
        CancellationToken cancellationToken)
        : ISourceSchemaResultSink
    {
        /// <summary>
        /// Gets the status of the batch from the results received so far.
        /// </summary>
        public ExecutionStatus Status { get; private set; } = ExecutionStatus.Success;

        /// <summary>
        /// Gets whether queueing a result was canceled, which stops reading the batch.
        /// </summary>
        public bool IsCanceled { get; private set; }

        public bool OnResult(int requestIndex, SourceSchemaResult result)
        {
            var hasErrors = result.Errors is not null;
            var pendingMerge = default(PendingMerge);
            var hasPendingMerge = false;

            receivedResults[requestIndex] = true;

            try
            {
                pendingMerge = PendingMerge.RepresentationSingle(
                    node,
                    node._schemaName,
                    s_entitiesSource,
                    node._resultSelectionSet,
                    representations[requestIndex],
                    result,
                    hasErrors);
                hasPendingMerge = true;
                context.EnqueuePendingMerge(pendingMerge);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                if (hasPendingMerge)
                {
                    pendingMerge.DisposeUnmerged();
                }

                IsCanceled = true;
                return false;
            }
            catch (Exception exception)
            {
                if (hasPendingMerge)
                {
                    pendingMerge.DisposeUnmerged();
                }
                else
                {
                    result.Dispose();
                }

                context.DiagnosticEvents.SourceSchemaStoreError(context, node, node._schemaName, exception);
                context.AddErrors(
                    exception,
                    representations[requestIndex].ToVariableValues(),
                    node._resultSelectionSet);
                Status = ExecutionStatus.Failed;
                return true;
            }

            if (hasErrors && Status == ExecutionStatus.Success)
            {
                Status = ExecutionStatus.PartialSuccess;
            }

            return true;
        }
    }
}
