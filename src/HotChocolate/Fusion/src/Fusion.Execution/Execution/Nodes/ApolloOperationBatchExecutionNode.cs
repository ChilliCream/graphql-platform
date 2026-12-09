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

/// <summary>
/// Executes Apollo Federation entity lookups against one source schema, sending each
/// lookup as its own <c>_entities</c> request with its own representations variable
/// in a transport batch. A lookup with several targets sends one deduplicated
/// representation list for all of its targets.
/// </summary>
/// <remarks>
/// Per-definition skipped-dependency drops require the plan builder to wire
/// each operation definition's dependencies. Definitions without wired
/// dependencies are never dropped for skipped dependencies.
/// </remarks>
public sealed class ApolloOperationBatchExecutionNode : ExecutionNode
{
    private static readonly SelectionPath s_entitiesSource =
        SelectionPath.Root.AppendField("_entities");

    private readonly OperationDefinition[] _operations;
    private readonly ApolloEntityLookup[] _lookups;
    private readonly OperationResultShape?[] _resultShapes;
    private readonly string _schemaName;
    private readonly bool _hasContextRequirements;

    private ApolloOperationBatchExecutionNode(
        int id,
        OperationDefinition[] operations,
        ApolloEntityLookup[] lookups,
        FusionSchemaDefinition schema,
        string schemaName)
    {
        Id = id;
        _operations = operations;
        _lookups = new ApolloEntityLookup[lookups.Length];
        _resultShapes = new OperationResultShape?[lookups.Length];
        _schemaName = schemaName;

        for (var i = 0; i < lookups.Length; i++)
        {
            var lookup = lookups[i];

            if (!lookup.RepresentationShape.IsDefault)
            {
                throw new ArgumentException(
                    "An Apollo entity lookup must be unmaterialized before node construction.",
                    nameof(lookups));
            }

            var representationShape = RepresentationShapeBuilder.Build(
                lookup.Operation,
                lookup.EntityTypeName,
                GetPrimaryTarget(operations[i]),
                operations[i].Requirements,
                operations[i].ResultSelectionSet,
                schema);

            _lookups[i] = lookup with { RepresentationShape = representationShape };
            _hasContextRequirements |= HasContextRequirements(operations[i]);
        }
    }

    internal static ApolloOperationBatchExecutionNode CreateFromLookup(
        int id,
        OperationDefinition[] operations,
        FusionSchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(schema);

        var schemaName = ValidateOperations(operations);
        var lookups = new ApolloEntityLookup[operations.Length];

        for (var i = 0; i < operations.Length; i++)
        {
            lookups[i] = RewriteLookup(operations[i].SourceText, schemaName, schema);
        }

        return new ApolloOperationBatchExecutionNode(
            id,
            operations,
            lookups,
            schema,
            schemaName);
    }

    internal static ApolloOperationBatchExecutionNode CreateFromParser(
        int id,
        OperationDefinition[] operations,
        ApolloEntityLookup[] lookups,
        FusionSchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(lookups);
        ArgumentNullException.ThrowIfNull(schema);

        if (operations.Length != lookups.Length)
        {
            throw new ArgumentException(
                "An Apollo entity batch requires one parsed entity lookup per "
                + "operation definition.",
                nameof(lookups));
        }

        var schemaName = ValidateOperations(operations);

        return new ApolloOperationBatchExecutionNode(
            id,
            operations,
            lookups,
            schema,
            schemaName);
    }

    /// <inheritdoc />
    public override int Id { get; }

    /// <inheritdoc />
    public override ExecutionNodeType Type => ExecutionNodeType.OperationBatch;

    /// <inheritdoc />
    public override ReadOnlySpan<ExecutionNodeCondition> Conditions => [];

    /// <inheritdoc />
    public override string SchemaName => _schemaName;

    internal ReadOnlySpan<OperationDefinition> Operations => _operations;

    internal ReadOnlySpan<ApolloEntityLookup> Lookups => _lookups;

    protected override IDisposable CreateScope(OperationPlanContext context)
        => context.DiagnosticEvents.ExecuteApolloOperationBatchExecutionNode(context, this, _schemaName);

    protected override ValueTask<ExecutionStatus> OnExecuteAsync(
        OperationPlanContext context,
        CancellationToken cancellationToken = default)
    {
        // An operation that reads from contexts sends one request per group of entities that
        // share their context values, so it takes the batch path even when it is alone.
        if (_operations.Length == 1 && !_hasContextRequirements)
        {
            return ExecuteSingleAsync(context, cancellationToken);
        }

        return ExecuteBatchAsync(context, cancellationToken);
    }

    private async ValueTask<ExecutionStatus> ExecuteSingleAsync(
        OperationPlanContext context,
        CancellationToken cancellationToken)
    {
        var diagnosticEvents = context.DiagnosticEvents;
        var schemaName = _schemaName;
        var operation = _operations[0];
        var lookup = _lookups[0];

        if (IsSkipped(context, operation) || HasSkippedDependencies(context, operation))
        {
            context.TrackSkippedDefinition(this, operation);
            return ExecutionStatus.Skipped;
        }

        var representation = CreateRepresentationVariableValue(context, operation, lookup, out var reusedCount);
        ReportWithheldEntities(context, operation, representation.WithheldPaths);

        if (representation.IsEmpty)
        {
            // When every entity was taken from the result, the node completed its work.
            if (reusedCount > 0)
            {
                return ExecutionStatus.Success;
            }

            context.TrackSkippedDefinition(this, operation);
            return ExecutionStatus.Skipped;
        }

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
            OperationType = lookup.Operation.Type,
            OperationSourceText = lookup.Operation,
            OperationDocument = lookup.OperationDocument,
            LookupTypeName = lookup.EntityTypeName,
            Variables = requestVariables,
            RequiresFileUpload = false,
            ResultShape = GetResultShape(0)
        };

        var results = new SourceSchemaResultCollector(initialCapacity: 2);

        try
        {
            var client = context.GetClient(schemaName, lookup.Operation.Type);
            using var clientScope = diagnosticEvents.ExecuteSourceSchemaRequest(context, this, schemaName);

            if (client is HttpSourceSchemaClient httpClient
                && HttpSourceSchemaClient.CanExecuteBuffered(lookup.Operation.Type, requiresFileUpload: false))
            {
                await httpClient
                    .ExecuteBufferedAsync(context, request, results, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await foreach (var current in client.ExecuteAsync(context, request, cancellationToken)
                    .ConfigureAwait(false))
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
            results.DisposeResults();
            return ExecutionStatus.Failed;
        }
        catch (Exception exception)
        {
            diagnosticEvents.SourceSchemaTransportError(context, this, schemaName, exception);
            results.DisposeResults();
            context.AddErrors(exception, representation.ToVariableValues(), operation.ResultSelectionSet);
            return ExecutionStatus.Failed;
        }

        var result = results.Single;
        var hasSomeErrors = results.HasErrors;

        if (result is null)
        {
            context.AddErrors(
                ThrowHelper.MissingBatchResult(operation.Id),
                representation.ToVariableValues(),
                operation.ResultSelectionSet);
            return ExecutionStatus.Failed;
        }

        var pendingMerge = default(PendingMerge);
        var hasPendingMerge = false;

        try
        {
            pendingMerge = PendingMerge.RepresentationSingle(
                this,
                schemaName,
                s_entitiesSource,
                operation.ResultSelectionSet,
                representation,
                result,
                hasSomeErrors);
            hasPendingMerge = true;

            // ExecuteAsync reports the completion of this node right after we return,
            // and that signal wakes the executor for the merge as well.
            context.EnqueuePendingMergeBeforeCompletion(pendingMerge);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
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
                result.Dispose();
            }

            diagnosticEvents.SourceSchemaStoreError(context, this, schemaName, exception);
            context.AddErrors(exception, representation.ToVariableValues(), operation.ResultSelectionSet);
            return ExecutionStatus.Failed;
        }

        return hasSomeErrors ? ExecutionStatus.PartialSuccess : ExecutionStatus.Success;
    }

    private async ValueTask<ExecutionStatus> ExecuteBatchAsync(
        OperationPlanContext context,
        CancellationToken cancellationToken)
    {
        var diagnosticEvents = context.DiagnosticEvents;
        var schemaName = _schemaName;

        var requestBuilder = ImmutableArray.CreateBuilder<SourceSchemaClientRequest>(_operations.Length);
        var operationByIndex = ArrayPool<OperationDefinition>.Shared.Rent(_operations.Length);
        var representationByIndex = ArrayPool<RepresentationValue>.Shared.Rent(_operations.Length);
        bool[]? receivedResults = null;
        var operationCount = 0;
        var reusedOperationCount = 0;

        try
        {
            operationCount = BuildRequests(
                context,
                schemaName,
                requestBuilder,
                ref operationByIndex,
                ref representationByIndex,
                out reusedOperationCount);

            if (operationCount == 0)
            {
                // When every entity was taken from the result, the node completed its work.
                return reusedOperationCount > 0 ? ExecutionStatus.Success : ExecutionStatus.Skipped;
            }

            var requests = requestBuilder.DrainToImmutable();

            if (_hasContextRequirements && context.CollectTelemetry)
            {
                var variableValueSets = new VariableValues[requests.Length];

                for (var i = 0; i < variableValueSets.Length; i++)
                {
                    variableValueSets[i] = requests[i].Variables[0];
                }

                context.TrackVariableValueSets(this, ImmutableCollectionsMarshal.AsImmutableArray(variableValueSets));
            }

            // Obtain a transport client for the source schema and stream the batch
            // response. As each individual result arrives, we queue its merge for
            // the executor loop so downstream nodes can consume the data after completion.
            var client = context.GetClient(schemaName, requests[0].OperationType);
            receivedResults = ArrayPool<bool>.Shared.Rent(operationCount);
            receivedResults.AsSpan(0, operationCount).Clear();

            var sink = new EntityBatchResultSink(
                this,
                context,
                schemaName,
                operationByIndex,
                representationByIndex,
                receivedResults,
                cancellationToken);

            using var clientScope = diagnosticEvents.ExecuteSourceSchemaRequest(context, this, schemaName);

            if (client is HttpSourceSchemaClient httpClient && httpClient.CanExecuteBatchBuffered(requests))
            {
                await httpClient
                    .ExecuteBatchBufferedAsync(context, requests, sink, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await foreach (var batchResult in client.ExecuteBatchAsync(context, requests, cancellationToken)
                    .ConfigureAwait(false))
                {
                    if (!sink.OnResult(batchResult.RequestIndex, batchResult.Result))
                    {
                        break;
                    }
                }
            }

            if (sink.IsCanceled)
            {
                return ExecutionStatus.Failed;
            }

            var overallStatus = sink.Status;

            // Verify that the downstream service returned a result for every
            // operation in the batch. A missing result means the service did
            // not implement the batch protocol correctly. We surface this as
            // an error so the issue is easy to diagnose.
            var missingCount = 0;

            for (var i = 0; i < operationCount; i++)
            {
                if (!receivedResults[i])
                {
                    missingCount++;
                    var operation = operationByIndex[i];

                    // A missing result is either a transport failure that the batch
                    // fallback isolated to this request, or a source schema that did
                    // not honor the batch protocol. When a transport failure was
                    // recorded we surface its cause; otherwise we report the missing
                    // batch result.
                    if (context.TryGetBatchRequestError(this, i, out var requestError))
                    {
                        diagnosticEvents.SourceSchemaTransportError(context, this, schemaName, requestError);
                        context.AddErrors(
                            requestError,
                            representationByIndex[i].ToVariableValues(),
                            operation.ResultSelectionSet);
                    }
                    else
                    {
                        context.AddErrors(
                            ThrowHelper.MissingBatchResult(operation.Id),
                            representationByIndex[i].ToVariableValues(),
                            operation.ResultSelectionSet);
                    }
                }
            }

            if (missingCount > 0)
            {
                // Operations whose entities were all taken from the result succeeded without a request.
                overallStatus = missingCount == operationCount && reusedOperationCount == 0
                    ? ExecutionStatus.Failed
                    : ExecutionStatus.PartialSuccess;
            }

            return overallStatus;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ExecutionStatus.Failed;
        }
        catch (Exception exception)
        {
            diagnosticEvents.SourceSchemaTransportError(context, this, schemaName, exception);

            // The transport itself failed, so every operation in the batch is affected.
            // We attach the error to each operation's result selection set.
            for (var i = 0; i < operationCount; i++)
            {
                context.AddErrors(
                    exception,
                    representationByIndex[i].ToVariableValues(),
                    operationByIndex[i].ResultSelectionSet);
            }

            return reusedOperationCount > 0 ? ExecutionStatus.PartialSuccess : ExecutionStatus.Failed;
        }
        finally
        {
            operationByIndex.AsSpan(0, operationCount).Clear();
            representationByIndex.AsSpan(0, operationCount).Clear();
            ArrayPool<OperationDefinition>.Shared.Return(operationByIndex);
            ArrayPool<RepresentationValue>.Shared.Return(representationByIndex);

            if (receivedResults is not null)
            {
                ArrayPool<bool>.Shared.Return(receivedResults);
            }
        }
    }

    private int BuildRequests(
        OperationPlanContext context,
        string schemaName,
        ImmutableArray<SourceSchemaClientRequest>.Builder requestBuilder,
        ref OperationDefinition[] operationByIndex,
        ref RepresentationValue[] representationByIndex,
        out int reusedOperationCount)
    {
        var operationCount = 0;
        reusedOperationCount = 0;

        for (var i = 0; i < _operations.Length; i++)
        {
            var operation = _operations[i];
            var lookup = _lookups[i];

            if (IsSkipped(context, operation))
            {
                context.TrackSkippedDefinition(this, operation);
                continue;
            }

            if (HasSkippedDependencies(context, operation))
            {
                context.TrackSkippedDefinition(this, operation);
                continue;
            }

            if (_hasContextRequirements && HasContextRequirements(operation))
            {
                // A lookup that reads a context is never reused, so the planner assigns it no candidates.
                Debug.Assert(
                    context.GetEntityReuseCandidates(operation.Id) is null,
                    "A lookup that reads a context must not have entity reuse candidates.");

                var groups = CreateContextRepresentationVariableValues(
                    context,
                    operation,
                    lookup,
                    out var withheldPaths);
                ReportWithheldEntities(context, operation, withheldPaths);

                if (groups.IsEmpty)
                {
                    context.TrackSkippedDefinition(this, operation);
                    continue;
                }

                // Every group of entities that share their context values is its own request.
                foreach (var group in groups)
                {
                    requestBuilder.Add(CreateContextGroupRequest(schemaName, lookup, i, group));
                    EnsureCapacity(ref operationByIndex, operationCount + 1, operationCount);
                    EnsureCapacity(ref representationByIndex, operationCount + 1, operationCount);
                    operationByIndex[operationCount] = operation;
                    representationByIndex[operationCount] = group;
                    operationCount++;
                }

                continue;
            }

            var representation = CreateRepresentationVariableValue(context, operation, lookup, out var reusedCount);
            ReportWithheldEntities(context, operation, representation.WithheldPaths);

            if (representation.IsEmpty)
            {
                // An operation whose entities were all taken from the result is not skipped.
                if (reusedCount > 0)
                {
                    reusedOperationCount++;
                }
                else
                {
                    context.TrackSkippedDefinition(this, operation);
                }

                continue;
            }

            // The combined representations object must be the request's single
            // variable set so the request is routed as a single operation. The
            // per-entity variable value sets are only used for error attribution.
            var requestVariables = ImmutableArray.Create(
                new VariableValues(CompactPath.Root, representation.Value));
            context.TrackVariableValueSets(this, requestVariables);

            requestBuilder.Add(new SourceSchemaClientRequest
            {
                Node = this,
                SchemaName = schemaName,
                OperationType = lookup.Operation.Type,
                OperationSourceText = lookup.Operation,
                OperationDocument = lookup.OperationDocument,
                LookupTypeName = lookup.EntityTypeName,
                Variables = requestVariables,
                RequiresFileUpload = false,
                ResultShape = GetResultShape(i)
            });

            // The groups of an operation that reads from contexts can exceed the rented length.
            EnsureCapacity(ref operationByIndex, operationCount + 1, operationCount);
            EnsureCapacity(ref representationByIndex, operationCount + 1, operationCount);
            operationByIndex[operationCount] = operation;
            representationByIndex[operationCount] = representation;
            operationCount++;
        }

        return operationCount;
    }

    private SourceSchemaClientRequest CreateContextGroupRequest(
        string schemaName,
        ApolloEntityLookup lookup,
        int lookupIndex,
        RepresentationValue representation)
        => new()
        {
            Node = this,
            SchemaName = schemaName,
            OperationType = lookup.Operation.Type,
            OperationSourceText = lookup.Operation,
            OperationDocument = lookup.OperationDocument,
            LookupTypeName = lookup.EntityTypeName,

            // The combined representations object must be the request's single
            // variable set so the request is routed as a single operation.
            Variables = [new VariableValues(CompactPath.Root, representation.Value)],
            RequiresFileUpload = false,
            ResultShape = GetResultShape(lookupIndex)
        };

    private static void EnsureCapacity<T>(ref T[] array, int capacity, int count)
    {
        if (array.Length >= capacity)
        {
            return;
        }

        var larger = ArrayPool<T>.Shared.Rent(capacity);
        array.AsSpan(0, count).CopyTo(larger);
        ArrayPool<T>.Shared.Return(array, clearArray: true);
        array = larger;
    }

    private OperationResultShape GetResultShape(int lookupIndex)
    {
        if (_resultShapes[lookupIndex] is { } resultShape)
        {
            return resultShape;
        }

        var created = OperationResultShape.Create(_lookups[lookupIndex].OperationDocument);
        return Interlocked.CompareExchange(ref _resultShapes[lookupIndex], created, null) ?? created;
    }

    protected override bool IsSkipped(OperationPlanContext context)
    {
        if (_operations.Length == 2)
        {
            return IsSkipped(context, _operations[0])
                && IsSkipped(context, _operations[1]);
        }

        if (_operations.Length == 3)
        {
            return IsSkipped(context, _operations[0])
                && IsSkipped(context, _operations[1])
                && IsSkipped(context, _operations[2]);
        }

        if (_operations.Length == 4)
        {
            return IsSkipped(context, _operations[0])
                && IsSkipped(context, _operations[1])
                && IsSkipped(context, _operations[2])
                && IsSkipped(context, _operations[3]);
        }

        foreach (var operation in _operations)
        {
            if (!IsSkipped(context, operation))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSkipped(OperationPlanContext context, OperationDefinition operation)
        => IsSkipped(context.Variables, operation.Conditions, operation.ConditionAlternatives);

    private static bool HasSkippedDependencies(OperationPlanContext context, OperationDefinition operation)
    {
        // A lookup with several targets can still execute as long as at least
        // one dependency delivered data. Targets without data produce no representations.
        if (operation is BatchOperationDefinition)
        {
            if (operation.Dependencies.Length == 0)
            {
                return false;
            }

            foreach (var dep in operation.Dependencies)
            {
                if (!context.IsNodeSkipped(dep.Id))
                {
                    return false;
                }
            }

            return true;
        }

        foreach (var dep in operation.Dependencies)
        {
            if (context.IsNodeSkipped(dep.Id))
            {
                return true;
            }
        }

        return false;
    }

    protected override void OnSealingNode()
    {
        foreach (var operation in _operations)
        {
            operation.Seal();
        }
    }

    private static ApolloEntityLookup RewriteLookup(
        OperationSourceText lookupOperation,
        string schemaName,
        FusionSchemaDefinition schema)
    {
        var rewritten = LookupEntityQueryRewriter.Rewrite(schema, schemaName, lookupOperation);

        return new ApolloEntityLookup(
            rewritten.SourceText,
            Utf8GraphQLOperationParser.Parse(rewritten.SourceText.Value, ParserOptions.Trusted),
            rewritten.EntityTypeName,
            rewritten.RepresentationsVariableName,
            RepresentationShape: default);
    }

    private static RepresentationValue CreateRepresentationVariableValue(
        OperationPlanContext context,
        OperationDefinition operation,
        ApolloEntityLookup lookup,
        out int reusedCount)
    {
        var candidates = context.GetEntityReuseCandidates(operation.Id);

        switch (operation)
        {
            case SingleOperationDefinition single when candidates is null:
                reusedCount = 0;
                return context.CreateRepresentationVariableValue(
                    single.Target,
                    single.ForwardedVariables,
                    single.Requirements,
                    lookup.RepresentationShape,
                    lookup.EntityTypeName,
                    lookup.RepresentationsVariableName);

            case SingleOperationDefinition single:
                return context.CreateRepresentationVariableValue(
                    [single.Target],
                    single.ForwardedVariables,
                    single.Requirements,
                    lookup.RepresentationShape,
                    lookup.EntityTypeName,
                    lookup.RepresentationsVariableName,
                    candidates,
                    out reusedCount);

            case BatchOperationDefinition batch:
                return context.CreateRepresentationVariableValue(
                    batch.Targets,
                    batch.ForwardedVariables,
                    batch.Requirements,
                    lookup.RepresentationShape,
                    lookup.EntityTypeName,
                    lookup.RepresentationsVariableName,
                    candidates,
                    out reusedCount);

            default:
                throw ThrowHelper.UnknownOperationDefinition(operation.GetType());
        }
    }

    private static void ReportWithheldEntities(
        OperationPlanContext context,
        OperationDefinition operation,
        ImmutableArray<CompactPath> withheldPaths)
    {
        if (!withheldPaths.IsEmpty)
        {
            context.AddErrors(
                ErrorHelper.RequirementNotAvailable(),
                operation.ResultSelectionSet,
                withheldPaths.AsSpan());
        }
    }

    private static ImmutableArray<RepresentationValue> CreateContextRepresentationVariableValues(
        OperationPlanContext context,
        OperationDefinition operation,
        ApolloEntityLookup lookup,
        out ImmutableArray<CompactPath> withheldPaths)
    {
        switch (operation)
        {
            case SingleOperationDefinition single:
                return context.CreateRepresentationVariableValues(
                    [single.Target],
                    single.ForwardedVariables,
                    single.Requirements,
                    lookup.RepresentationShape,
                    lookup.EntityTypeName,
                    lookup.RepresentationsVariableName,
                    out withheldPaths);

            case BatchOperationDefinition batch:
                return context.CreateRepresentationVariableValues(
                    batch.Targets,
                    batch.ForwardedVariables,
                    batch.Requirements,
                    lookup.RepresentationShape,
                    lookup.EntityTypeName,
                    lookup.RepresentationsVariableName,
                    out withheldPaths);

            default:
                throw ThrowHelper.UnknownOperationDefinition(operation.GetType());
        }
    }

    private static bool HasContextRequirements(OperationDefinition operation)
    {
        foreach (var requirement in operation.Requirements)
        {
            if (!requirement.ContextRoots.IsDefaultOrEmpty)
            {
                return true;
            }
        }

        return false;
    }

    private static SelectionPath GetPrimaryTarget(OperationDefinition operation)
        => operation switch
        {
            SingleOperationDefinition single => single.Target,
            BatchOperationDefinition batch => batch.Targets[0],
            _ => throw ThrowHelper.UnknownOperationDefinition(operation.GetType())
        };

    /// <summary>
    /// Queues the merge of each result of a batch as it arrives and records which operations
    /// received a result. A result that cannot be queued fails its operation but not the batch.
    /// </summary>
    private sealed class EntityBatchResultSink(
        ApolloOperationBatchExecutionNode node,
        OperationPlanContext context,
        string schemaName,
        OperationDefinition[] operationByIndex,
        RepresentationValue[] representationByIndex,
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
            var op = operationByIndex[requestIndex];
            var hasErrors = result.Errors is not null;

            receivedResults[requestIndex] = true;

            var pendingMerge = default(PendingMerge);
            var hasPendingMerge = false;

            try
            {
                pendingMerge = PendingMerge.RepresentationSingle(
                    node,
                    schemaName,
                    s_entitiesSource,
                    op.ResultSelectionSet,
                    representationByIndex[requestIndex],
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

                context.DiagnosticEvents.SourceSchemaStoreError(context, node, schemaName, exception);
                context.AddErrors(
                    exception,
                    representationByIndex[requestIndex].ToVariableValues(),
                    op.ResultSelectionSet);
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

    private static string ValidateOperations(OperationDefinition[] operations)
    {
        if (operations.Length == 0
            || (operations.Length == 1 && operations[0] is not BatchOperationDefinition))
        {
            throw new ArgumentException(
                "An Apollo entity batch requires at least two operation definitions.",
                nameof(operations));
        }

        var schemaName = operations[0].SchemaName;

        if (string.IsNullOrEmpty(schemaName))
        {
            throw new ArgumentException(
                "An Apollo entity batch requires a statically known source schema name.",
                nameof(operations));
        }

        foreach (var definition in operations)
        {
            if (!string.Equals(definition.SchemaName, schemaName, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    "All operation definitions of an Apollo entity batch must target "
                    + "the same source schema.",
                    nameof(operations));
            }
        }

        return schemaName;
    }
}
