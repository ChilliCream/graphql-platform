using System.Net;
using HotChocolate.AspNetCore.Subscriptions.Protocols.GraphQLOverWebSocket;
using HotChocolate.AspNetCore.Utilities;
using HotChocolate.Language;

namespace HotChocolate.AspNetCore.Subscriptions;

internal sealed class OperationSession : IOperationSession
{
    private readonly CancellationTokenSource _cts = new();
    private readonly CancellationToken _ct;
    private readonly ISocketSession _session;
    private readonly ISocketSessionInterceptor _interceptor;
    private readonly ExecutorSession _executorSession;
    private bool _disposed;

    public event EventHandler? Completed;

    public OperationSession(
        ISocketSession session,
        ExecutorSession executorSession,
        string id)
    {
        _session = session;
        _executorSession = executorSession;
        _interceptor = executorSession.SocketSessionInterceptor;
        _ct = _cts.Token;
        Id = id;
    }

    public string Id { get; }

    public bool IsCompleted { get; private set; }

    public void BeginExecute(GraphQLRequest request, CancellationToken cancellationToken)
        => _ = SendResultsAsync(request, cancellationToken);

    public void BeginExecuteBatch(GraphQLRequest[] requests, CancellationToken cancellationToken)
        => _ = SendBatchResultsAsync(requests, cancellationToken);

    private async Task SendResultsAsync(GraphQLRequest request, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _ct);
        var ct = cts.Token;
        var completeTry = false;
        var errorSent = false;
        var closeUnauthorized = false;

        try
        {
            var requestBuilder = CreateRequestBuilder(request);
            await _interceptor
                .OnRequestAsync(_session, Id, requestBuilder, ct)
                .ConfigureAwait(false);
            var result = await _executorSession
                .ExecuteAsync(requestBuilder.Build(), ct)
                .ConfigureAwait(false);
            await using var resultDisposal = result.ConfigureAwait(false);

            switch (result)
            {
                case OperationResult queryResult:
                    if (queryResult.Data is null && queryResult.Errors is { Count: > 0 })
                    {
                        // an error message terminates the operation, so no complete message
                        // is sent afterwards.
                        errorSent = true;
                        await _session.Protocol
                            .SendErrorMessageAsync(_session, Id, queryResult.Errors, ct)
                            .ConfigureAwait(false);
                    }
                    else
                    {
                        await SendResultMessageAsync(queryResult, ct).ConfigureAwait(false);
                    }
                    break;

                case IResponseStream responseStream:
                    await foreach (var item in responseStream
                        .ReadResultsAsync()
                        .WithCancellation(ct)
                        .ConfigureAwait(false))
                    {
                        try
                        {
                            if (IsTerminalErrorResult(item))
                            {
                                // an error message terminates the operation, so no further message
                                // is sent for it.
                                errorSent = true;
                                await _session.Protocol
                                    .SendErrorMessageAsync(_session, Id, item.Errors, ct)
                                    .ConfigureAwait(false);
                                break;
                            }

                            // use the original cancellation token here to keep the websocket open for other
                            // streams.
                            await SendResultMessageAsync(item, cancellationToken)
                                .ConfigureAwait(false);
                        }
                        finally
                        {
                            await item.DisposeAsync().ConfigureAwait(false);
                        }
                    }

                    // a stream that ends requesting 401 closes the connection as unauthorized
                    // instead of completing the operation.
                    closeUnauthorized =
                        !errorSent
                        && !ct.IsCancellationRequested
                        && RequestedStatusCode.TryGet(responseStream.ContextData, out var requestedStatusCode)
                        && requestedStatusCode is HttpStatusCode.Unauthorized;
                    break;
            }

            // The operation is completed, and we will try to send a complete message.
            // We mark 'completeTry' true so that in case of an error, we do not try to send this
            // message again.
            completeTry = true;

            if (closeUnauthorized)
            {
                await _session.Connection.CloseUnauthorizedAsync(ct).ConfigureAwait(false);
            }
            else if (!errorSent && !ct.IsCancellationRequested)
            {
                await _session.Protocol
                    .SendCompleteMessageAsync(_session, Id, ct)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // the operation was canceled so we do nothing
        }
        catch (Exception ex)
        {
            // if the error happened while the operation was not yet complete we will try
            // to send an error message and complete the subscription.
            if (!completeTry)
            {
                await TrySendErrorMessageAsync(ex, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            try
            {
                // we use the original cancellation token which represents the request cancellation to
                // invoke OnCompleteAsync this allows for an easy extension point to get rid of
                // any resources that might be bound to the subscription.
                await _interceptor
                    .OnCompleteAsync(_session, Id, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
                // we will just ignore any user exceptions here so we can graciously close
                // the subscription out.
            }

            // signal that the subscription is completed.
            Complete();

            request.Dispose();
        }
    }

    private async Task SendBatchResultsAsync(GraphQLRequest[] requests, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _ct);
        var ct = cts.Token;
        var completeTry = false;

        try
        {
            var operationRequests = new IOperationRequest[requests.Length];

            for (var i = 0; i < requests.Length; i++)
            {
                var requestBuilder = CreateRequestBuilder(requests[i]);
                await _interceptor
                    .OnRequestAsync(_session, Id, requestBuilder, ct)
                    .ConfigureAwait(false);
                operationRequests[i] = requestBuilder.Build();
            }

            var batch = new OperationRequestBatch(operationRequests);
            var responseStream = await _executorSession
                .ExecuteBatchAsync(batch, ct)
                .ConfigureAwait(false);
            await using var responseStreamDisposal = responseStream.ConfigureAwait(false);

            await foreach (var item in responseStream
                .ReadResultsAsync()
                .WithCancellation(ct)
                .ConfigureAwait(false))
            {
                try
                {
                    // use the original cancellation token here to keep the websocket open for other streams.
                    await SendResultMessageAsync(item, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    await item.DisposeAsync().ConfigureAwait(false);
                }
            }

            completeTry = true;

            if (!ct.IsCancellationRequested)
            {
                await _session.Protocol
                    .SendCompleteMessageAsync(_session, Id, ct)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // the operation was canceled so we do nothing
        }
        catch (Exception ex)
        {
            if (!completeTry)
            {
                await TrySendErrorMessageAsync(ex, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            try
            {
                await _interceptor
                    .OnCompleteAsync(_session, Id, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
                // we will just ignore any user exceptions here so we can graciously close
                // the subscription out.
            }

            Complete();

            foreach (var request in requests)
            {
                request.Dispose();
            }
        }
    }

    private static OperationRequestBuilder CreateRequestBuilder(GraphQLRequest request)
    {
        var requestBuilder = new OperationRequestBuilder();

        if (request.Document is not null)
        {
            requestBuilder.SetDocument(request.Document);
        }

        if (request.OperationName is not null)
        {
            requestBuilder.SetOperationName(request.OperationName);
        }

        if (request.ErrorHandlingMode is { } errorHandlingMode)
        {
            requestBuilder.SetErrorHandlingMode(errorHandlingMode);
        }

        if (request.DocumentId is not null)
        {
            requestBuilder.SetDocumentId(request.DocumentId);
        }

        if (request.DocumentHash is not null)
        {
            requestBuilder.SetDocumentHash(request.DocumentHash);
        }

        if (request.Variables is not null)
        {
            requestBuilder.SetVariableValues(request.Variables);
        }

        if (request.Extensions is not null)
        {
            requestBuilder.SetExtensions(request.Extensions);
        }

        return requestBuilder;
    }

    private static bool IsTerminalErrorResult(OperationResult result)
        => result.Data is null
            && result.Errors is { Count: > 0 }
            && RequestedStatusCode.TryGet(result.ContextData, out _);

    private async Task SendResultMessageAsync(OperationResult result, CancellationToken ct)
    {
        result = await _interceptor.OnResultAsync(_session, Id, result, ct).ConfigureAwait(false);
        await _session.Protocol
            .SendResultMessageAsync(_session, Id, result, ct)
            .ConfigureAwait(false);
    }

    private async Task TrySendErrorMessageAsync(Exception exception, CancellationToken ct)
    {
        try
        {
            if (!ct.IsCancellationRequested)
            {
                var error = ErrorBuilder.FromException(exception).Build();
                error = _executorSession.Handle(error);

                var errors =
                    error is AggregateError aggregateError
                        ? aggregateError.Errors
                        : [error];

                await _session.Protocol
                    .SendErrorMessageAsync(_session, Id, errors, ct)
                    .ConfigureAwait(false);
            }
        }
        catch
        {
            // if we cannot send the complete message we just go on. This mostly will happen
            // if the client is already disconnected or the operation was cancelled.
        }
    }

    private void Complete()
    {
        try
        {
            IsCompleted = true;
            Completed?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            // we ignore any error that might happen on invoking complete.
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _cts.Cancel();
            _cts.Dispose();
            _disposed = true;
        }
    }
}
