using System.Collections.Immutable;
using System.Diagnostics;
using System.Reactive.Disposables;
using System.Runtime.InteropServices;
using HotChocolate.Execution;
using HotChocolate.Fusion.Diagnostics;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Execution.Nodes;

public sealed class OperationExecutionNode : ExecutionNode
{
    private readonly OperationRequirement[] _requirements;
    private readonly string[] _forwardedVariables;
    private readonly ResultSelectionSet _resultSelectionSet;
    private readonly ExecutionNodeCondition[] _conditions;
    private readonly ExecutionNodeCondition[][] _conditionAlternatives;
    private readonly bool _requiresFileUpload;
    private readonly OperationSourceText _operation;
    private readonly Utf8OperationDocument _operationDocument;
    private readonly string? _lookupTypeName;
    private readonly string? _schemaName;
    private readonly SelectionPath _target;
    private readonly SelectionPath _source;
    private OperationResultShape? _resultShape;

    internal OperationExecutionNode(
        int id,
        OperationSourceText operation,
        string? lookupTypeName,
        string? schemaName,
        SelectionPath target,
        SelectionPath source,
        OperationRequirement[] requirements,
        string[] forwardedVariables,
        ResultSelectionSet resultSelectionSet,
        ExecutionNodeCondition[] conditions,
        ExecutionNodeCondition[][] conditionAlternatives,
        bool requiresFileUpload)
    {
        Id = id;
        _operation = operation;
        _operationDocument = Utf8GraphQLOperationParser.Parse(operation.Value, ParserOptions.Trusted);
        _lookupTypeName = lookupTypeName;
        _schemaName = schemaName;
        _target = target;
        _source = source;
        _requirements = requirements;
        _forwardedVariables = forwardedVariables;
        _resultSelectionSet = resultSelectionSet;
        _conditions = conditions;
        _conditionAlternatives = conditionAlternatives;
        _requiresFileUpload = requiresFileUpload;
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
    public OperationSourceText Operation => _operation;

    /// <summary>
    /// Gets the parsed syntax tree of the operation source text.
    /// </summary>
    internal Utf8OperationDocument OperationDocument => _operationDocument;

    /// <summary>
    /// Gets the name of the type that the body of the operation's single root selection is
    /// selected on, or <c>null</c> when the operation is not a lookup.
    /// </summary>
    internal string? LookupTypeName => _lookupTypeName;

    /// <summary>
    /// Gets the result selection set fulfilled by this operation.
    /// </summary>
    internal ResultSelectionSet ResultSelectionSet => _resultSelectionSet;

    /// <inheritdoc />
    public override string? SchemaName => _schemaName;

    /// <summary>
    /// Gets the path to the selection set for which this operation fetches data.
    /// </summary>
    public SelectionPath Target => _target;

    /// <summary>
    /// Gets the path to the local selection set (the selection set within the source schema request)
    /// to extract the data from.
    /// </summary>
    public SelectionPath Source => _source;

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

    internal ImmutableArray<string> GetForwardedVariablesArray()
        => ImmutableCollectionsMarshal.AsImmutableArray(_forwardedVariables);

    /// <summary>
    /// Gets whether this operation contains one or more variables
    /// that contain the Upload scalar.
    /// </summary>
    public bool RequiresFileUpload => _requiresFileUpload;

    protected override async ValueTask<ExecutionStatus> OnExecuteAsync(
        OperationPlanContext context,
        CancellationToken cancellationToken = default)
    {
        var diagnosticEvents = context.DiagnosticEvents;
        var reusedCount = 0;
        var variables = context.GetEntityReuseCandidates(Id) is { } candidates
            ? context.CreateVariableValueSets([_target], _forwardedVariables, _requirements, candidates, out reusedCount)
            : context.CreateVariableValueSets(_target, _forwardedVariables, _requirements);

        if (variables.Length == 0 && (_requirements.Length > 0 || _forwardedVariables.Length > 0))
        {
            // When every entity was taken from the result, the node completed its work.
            if (reusedCount > 0)
            {
                return ExecutionStatus.Success;
            }

            context.TrackNothingToFetch(this);
            return ExecutionStatus.Skipped;
        }

        var schemaName = _schemaName ?? context.GetDynamicSchemaName(this);
        context.TrackVariableValueSets(this, variables);

        var results = new SourceSchemaResultCollector(initialCapacity: Math.Max(variables.Length, 2));

        try
        {
            // we execute the GraphQL request against a source schema
            var client = context.GetClient(schemaName, _operation.Type);
            using var clientScope = diagnosticEvents.ExecuteSourceSchemaRequest(context, this, schemaName);

            // we read the responses from the response stream.
            if (client is HttpSourceSchemaClient httpClient
                && HttpSourceSchemaClient.CanExecuteBuffered(_operation.Type, _requiresFileUpload))
            {
                await httpClient
                    .ExecuteBufferedAsync(context, CreateRequest(schemaName, variables), results, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await foreach (var result in client
                    .ExecuteAsync(context, CreateRequest(schemaName, variables), cancellationToken)
                    .ConfigureAwait(false))
                {
                    results.OnResult(0, result);
                }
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

            // if there is an error, we need to make sure that the pooled buffers for the JsonDocuments
            // are returned to the pool.
            results.DisposeResults();
            context.AddErrors(exception, variables, _resultSelectionSet);
            return ExecutionStatus.Failed;
        }

        var hasSomeErrors = results.HasErrors;
        var pendingMerge = default(PendingMerge);
        var hasPendingMerge = false;

        try
        {
            if (results.Buffer is { } buffer)
            {
                pendingMerge = PendingMerge.Multiple(
                    this,
                    schemaName,
                    _source,
                    _resultSelectionSet,
                    variables,
                    buffer,
                    results.Count,
                    hasSomeErrors);
                hasPendingMerge = true;
            }
            else if (results.Single is { } singleResult)
            {
                pendingMerge = PendingMerge.Single(
                    this,
                    schemaName,
                    _source,
                    _resultSelectionSet,
                    variables,
                    singleResult,
                    hasSomeErrors);
                hasPendingMerge = true;
            }

            if (hasPendingMerge)
            {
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
            context.AddErrors(exception, variables, _resultSelectionSet);
            return ExecutionStatus.Failed;
        }

        return hasSomeErrors ? ExecutionStatus.PartialSuccess : ExecutionStatus.Success;
    }

    private OperationResultShape InitializeResultShape()
    {
        var created = OperationResultShape.Create(_operationDocument);
        return Interlocked.CompareExchange(ref _resultShape, created, null) ?? created;
    }

    private SourceSchemaClientRequest CreateRequest(string schemaName, ImmutableArray<VariableValues> variables)
        => new()
        {
            Node = this,
            SchemaName = schemaName,
            OperationType = _operation.Type,
            OperationSourceText = _operation,
            Variables = variables,
            RequiresFileUpload = _requiresFileUpload,
            OperationDocument = _operationDocument,
            LookupTypeName = _lookupTypeName,
            ForwardedVariables = GetForwardedVariablesArray(),
            ResultShape = _resultShape ?? InitializeResultShape()
        };

    protected override IDisposable CreateScope(OperationPlanContext context)
    {
        var schemaName = _schemaName ?? context.GetDynamicSchemaName(this);
        return context.DiagnosticEvents.ExecuteOperationNode(context, this, schemaName);
    }

    internal async ValueTask<SubscriptionResult> SubscribeAsync(
        OperationPlanContext context,
        CancellationToken cancellationToken)
    {
        var variables = context.CreateVariableValueSets(_target, _forwardedVariables, _requirements);

        var schemaName = _schemaName ?? context.GetDynamicSchemaName(this);

        context.TrackVariableValueSets(this, variables);

        var request = new SourceSchemaClientRequest
        {
            Node = this,
            SchemaName = schemaName,
            OperationType = _operation.Type,
            OperationSourceText = _operation,
            Variables = variables,
            OperationDocument = _operationDocument
        };

        var subscriptionId = SubscriptionId.Next();
        var clientScope = context.RequestContext.CreateClientScope();
        var subscriptionScope = context.DiagnosticEvents.ExecuteSubscription(
            context.RequestContext,
            subscriptionId);
        ISourceSchemaSubscription started;

        try
        {
            started = await clientScope
                .GetClient(schemaName, request.OperationType)
                .StartSubscriptionAsync(context, request, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try
            {
                await clientScope.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception disposalException)
            {
                context.DiagnosticEvents.RequestError(context.RequestContext, disposalException);
            }

            subscriptionScope.Dispose();

            // A cancelled request ends the start as cancelled, whatever the start threw.
            cancellationToken.ThrowIfCancellationRequested();

            if (ex is GraphQLException { Errors.Count: > 0 } graphQLException)
            {
                return SubscriptionResult.Failed(subscriptionId, graphQLException.Errors);
            }

            context.DiagnosticEvents.SourceSchemaTransportError(context, this, schemaName, ex);
            var error = ErrorHelper.SubscriptionStartError(ex);
            return SubscriptionResult.Failed(subscriptionId, [error]);
        }

        var subscription = new ScopedSubscription(started, clientScope, subscriptionScope);
        var stream = new SubscriptionEnumerable(
            context,
            this,
            schemaName,
            subscriptionId,
            subscription,
            context.DiagnosticEvents);

        return SubscriptionResult.Success(subscriptionId, stream, subscription);
    }

    /// <summary>
    /// A started subscription together with the client scope it was started from and the
    /// diagnostic scope of the subscription. Disposing it releases all three, once.
    /// </summary>
    private sealed class ScopedSubscription(
        ISourceSchemaSubscription subscription,
        ISourceSchemaClientScope clientScope,
        IDisposable subscriptionScope)
        : ISourceSchemaSubscription
    {
        private int _disposed;

        public IAsyncEnumerable<SourceSchemaResult> ReadEventsAsync(
            CancellationToken cancellationToken)
            => subscription.ReadEventsAsync(cancellationToken);

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
            {
                return;
            }

            try
            {
                await subscription.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    await clientScope.DisposeAsync().ConfigureAwait(false);
                }
                finally
                {
                    subscriptionScope.Dispose();
                }
            }
        }
    }

    private sealed class SubscriptionEnumerable : IAsyncEnumerable<EventMessageResult>
    {
        private readonly OperationPlanContext _context;
        private readonly OperationExecutionNode _node;
        private readonly string _schemaName;
        private readonly ulong _subscriptionId;
        private readonly ISourceSchemaSubscription _subscription;
        private readonly IFusionExecutionDiagnosticEvents _diagnosticEvents;

        public SubscriptionEnumerable(
            OperationPlanContext context,
            OperationExecutionNode node,
            string schemaName,
            ulong subscriptionId,
            ISourceSchemaSubscription subscription,
            IFusionExecutionDiagnosticEvents diagnosticEvents)
        {
            _context = context;
            _node = node;
            _schemaName = schemaName;
            _subscriptionId = subscriptionId;
            _subscription = subscription;
            _diagnosticEvents = diagnosticEvents;
        }

        public IAsyncEnumerator<EventMessageResult> GetAsyncEnumerator(
            CancellationToken cancellationToken = default)
            => new SubscriptionEnumerator(
                _context,
                _node,
                _schemaName,
                _subscriptionId,
                _subscription,
                _diagnosticEvents,
                cancellationToken);
    }

    private sealed class SubscriptionEnumerator : IAsyncEnumerator<EventMessageResult>
    {
        private readonly ulong _subscriptionId;
        private readonly OperationPlanContext _context;
        private readonly OperationExecutionNode _node;
        private readonly string _schemaName;
        private readonly ISourceSchemaSubscription _subscription;
        private readonly IAsyncEnumerator<SourceSchemaResult> _eventEnumerator;
        private readonly IFusionExecutionDiagnosticEvents _diagnosticEvents;
        private readonly CancellationToken _cancellationToken;
        private readonly SourceSchemaResult[] _resultBuffer = new SourceSchemaResult[1];
        private readonly SubscriptionArenaSource _eventArenaSource = new();
        private bool _completed;
        private bool _disposed;

        public SubscriptionEnumerator(
            OperationPlanContext context,
            OperationExecutionNode node,
            string schemaName,
            ulong subscriptionId,
            ISourceSchemaSubscription subscription,
            IFusionExecutionDiagnosticEvents diagnosticEvents,
            CancellationToken cancellationToken)
        {
            _context = context;
            _node = node;
            _schemaName = schemaName;
            _subscriptionId = subscriptionId;
            _subscription = subscription;
            _diagnosticEvents = diagnosticEvents;
            _cancellationToken = cancellationToken;
            _eventEnumerator = subscription
                .ReadEventsAsync(cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
        }

        public EventMessageResult Current { get; private set; } = null!;

        public async ValueTask<bool> MoveNextAsync()
        {
            if (_completed || _cancellationToken.IsCancellationRequested)
            {
                Current = null!;
                return false;
            }

            bool hasResult;
            var received = false;
            var arenaBound = false;
            IDisposable? scope = null;
            long? start = null;
            var arenaBefore = _eventArenaSource.Arena;

            try
            {
                _context.SetActiveEventArenaSource(_eventArenaSource);
                hasResult = await _eventEnumerator.MoveNextAsync().ConfigureAwait(false);

                // From here the event arena is owned by this enumerator: the source has marked it
                // transferred and it finally will no longer dispose it. If anything between here and
                // the event arena being bound and registered as the active arena throws, the arena
                // must be disposed on the failure path below.
                received = hasResult;

                if (hasResult)
                {
                    scope = _diagnosticEvents.ExecuteSubscriptionNode(_context, _node, _schemaName, _subscriptionId);
                    start = Stopwatch.GetTimestamp();
                    var item = _eventEnumerator.Current;

                    if (!item.HasDataEntry
                        && item.CreateRequestErrors() is { IsEmpty: false } requestErrors)
                    {
                        // The source schema rejected the request inside its stream. The errors are
                        // read, so nothing of the item reaches the plan and its arena is released.
                        _completed = true;
                        Current = new EventMessageResult(
                            _node.Id,
                            Activity.Current,
                            ExecutionStatus.Success,
                            scope,
                            start.Value,
                            Stopwatch.GetTimestamp(),
                            Exception: null,
                            VariableValueSets: [])
                        {
                            RequestErrors = requestErrors
                        };

                        received = false;
                        item.Dispose();
                        ((IDisposable)_eventArenaSource.Arena).Dispose();
                        return true;
                    }

                    _resultBuffer[0] = item;

                    // Bind the event arena as the active arena before adding the event's result, so the
                    // event document and the result built for it share one arena and that arena travels
                    // with the delivered result. No event ever carries a second arena. This runs inside
                    // the try so a failure while binding the arena disposes it on the failure path
                    // instead of leaving it to the finalizer.
                    _context.SetActiveEventArena(_eventArenaSource.Arena);
                    arenaBound = true;

                    _context.AddPartialResults(_node._source, _resultBuffer, _node._resultSelectionSet, containsErrors: true);

                    Current = new EventMessageResult(
                        _node.Id,
                        Activity.Current,
                        ExecutionStatus.Success,
                        scope,
                        start.Value,
                        Stopwatch.GetTimestamp(),
                        Exception: null,
                        VariableValueSets: _context.GetVariableValueSets(_node));
                    return true;
                }
            }
            catch (Exception exception)
            {
                // An event was received but its result was never delivered, so dispose the parsed
                // result document to return its pooled tracking arrays.
                if (received)
                {
                    _eventEnumerator.Current.Dispose();
                }

                // An arena minted during this failed iteration is owned by this enumerator until it
                // is bound as the active event arena. An arena carried over from a prior delivered
                // event is still owned by that result.
                var arena = _eventArenaSource.Arena;
                var arenaMinted = !ReferenceEquals(arena, arenaBefore);

                // A cancellation signalled on the subscription token while the transport read
                // was in flight (client abort or shutdown) is the same graceful teardown as
                // observing the token before the read, not a subscription event error.
                if (exception is OperationCanceledException
                    && _cancellationToken.IsCancellationRequested)
                {
                    if (arenaMinted)
                    {
                        ((IDisposable)arena).Dispose();
                    }

                    scope?.Dispose();
                    _completed = true;
                    Current = null!;
                    return false;
                }

                // Any other failure ends the subscription with a single terminal error result. The
                // error result is built on its own event arena, like every delivered event, so the
                // arena travels with that result. A minted arena that was never bound is released
                // and replaced by a fresh one; a bound arena stays the active arena.
                _completed = true;

                if (!arenaBound)
                {
                    if (arenaMinted)
                    {
                        ((IDisposable)arena).Dispose();
                    }

                    _context.SetActiveEventArena(_eventArenaSource.GetNextArena());
                }

                _context.DiagnosticEvents.SubscriptionEventError(
                    _context,
                    _node,
                    _schemaName,
                    _subscriptionId,
                    exception);
                _context.AddErrors(
                    ErrorBuilder.FromException(exception).Build(),
                    _node._resultSelectionSet,
                    Path.Root);

                Current = new EventMessageResult(
                    _node.Id,
                    Activity.Current,
                    ExecutionStatus.Failed,
                    scope ?? Disposable.Empty,
                    start ?? Stopwatch.GetTimestamp(),
                    Stopwatch.GetTimestamp(),
                    Exception: exception,
                    VariableValueSets: _context.GetVariableValueSets(_node));
                return true;
            }

            _completed = true;
            Current = null!;
            return false;
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            await _eventEnumerator.DisposeAsync().ConfigureAwait(false);
            await _subscription.DisposeAsync().ConfigureAwait(false);
        }
    }
}
