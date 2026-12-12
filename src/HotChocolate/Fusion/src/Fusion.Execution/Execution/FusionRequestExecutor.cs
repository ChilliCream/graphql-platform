using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Features;
using HotChocolate.Fusion.Policies.Auditing;
using HotChocolate.Fusion.Types;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.ObjectPool;

namespace HotChocolate.Fusion.Execution;

internal sealed class FusionRequestExecutor : IRequestExecutor, IAsyncDisposable
{
    private readonly IServiceProvider _applicationServices;
    private readonly RequestDelegate _requestDelegate;
    private readonly ObjectPool<PooledRequestContext> _contextPool;
    private List<Task>? _taskList;

    public FusionRequestExecutor(
        FusionSchemaDefinition schema,
        IServiceProvider applicationServices,
        RequestDelegate requestDelegate,
        ObjectPool<PooledRequestContext> requestContextPool,
        ulong version)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(applicationServices);
        ArgumentNullException.ThrowIfNull(requestContextPool);

        Schema = schema;
        Version = version;

        _requestDelegate = requestDelegate;
        _applicationServices = applicationServices;
        _contextPool = requestContextPool;
    }

    /// <summary>
    /// Gets the schema definition that this request executor is configured for.
    /// </summary>
    public FusionSchemaDefinition Schema { get; }

    ISchemaDefinition IRequestExecutor.Schema => Schema;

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

        return ExecuteAsync(request, null, null, cancellationToken);
    }

    private async Task<IExecutionResult> ExecuteAsync(
        IOperationRequest request,
        int? requestIndex,
        AuditInvocation? auditInvocation,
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

            if (auditInvocation is not null)
            {
                context.Features.Set(auditInvocation);
            }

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

            // Transfer request memory to the result. Non-deferred executions are done writing, so
            // seal the shared arena here; deferred streams keep it open sp incremental plans can
            // still write to the arena as they execute.
            if (context.TryDetachMemory() is { } memory)
            {
                if (context.Result.Kind is not ExecutionResultKind.DeferredResult)
                {
                    memory.Seal();
                }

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
        var auditInvocation = new AuditInvocation();

        var response = new ResponseStream(
            () => CreateResponseStream(requestBatch, unwrappedResults, auditInvocation, cancellationToken),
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
        AuditInvocation auditInvocation,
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

        try
        {
            await foreach (var result in ExecuteBatchStream(
                requestBatch,
                requestServices,
                unwrappedResults,
                auditInvocation,
                ct)
                .ConfigureAwait(false))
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
        AuditInvocation auditInvocation,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var requests = requestBatch.Requests;
        var requestCount = requests.Count;
        var tasks = Interlocked.Exchange(ref _taskList, null) ?? new List<Task>(requestCount);

        var completed = new ConcurrentQueue<OperationResult>();

        for (var i = 0; i < requestCount; i++)
        {
            tasks.Add(ExecuteBatchItemAsync(
                WithServices(requests[i], services),
                i,
                completed,
                unwrappedResults,
                auditInvocation,
                ct));
        }

        var buffer = new OperationResult[Math.Min(16, requestCount)];

        while (tasks.Count > 0 || !completed.IsEmpty)
        {
            var count = completed.TryDequeueRange(buffer);

            for (var i = 0; i < count; i++)
            {
                yield return buffer[i];
            }

            if (completed.IsEmpty && tasks.Count > 0)
            {
                await Task.WhenAny(tasks).ConfigureAwait(false);

                for (var i = tasks.Count - 1; i >= 0; i--)
                {
                    var promise = tasks[i];
                    if (!promise.IsCompleted)
                    {
                        continue;
                    }

                    if (!promise.IsCompletedSuccessfully)
                    {
                        await promise.ConfigureAwait(false);
                    }

                    tasks.RemoveAt(i);
                }
            }
        }

        // if our set is not overly large, we try to reuse it
        // for the next batch execution.
        if (requestCount <= 1024)
        {
            // The tasks HashSet is assumed be empty,
            // otherwise we would not have exited the loop.
            // So it's safe to reuse it without clearing it.
            Interlocked.CompareExchange(ref _taskList, tasks, null);
        }
    }

    private static IOperationRequest WithServices(
        IOperationRequest request,
        IServiceProvider services) =>
        request switch
        {
            OperationRequest op => op.WithServices(services),
            VariableBatchRequest vb => vb.WithServices(services),
            _ => throw new InvalidOperationException("Unexpected request type.")
        };

    private async Task ExecuteBatchItemAsync(
        IOperationRequest request,
        int requestIndex,
        ConcurrentQueue<OperationResult> completed,
        ConcurrentQueue<IExecutionResult> unwrappedResults,
        AuditInvocation auditInvocation,
        CancellationToken cancellationToken)
    {
        var result = await ExecuteAsync(request, requestIndex, auditInvocation, cancellationToken)
            .ConfigureAwait(false);
        await UnwrapBatchItemResultAsync(result, completed, unwrappedResults, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task UnwrapBatchItemResultAsync(
        IExecutionResult result,
        ConcurrentQueue<OperationResult> completed,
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

    public ValueTask DisposeAsync() => Schema.DisposeAsync();
}

file static class ConcurrentQueueExtensions
{
    public static int TryDequeueRange<T>(this ConcurrentQueue<T> queue, T[] buffer)
    {
        var i = 0;

        while (i < buffer.Length && queue.TryDequeue(out var value))
        {
            buffer[i++] = value;
        }

        return i;
    }
}
