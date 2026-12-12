using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using HotChocolate.Buffers;
using HotChocolate.Execution.Processing;
using HotChocolate.Features;
using HotChocolate.Fetching;
using Microsoft.Extensions.ObjectPool;

namespace HotChocolate.Execution;

internal sealed class DefaultRequestExecutor : IRequestExecutor
{
    private readonly IServiceProvider _applicationServices;
    private readonly RequestDelegate _requestDelegate;
    private readonly ObjectPool<PooledRequestContext> _contextPool;
    private readonly DefaultRequestContextAccessor _contextAccessor;
    private readonly IRequestContextEnricher[] _enricher;
    private List<Task>? _taskList;

    public DefaultRequestExecutor(
        ISchemaDefinition schema,
        IServiceProvider applicationServices,
        RequestDelegate requestDelegate,
        ObjectPool<PooledRequestContext> requestContextPool,
        DefaultRequestContextAccessor contextAccessor,
        ulong version)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(applicationServices);
        ArgumentNullException.ThrowIfNull(requestContextPool);
        ArgumentNullException.ThrowIfNull(contextAccessor);

        Schema = schema;
        Version = version;

        _requestDelegate = requestDelegate;
        _applicationServices = applicationServices;
        _contextPool = requestContextPool;
        _contextAccessor = contextAccessor;

        var list = new List<IRequestContextEnricher>();
        CollectEnricher(applicationServices, list);
        CollectEnricher(schema.Services, list);
        _enricher = [.. list];

        static void CollectEnricher(IServiceProvider services, List<IRequestContextEnricher> list)
        {
            var enricher = services.GetService<IEnumerable<IRequestContextEnricher>>();

            if (enricher is not null)
            {
                list.AddRange(enricher);
            }
        }
    }

    /// <summary>
    /// Gets the schema definition that this request executor is configured for.
    /// </summary>
    public ISchemaDefinition Schema { get; }

    /// <summary>
    /// Gets the version of the request executor.
    /// </summary>
    public ulong Version { get; }

    /// <summary>
    /// Get the feature collection used to store additional
    /// state for custom executor features.
    /// </summary>
    public IFeatureCollection Features { get; } = new FeatureCollection();

    /// <summary>
    /// Executes a single GraphQL <see cref="IOperationRequest"/> and returns the
    /// <see cref="IExecutionResult"/> produced by the configured request pipeline.
    /// </summary>
    /// <param name="request">
    /// The operation request to execute.
    /// </param>
    /// <param name="cancellationToken">
    /// A token used to cancel the execution.
    /// </param>
    public Task<IExecutionResult> ExecuteAsync(
        IOperationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteAsync(request, true, null, cancellationToken);
    }

    private async Task<IExecutionResult> ExecuteAsync(
        IOperationRequest request,
        bool scopeDataLoader,
        int? requestIndex,
        CancellationToken cancellationToken)
    {
        IServiceScope? scope = null;
        var requestServices = request.Services;

        if (requestServices is null)
        {
            scope = request.Features.TryGet(out IServiceScopeFactory? serviceScopeFactory)
                ? serviceScopeFactory.CreateScope()
                : _applicationServices.CreateScope();
            requestServices = scope.ServiceProvider;
        }

        if (scopeDataLoader)
        {
            // we ensure that at the beginning of each execution there is a fresh batching scope.
            requestServices.InitializeDataLoaderScope();
        }

        var context = _contextPool.Get();

        try
        {
            context.Initialize(
                Schema,
                Version,
                request,
                requestIndex ?? -1,
                requestServices,
                cancellationToken);

            EnrichContext(context);

            _contextAccessor.RequestContext = context;

            context.AttachMemory(new MemoryArena());

            await _requestDelegate(context).ConfigureAwait(false);

            if (context.Result is null)
            {
                throw new InvalidOperationException(
                    "The request pipeline is expected to produce an execution result.");
            }

            // a request batch item refused before execution carries its request index.
            if (requestIndex.HasValue
                && context.Result is OperationResult { RequestIndex: null } operationResult)
            {
                operationResult.SetRequestIndex(requestIndex.Value);
            }

            // transfer ownership of the request memory to the result so it is disposed when the
            // result is disposed. On the error path the arena stays attached and the pool reset
            // disposes it.
            if (context.TryDetachMemory() is { } memory)
            {
                context.Result.RegisterForCleanup(memory);
            }

            if (scope is null)
            {
                var localContext = context;

                if (context.Result.IsStreamResult())
                {
                    context.Result.RegisterForCleanup(() => _contextPool.Return(localContext));
                    context = null;
                }

                return localContext.Result;
            }

            if (context.Result.IsStreamResult())
            {
                var localContext = context;
                context.Result.RegisterForCleanup(scope);
                context.Result.RegisterForCleanup(() => _contextPool.Return(localContext));
                scope = null;
                context = null;
                return localContext.Result;
            }

            return context.Result;
        }
        finally
        {
            // prevent stale request context from leaking after the pooled instance is returned.
            _contextAccessor.RequestContext = null!;

            if (context is not null)
            {
                _contextPool.Return(context);
            }

            if (scope is IAsyncDisposable asyncScope)
            {
                await asyncScope.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                scope?.Dispose();
            }
        }
    }

    /// <summary>
    /// Executes a batch of GraphQL operation requests and returns an
    /// <see cref="IResponseStream"/> that yields each individual
    /// <see cref="OperationResult"/> as it becomes available.
    /// </summary>
    /// <param name="requestBatch">
    /// The batch of operation requests.
    /// </param>
    /// <param name="cancellationToken">
    /// A token used to cancel the execution.
    /// </param>
    public Task<IResponseStream> ExecuteBatchAsync(
        OperationRequestBatch requestBatch,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requestBatch);

        // Batch items that produce a stream or a result batch are unwrapped and their inner
        // results are forwarded into this stream. The forwarded results are backed by the
        // wrapper's memory, so the wrappers must stay alive until the consumer has processed
        // all results; we dispose them once the batch response stream itself is disposed.
        var unwrappedResults = new ConcurrentQueue<IExecutionResult>();

        var response = new ResponseStream(
            () => CreateResponseStream(requestBatch, unwrappedResults, cancellationToken),
            ExecutionResultKind.BatchResult);

        response.RegisterForCleanup(async () =>
        {
            while (unwrappedResults.TryDequeue(out var unwrapped))
            {
                await unwrapped.DisposeAsync().ConfigureAwait(false);
            }
        });

        return Task.FromResult<IResponseStream>(response);
    }

    private async IAsyncEnumerable<OperationResult> CreateResponseStream(
        OperationRequestBatch requestBatch,
        ConcurrentQueue<IExecutionResult> unwrappedResults,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        IServiceScope? scope = null;
        var requestServices = requestBatch.Services;

        if (requestServices is null)
        {
            scope = requestBatch.Features.TryGet(out IServiceScopeFactory? serviceScopeFactory)
                ? serviceScopeFactory.CreateScope()
                : _applicationServices.CreateScope();
            requestServices = scope.ServiceProvider;
        }

        // we ensure that at the start of each execution, there is a fresh batching scope.
        requestServices.InitializeDataLoaderScope();

        try
        {
            await foreach (var result in
                ExecuteBatchStream(requestBatch, requestServices, unwrappedResults, ct).ConfigureAwait(false))
            {
                yield return result;
            }
        }
        finally
        {
            if (scope is IAsyncDisposable asyncScope)
            {
                await asyncScope.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                scope?.Dispose();
            }
        }
    }

    private async IAsyncEnumerable<OperationResult> ExecuteBatchStream(
        OperationRequestBatch requestBatch,
        IServiceProvider services,
        ConcurrentQueue<IExecutionResult> unwrappedResults,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var requests = requestBatch.Requests;
        var requestCount = requests.Count;
        var tasks = Interlocked.Exchange(ref _taskList, null) ?? new List<Task>(requestCount);

        var completed = new BatchResultQueue(requestCount);

        for (var i = 0; i < requestCount; i++)
        {
            tasks.Add(ExecuteBatchItemAsync(WithServices(requests[i], services), i, completed, unwrappedResults, ct));
        }

        List<OperationResult>? results = null;

        while (completed.Read(ref results, out var signal))
        {
            if (signal is not null)
            {
                await signal;
                continue;
            }

            // the results leave the stream in the order in which they were completed.
            for (var i = 0; i < results!.Count; i++)
            {
                yield return results[i];
            }

            results.Clear();
        }

        if (completed.FailedItem >= 0)
        {
            await tasks[completed.FailedItem].ConfigureAwait(false);
        }

        // if our list is not overly large, we try to reuse it
        // for the next batch execution.
        if (requestCount <= 1024)
        {
            tasks.Clear();
            Interlocked.CompareExchange(ref _taskList, tasks, null);
        }
    }

    private static IOperationRequest WithServices(
        IOperationRequest request,
        IServiceProvider services)
    {
        switch (request)
        {
            case OperationRequest op:
                if (ReferenceEquals(op.Services, services))
                {
                    return op;
                }
                return op.WithServices(services);

            case VariableBatchRequest vb:
                if (ReferenceEquals(vb.Services, services))
                {
                    return vb;
                }
                return vb.WithServices(services);

            default:
                throw new InvalidOperationException("Unexpected request type.");
        }
    }

    private async Task ExecuteBatchItemAsync(
        IOperationRequest request,
        int requestIndex,
        BatchResultQueue completed,
        ConcurrentQueue<IExecutionResult> unwrappedResults,
        CancellationToken cancellationToken)
    {
        var failed = true;

        try
        {
            var result = await ExecuteAsync(request, false, requestIndex, cancellationToken).ConfigureAwait(false);
            await UnwrapBatchItemResultAsync(result, completed, unwrappedResults, cancellationToken)
                .ConfigureAwait(false);
            failed = false;
        }
        finally
        {
            completed.CompleteItem(requestIndex, failed);
        }
    }

    private static async Task UnwrapBatchItemResultAsync(
        IExecutionResult result,
        BatchResultQueue completed,
        ConcurrentQueue<IExecutionResult> unwrappedResults,
        CancellationToken cancellationToken)
    {
        switch (result)
        {
            case OperationResult singleResult:
                completed.Enqueue(singleResult);
                break;

            case IResponseStream stream:
            {
                // the forwarded items are backed by the stream wrapper's memory, so the wrapper
                // is disposed with the batch response stream, not here.
                unwrappedResults.Enqueue(stream);

                await foreach (var item in stream
                    .ReadResultsAsync()
                    .WithCancellation(cancellationToken)
                    .ConfigureAwait(false))
                {
                    completed.Enqueue(item);
                }

                break;
            }

            case OperationResultBatch resultBatch:
            {
                // the forwarded items are backed by the batch wrapper's memory, so the wrapper
                // is disposed with the batch response stream, not here.
                unwrappedResults.Enqueue(resultBatch);

                List<Task>? tasks = null;
                foreach (var item in resultBatch.Results)
                {
                    if (item is OperationResult singleItem)
                    {
                        completed.Enqueue(singleItem);
                    }
                    else
                    {
                        (tasks ??= []).Add(
                            UnwrapBatchItemResultAsync(
                                item,
                                completed,
                                unwrappedResults,
                                cancellationToken));
                    }
                }

                if (tasks is not null)
                {
                    await Task.WhenAll(tasks).ConfigureAwait(false);
                }

                break;
            }

            default:
                throw new InvalidOperationException(
                    "The request pipeline is expected to produce an execution result.");
        }
    }

    private void EnrichContext(RequestContext context)
    {
        if (_enricher.Length == 0)
        {
            return;
        }

        foreach (var enricher in _enricher)
        {
            enricher.Enrich(context);
        }
    }

    /// <summary>
    /// Holds the results that the items of a request batch have completed, in the order of their
    /// completion, until the single reader of the batch response stream takes them.
    /// </summary>
    private sealed class BatchResultQueue(int itemCount)
    {
#if NET9_0_OR_GREATER
        private readonly Lock _sync = new();
#else
        private readonly object _sync = new();
#endif
        private List<OperationResult>? _results;
        private AsyncManualResetEvent? _signal;
        private int _runningItems = itemCount;
        private int _failedItem = -1;
        private bool _isWaiting;

        /// <summary>
        /// Gets the index of the failed item with the highest index, or -1 if no item has failed.
        /// </summary>
        public int FailedItem
        {
            get
            {
                lock (_sync)
                {
                    return _failedItem;
                }
            }
        }

        /// <summary>
        /// Adds a completed result and wakes the reader if it waits.
        /// </summary>
        public void Enqueue(OperationResult result)
        {
            AsyncManualResetEvent? signal;

            lock (_sync)
            {
                (_results ??= []).Add(result);
                signal = TakeSignal();
            }

            signal?.Set();
        }

        /// <summary>
        /// Marks the item with the given request index as ended. A failed item ends the stream.
        /// </summary>
        public void CompleteItem(int index, bool failed)
        {
            AsyncManualResetEvent? signal = null;

            lock (_sync)
            {
                _runningItems--;

                if (failed && index > _failedItem)
                {
                    _failedItem = index;
                }

                // an item that ends wakes the reader only if the stream ends with it.
                if (failed || _runningItems == 0)
                {
                    signal = TakeSignal();
                }
            }

            signal?.Set();
        }

        /// <summary>
        /// Moves the results that wait into <paramref name="buffer"/>, which must be empty or <c>null</c>.
        /// If no result waits, <paramref name="signal"/> is the signal to await before the next read, or
        /// the method returns <c>false</c> if an item has failed or all items have ended.
        /// </summary>
        public bool Read(ref List<OperationResult>? buffer, out AsyncManualResetEvent? signal)
        {
            lock (_sync)
            {
                signal = null;

                if (_results is { Count: > 0 })
                {
                    (buffer, _results) = (_results, buffer);
                    return true;
                }

                if (_failedItem >= 0 || _runningItems == 0)
                {
                    return false;
                }

                signal = _signal ??= new AsyncManualResetEvent();
                signal.Reset();
                _isWaiting = true;
                return true;
            }
        }

        /// <summary>
        /// Returns the signal of the waiting reader and marks it as woken, or <c>null</c> if the reader
        /// does not wait.
        /// </summary>
        private AsyncManualResetEvent? TakeSignal()
        {
            if (!_isWaiting)
            {
                return null;
            }

            _isWaiting = false;
            return _signal;
        }
    }
}
