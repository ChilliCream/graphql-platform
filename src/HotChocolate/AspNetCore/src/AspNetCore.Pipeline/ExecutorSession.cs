using System.IO.Pipelines;
using System.Net;
using System.Text.Json;
using HotChocolate.AspNetCore.Formatters;
using HotChocolate.AspNetCore.Instrumentation;
using HotChocolate.AspNetCore.Parsers;
using HotChocolate.AspNetCore.Utilities;
using HotChocolate.Features;
using HotChocolate.Language;
using HotChocolate.PersistedOperations;
using HotChocolate.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace HotChocolate.AspNetCore;

public sealed class ExecutorSession
    : IRequestExecutor
    , IHttpRequestInterceptor
    , IErrorHandler
{
    private readonly IRequestExecutor _executor;
    private readonly IErrorHandler _errorHandler;
    private readonly IHttpRequestInterceptor _requestInterceptor;
    private readonly ISocketSessionInterceptor _socketSessionInterceptor;
    private readonly IHttpRequestParser _requestParser;
    private readonly HttpRequestLimits _requestLimits;
    private readonly IHttpResponseFormatter _responseFormatter;
    private readonly IServerDiagnosticEvents _diagnosticEvents;
    private readonly bool _skipDocumentBody;
    private readonly IError? _operationNotAllowedError;

    public ExecutorSession(IRequestExecutor executor)
    {
        ArgumentNullException.ThrowIfNull(executor);

        _executor = executor;
        _errorHandler = executor.Schema.Services.GetRequiredService<IErrorHandler>();
        _requestInterceptor = executor.Schema.Services.GetRequiredService<IHttpRequestInterceptor>();
        _socketSessionInterceptor = executor.Schema.Services.GetRequiredService<ISocketSessionInterceptor>();
        _responseFormatter = executor.Schema.Services.GetRequiredService<IHttpResponseFormatter>();
        _requestParser = executor.Schema.Services.GetRequiredService<IHttpRequestParser>();
        _requestLimits = executor.Schema.Services.GetRequiredService<HttpRequestLimits>();
        _diagnosticEvents = executor.Schema.Services.GetRequiredService<IServerDiagnosticEvents>();
        var persistedOps = executor.Schema.Services.GetService<PersistedOperationOptions>();
        _skipDocumentBody = persistedOps is { OnlyAllowPersistedDocuments: true, AllowDocumentBody: false };
        _operationNotAllowedError = persistedOps?.OperationNotAllowedError;
    }

    public ISocketSessionInterceptor SocketSessionInterceptor => _socketSessionInterceptor;

    public IServerDiagnosticEvents DiagnosticEvents => _diagnosticEvents;

    internal bool ReportsUnsupportedMethodOrMediaType
        => _responseFormatter is DefaultHttpResponseFormatter formatter
            && formatter.ReportsUnsupportedMethodOrMediaType;

    internal int MaxRequestSize => _requestLimits.MaxRequestSize;

    public ulong Version => _executor.Version;

    public ISchemaDefinition Schema => _executor.Schema;

    public IFeatureCollection Features => _executor.Features;

    public Task<IExecutionResult> ExecuteAsync(
        IOperationRequest request,
        CancellationToken cancellationToken = default)
        => _executor.ExecuteAsync(request, cancellationToken);

    public Task<IResponseStream> ExecuteBatchAsync(
        OperationRequestBatch requestBatch,
        CancellationToken cancellationToken = default)
        => _executor.ExecuteBatchAsync(requestBatch, cancellationToken);

    public IError Handle(IError error)
        => _errorHandler.Handle(error);

    public ValueTask OnCreateAsync(
        HttpContext context,
        OperationRequestBuilder requestBuilder,
        CancellationToken cancellationToken)
        => _requestInterceptor.OnCreateAsync(context, _executor, requestBuilder, cancellationToken);

    public ValueTask OnCreateAsync(
        HttpContext context,
        IRequestExecutor requestExecutor,
        OperationRequestBuilder requestBuilder,
        CancellationToken cancellationToken)
        => _requestInterceptor.OnCreateAsync(context, requestExecutor, requestBuilder, cancellationToken);

    public async Task<IExecutionResult> ExecuteSingleAsync(
        HttpContext context,
        GraphQLRequest request,
        RequestFlags flags,
        GraphQLServerOptions options)
    {
        _diagnosticEvents.StartSingleRequest(context, request);

        var requestBuilder = OperationRequestBuilder.From(request);
        requestBuilder.SetFlags(flags);
        requestBuilder.SetServices(context.RequestServices);

        await _requestInterceptor
            .OnCreateAsync(context, _executor, requestBuilder, context.RequestAborted)
            .ConfigureAwait(false);

        var operationRequest = requestBuilder.Build();

        if (operationRequest is VariableBatchRequest variableBatch)
        {
            if (!options.Batching.HasFlag(AllowedBatching.VariableBatching))
            {
                _diagnosticEvents.HttpRequestError(
                    context,
                    Handle(ErrorHelper.VariableBatchingDisabled()));
                var error = Handle(ErrorHelper.InvalidRequest());
                return OperationResult.FromError(error);
            }

            var maxBatchSize = options.MaxBatchSize;
            if (maxBatchSize > 0
                && variableBatch.VariableValues.Document.RootElement.GetArrayLength() > maxBatchSize)
            {
                var error = Handle(ErrorHelper.BatchSizeExceeded(maxBatchSize));
                _diagnosticEvents.HttpRequestError(context, error);
                return OperationResult.FromError(error);
            }
        }

        return await _executor
            .ExecuteAsync(operationRequest, context.RequestAborted)
            .ConfigureAwait(false);
    }

    [Obsolete("Use the overload that takes GraphQLServerOptions.")]
    public async Task<IResponseStream> ExecuteOperationBatchAsync(
        HttpContext context,
        GraphQLRequest request,
        RequestFlags flags,
        IReadOnlyList<string> operationNames)
    {
        _diagnosticEvents.StartOperationBatchRequest(context, request, operationNames);

        var requestBatch = new IOperationRequest[operationNames.Count];

        for (var i = 0; i < operationNames.Count; i++)
        {
            var requestBuilder = OperationRequestBuilder.From(request);
            requestBuilder.SetOperationName(operationNames[i]);
            requestBuilder.SetFlags(flags);
            requestBuilder.SetServices(context.RequestServices);

            await _requestInterceptor
                .OnCreateAsync(context, _executor, requestBuilder, context.RequestAborted)
                .ConfigureAwait(false);

            requestBatch[i] = requestBuilder.Build();
        }

        return await _executor
            .ExecuteBatchAsync(
                new OperationRequestBatch(requestBatch, services: context.RequestServices),
                cancellationToken: context.RequestAborted)
            .ConfigureAwait(false);
    }

    public async Task<IResponseStream> ExecuteOperationBatchAsync(
        HttpContext context,
        GraphQLRequest request,
        RequestFlags flags,
        IReadOnlyList<string> operationNames,
        GraphQLServerOptions options)
    {
        ThrowIfBatchSizeExceeded(operationNames.Count, options);

        _diagnosticEvents.StartOperationBatchRequest(context, request, operationNames);

        var requestBatch = new IOperationRequest[operationNames.Count];

        for (var i = 0; i < operationNames.Count; i++)
        {
            var requestBuilder = OperationRequestBuilder.From(request);
            requestBuilder.SetOperationName(operationNames[i]);
            requestBuilder.SetFlags(flags);
            requestBuilder.SetServices(context.RequestServices);

            await _requestInterceptor
                .OnCreateAsync(context, _executor, requestBuilder, context.RequestAborted)
                .ConfigureAwait(false);

            requestBatch[i] = requestBuilder.Build();

            if (requestBatch[i] is VariableBatchRequest variableBatch)
            {
                ThrowIfVariableBatchingDisabled(context, options);
                ThrowIfBatchSizeExceeded(
                    variableBatch.VariableValues.Document.RootElement.GetArrayLength(),
                    options);
            }
        }

        return await _executor
            .ExecuteBatchAsync(
                new OperationRequestBatch(requestBatch, services: context.RequestServices),
                cancellationToken: context.RequestAborted)
            .ConfigureAwait(false);
    }

    public async Task<IResponseStream> ExecuteBatchAsync(
        HttpContext context,
        GraphQLRequest[] requests,
        RequestFlags flags,
        GraphQLServerOptions options)
    {
        ThrowIfBatchSizeExceeded(requests.Length, options);

        _diagnosticEvents.StartBatchRequest(context, requests);

        var requestBatch = new IOperationRequest[requests.Length];

        for (var i = 0; i < requests.Length; i++)
        {
            var requestBuilder = OperationRequestBuilder.From(requests[i]);
            requestBuilder.SetFlags(flags);
            requestBuilder.SetServices(context.RequestServices);

            await _requestInterceptor
                .OnCreateAsync(context, _executor, requestBuilder, context.RequestAborted)
                .ConfigureAwait(false);

            requestBatch[i] = requestBuilder.Build();

            if (requestBatch[i] is VariableBatchRequest variableBatch)
            {
                ThrowIfVariableBatchingDisabled(context, options);
                ThrowIfBatchSizeExceeded(
                    variableBatch.VariableValues.Document.RootElement.GetArrayLength(),
                    options);
            }
        }

        return await _executor
            .ExecuteBatchAsync(
                new OperationRequestBatch(requestBatch, services: context.RequestServices),
                cancellationToken: context.RequestAborted)
            .ConfigureAwait(false);
    }

    private void ThrowIfBatchSizeExceeded(int batchSize, GraphQLServerOptions options)
    {
        var maxBatchSize = options.MaxBatchSize;
        if (maxBatchSize > 0 && batchSize > maxBatchSize)
        {
            var error = Handle(ErrorHelper.BatchSizeExceeded(maxBatchSize));
            throw new GraphQLException(error);
        }
    }

    private void ThrowIfVariableBatchingDisabled(HttpContext context, GraphQLServerOptions options)
    {
        if (!options.Batching.HasFlag(AllowedBatching.VariableBatching))
        {
            _diagnosticEvents.HttpRequestError(
                context,
                Handle(ErrorHelper.VariableBatchingDisabled()));
            var error = Handle(ErrorHelper.InvalidRequest());
            throw new GraphQLException(error);
        }
    }

    public async ValueTask<GraphQLRequest[]> ParseRequestAsync(
        PipeReader requestBody,
        CancellationToken cancellationToken)
    {
        var requests = await _requestParser
            .ParseRequestAsync(requestBody, _skipDocumentBody, cancellationToken)
            .ConfigureAwait(false);
        ValidateParsedRequests(requests);
        return requests;
    }

    public async ValueTask<GraphQLRequest> ParsePersistedOperationRequestAsync(
        string documentId,
        string? operationName,
        PipeReader requestBody,
        CancellationToken cancellationToken)
    {
        var request = await _requestParser
            .ParsePersistedOperationRequestAsync(
                documentId,
                operationName,
                requestBody,
                _skipDocumentBody,
                cancellationToken)
            .ConfigureAwait(false);
        ValidateParsedRequest(request);
        return request;
    }

    public GraphQLRequest ParseRequestFromParams(IQueryCollection parameters)
    {
        var request = _requestParser.ParseRequestFromParams(parameters, _skipDocumentBody);
        ValidateParsedRequest(request);
        return request;
    }

    public GraphQLRequest ParsePersistedOperationRequestFromParams(
        string operationId,
        string? operationName,
        IQueryCollection parameters)
    {
        var request = _requestParser.ParsePersistedOperationRequestFromParams(
            operationId,
            operationName,
            parameters);
        ValidateParsedRequest(request);
        return request;
    }

    public GraphQLRequest[] ParseRequest(string sourceText)
    {
        var requests = _requestParser.ParseRequest(sourceText, _skipDocumentBody);
        ValidateParsedRequests(requests);
        return requests;
    }

    private void ValidateParsedRequest(GraphQLRequest request)
    {
        try
        {
            ThrowIfDocumentBodyNotAllowed(request);
            ThrowIfVariableBatchIsEmpty(request);
        }
        catch
        {
            request.Dispose();
            throw;
        }
    }

    private void ValidateParsedRequests(GraphQLRequest[] requests)
    {
        try
        {
            ThrowIfDocumentBodyNotAllowed(requests);
            ThrowIfVariableBatchIsEmpty(requests);
        }
        catch
        {
            foreach (var request in requests)
            {
                request.Dispose();
            }

            throw;
        }
    }

    private void ThrowIfDocumentBodyNotAllowed(GraphQLRequest request)
    {
        if (_skipDocumentBody && request.HasDocumentBody && request.DocumentId is null)
        {
            throw new GraphQLRequestException(_operationNotAllowedError!);
        }
    }

    private void ThrowIfDocumentBodyNotAllowed(GraphQLRequest[] requests)
    {
        foreach (var request in requests)
        {
            ThrowIfDocumentBodyNotAllowed(request);
        }
    }

    private static void ThrowIfVariableBatchIsEmpty(GraphQLRequest request)
    {
        if (request.Variables is { RootElement: { ValueKind: JsonValueKind.Array } variableSets }
            && variableSets.GetArrayLength() == 0)
        {
            throw ErrorHelper.EmptyVariableBatch();
        }
    }

    private static void ThrowIfVariableBatchIsEmpty(GraphQLRequest[] requests)
    {
        foreach (var request in requests)
        {
            ThrowIfVariableBatchIsEmpty(request);
        }
    }

    public ValueTask WriteResultAsync(
        HttpContext context,
        IExecutionResult result,
        AcceptMediaType[] acceptMediaTypes,
        HttpStatusCode? statusCode = null)
    {
        // subscriptions are unbounded, so unlike other requests they would keep the host from
        // shutting down until its shutdown timeout elapses. Like WebSocket sessions, we end them
        // as soon as the application starts stopping.
        if (result is IResponseStream { Kind: ExecutionResultKind.SubscriptionResult }
            && context.RequestServices.GetService<IHostApplicationLifetime>() is { } lifetime)
        {
            return WriteSubscriptionResultAsync(
                context,
                result,
                acceptMediaTypes,
                statusCode,
                lifetime.ApplicationStopping);
        }

        return _responseFormatter.FormatAsync(
            context.Response,
            result,
            acceptMediaTypes,
            statusCode,
            context.RequestAborted);
    }

    private async ValueTask WriteSubscriptionResultAsync(
        HttpContext context,
        IExecutionResult result,
        AcceptMediaType[] acceptMediaTypes,
        HttpStatusCode? statusCode,
        CancellationToken applicationStopping)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(
            context.RequestAborted,
            applicationStopping);

        try
        {
            await _responseFormatter.FormatAsync(
                context.Response,
                result,
                acceptMediaTypes,
                statusCode,
                cts.Token);
        }
        catch (OperationCanceledException) when (applicationStopping.IsCancellationRequested)
        {
            // Stop gracefully when the application is shutting down.
        }
    }

    public async Task WriteSchemaAsync(
        HttpContext context)
        => await WriteSchemaAsync(context, null).ConfigureAwait(false);

    public async Task WriteSchemaAsync(
        HttpContext context,
        GraphQLSpecVersion? specVersion)
        => await _responseFormatter
            .FormatAsync(context.Response, Schema, Version, specVersion, context.RequestAborted)
            .ConfigureAwait(false);

    public async Task WriteSemanticNonNullSchemaAsync(
        HttpContext context)
        => await WriteSemanticNonNullSchemaAsync(context, null).ConfigureAwait(false);

    public async Task WriteSemanticNonNullSchemaAsync(
        HttpContext context,
        GraphQLSpecVersion? specVersion)
        => await _responseFormatter
            .FormatSemanticNonNullSchemaAsync(
                context.Response,
                Schema,
                Version,
                specVersion,
                context.RequestAborted)
            .ConfigureAwait(false);

    public RequestFlags CreateRequestFlags(AcceptMediaType[] acceptMediaTypes)
        => _responseFormatter.CreateRequestFlags(acceptMediaTypes);
}
