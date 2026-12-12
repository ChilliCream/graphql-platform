using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using HotChocolate.AspNetCore.Instrumentation;
using HotChocolate.AspNetCore.Utilities;
using HotChocolate.Language;
using Microsoft.AspNetCore.Http;
using static HotChocolate.Execution.RequestFlags;
using HttpRequestDelegate = Microsoft.AspNetCore.Http.RequestDelegate;

namespace HotChocolate.AspNetCore;

public abstract class HttpPostMiddlewareBase : MiddlewareBase
{
    private const string BatchOperations = "batchOperations";

    protected HttpPostMiddlewareBase(
        HttpRequestDelegate next,
        HttpRequestExecutorProxy executor,
        GraphQLServerOptions baseOptions)
        : base(next, executor, baseOptions)
    {
    }

    public virtual async Task InvokeAsync(HttpContext context)
    {
        if (HttpMethods.IsPost(context.Request.Method)
            && context.ParseContentType() is RequestContentType.Json)
        {
            var ct = context.RequestAborted;
            var session = await Executor.GetOrCreateSessionAsync(ct).ConfigureAwait(false);

            using (session.DiagnosticEvents.ExecuteHttpRequest(context, HttpRequestKind.HttpPost))
            {
                await HandleRequestAsync(context, session, ct).ConfigureAwait(false);
            }
        }
        else
        {
            // if the request is not a post request, we will just invoke the next
            // middleware and do nothing:
            await NextAsync(context).ConfigureAwait(false);
        }
    }

    protected async Task HandleRequestAsync(HttpContext context, ExecutorSession session, CancellationToken ct)
    {
        var options = GetOptions(context);
        HttpStatusCode? statusCode = null;
        IExecutionResult? result;

        // next we will inspect the accept headers and determine if we can execute this request.
        var headerResult = HeaderUtilities.GetAcceptHeader(context.Request);
        var acceptMediaTypes = headerResult.AcceptMediaTypes;

        // if we cannot parse all media types that we provided we will fail the request
        // with a 400 Bad Request.
        if (headerResult.HasError)
        {
            // the parse result carries no media types, so the error is written in the media
            // type the transport serves by default
            statusCode = HttpStatusCode.BadRequest;

            var errors = headerResult.ErrorResult.Errors;
            result = headerResult.ErrorResult;
            session.DiagnosticEvents.HttpRequestError(context, errors[0]);
            goto HANDLE_RESULT;
        }

        var requestFlags = session.CreateRequestFlags(headerResult.AcceptMediaTypes);

        // if the request defines accept header values of which we cannot handle any provided
        // media type then we will fail the request with 406 Not Acceptable.
        if (requestFlags is None)
        {
            // the client's own media types are kept so the formatter can tell whether the error
            // body would be readable, and send the status alone when it would not be
            statusCode = HttpStatusCode.NotAcceptable;

            var error = ErrorHelper.NoSupportedAcceptMediaType();
            result = OperationResult.FromError(error);
            session.DiagnosticEvents.HttpRequestError(context, error);
            goto HANDLE_RESULT;
        }

        requestFlags = MiddlewareHelper.DetermineHttpPostRequestFlags(requestFlags, options);

        // next we parse the GraphQL request.
        GraphQLRequest[] requests;

        using (session.DiagnosticEvents.ParseHttpRequest(context))
        {
            try
            {
                requests = await ParseRequestsFromBodyAsync(context, session).ConfigureAwait(false);
            }
            catch (GraphQLRequestException ex)
            {
                // request-interpretation failures (invalid JSON, missing query, etc.) propose
                // 400. GraphQL document syntax errors are document-parsing failures and leave
                // the proposed status unset so the formatter applies the per-content-type rule
                // (200 for application/json under Legacy and the 2025-05-08 revision, 400
                // otherwise). the result carries the 400 in its context data, which the
                // formatter reads only for application/graphql-response+json and, from the
                // September 2026 edition on, for application/json.
                //
                // classification uses the original parser errors: error filters run by
                // session.Handle can rewrite the error code and would otherwise misclassify
                // the failure. the handled errors are used only for the response body.
                statusCode = MiddlewareHelper.IsDocumentSyntaxError(ex.Errors)
                    ? null
                    : HttpStatusCode.BadRequest;
                var errors = session.Handle(ex.Errors);
                result = MiddlewareHelper.CreateRequestErrorResult(ex, errors);
                session.DiagnosticEvents.ParserErrors(context, errors);
                goto HANDLE_RESULT;
            }
            catch (Exception ex)
            {
                statusCode = HttpStatusCode.InternalServerError;
                var error = ErrorBuilder.FromException(ex).Build();
                result = OperationResult.FromError(error);
                session.DiagnosticEvents.HttpRequestError(context, error);
                goto HANDLE_RESULT;
            }
        }

        // after successfully parsing the request we now will attempt to execute the request.
        try
        {
            switch (requests.Length)
            {
                // if the HTTP request body contains no GraphQL request structure the
                // whole request is invalid, and we will create a GraphQL error response.
                // the body was read, so the result is marked as not well-formed for the
                // revisions that answer that with 422.
                case 0:
                {
                    statusCode = HttpStatusCode.BadRequest;
                    var error = session.Handle(ErrorHelper.RequestHasNoElements());
                    var errorResult = OperationResult.FromError(error);
                    errorResult.ContextData = errorResult.ContextData.Add(
                        HttpResultContextData.RequestNotWellFormed,
                        null);
                    result = errorResult;
                    session.DiagnosticEvents.HttpRequestError(context, error);
                    break;
                }

                // if the HTTP request body contains a single GraphQL request, and we do have
                // the batch operations query parameter specified we need to execute an
                // operation batch.
                //
                // An operation batch consists of a single GraphQL request document that
                // contains multiple operations. The batch operation query parameter
                // defines the order in which the operations shall be executed.
                case 1 when context.Request.QueryString.HasValue
                    && context.Request.Query.ContainsKey(BatchOperations):
                {
                    string? operationNames = context.Request.Query[BatchOperations];

                    if (!options.Batching.HasFlag(AllowedBatching.RequestBatching))
                    {
                        var error = session.Handle(ErrorHelper.InvalidRequest());
                        statusCode = HttpStatusCode.BadRequest;
                        result = OperationResult.FromError(error);
                        session.DiagnosticEvents.HttpRequestError(
                            context,
                            session.Handle(ErrorHelper.RequestBatchingDisabled()));
                    }
                    else if (string.IsNullOrEmpty(operationNames)
                        || !TryParseOperations(operationNames, out var ops))
                    {
                        var error = session.Handle(ErrorHelper.InvalidRequest());
                        statusCode = HttpStatusCode.BadRequest;
                        result = OperationResult.FromError(error);
                        session.DiagnosticEvents.HttpRequestError(context, error);
                    }
                    else
                    {
                        result = await session
                            .ExecuteOperationBatchAsync(
                                context,
                                requests[0],
                                requestFlags,
                                ops,
                                options)
                            .ConfigureAwait(false);
                    }

                    break;
                }

                // if the HTTP request body contains a single GraphQL request and
                // no batch query parameter is specified we need to execute a single
                // GraphQL request.
                //
                // Most GraphQL requests will be of this type where we want to execute
                // a single GraphQL query or mutation.
                case 1:
                    result = await session
                        .ExecuteSingleAsync(context, requests[0], requestFlags, options)
                        .ConfigureAwait(false);

                    if (!options.EnableQueriesOverPost)
                    {
                        MiddlewareHelper.MarkRefusedQuery(
                            result,
                            options,
                            isPersistedRoute: false);
                    }

                    break;

                // if the HTTP request body contains more than one GraphQL request than
                // we need to execute a request batch where we need to execute multiple
                // fully specified GraphQL requests at once.
                default:
                    if (options.Batching.HasFlag(AllowedBatching.RequestBatching))
                    {
                        result = await session
                            .ExecuteBatchAsync(context, requests, requestFlags, options)
                            .ConfigureAwait(false);
                    }
                    else
                    {
                        var error = session.Handle(ErrorHelper.InvalidRequest());
                        statusCode = HttpStatusCode.BadRequest;
                        result = OperationResult.FromError(error);
                        session.DiagnosticEvents.HttpRequestError(
                            context,
                            session.Handle(ErrorHelper.RequestBatchingDisabled()));
                    }
                    break;
            }
        }
        catch (GraphQLException ex)
        {
            // This allows extensions to throw GraphQL exceptions in the GraphQL interceptor.
            statusCode = null; // we let the serializer determine the status code.
            result = OperationResult.FromError([.. ex.Errors]);

            foreach (var error in ex.Errors)
            {
                session.DiagnosticEvents.HttpRequestError(context, error);
            }
        }
        catch (Exception ex)
        {
            statusCode = HttpStatusCode.InternalServerError;
            var error = ErrorBuilder.FromException(ex).Build();
            result = OperationResult.FromError(error);
            session.DiagnosticEvents.HttpRequestError(context, error);
        }

HANDLE_RESULT:
        IDisposable? formatScope = null;

        try
        {
            // if cancellation is requested we will not try to attempt to write the result to the
            // response stream.
            if (ct.IsCancellationRequested)
            {
                return;
            }

            // in any case we will have a valid GraphQL result at this point that can be written
            // to the HTTP response stream.
            Debug.Assert(result is not null, "No GraphQL result was created.");

            if (result is OperationResult operationResult)
            {
                formatScope = session.DiagnosticEvents.FormatHttpResponse(context, operationResult);
            }

            await session
                .WriteResultAsync(context, result, acceptMediaTypes, statusCode)
                .ConfigureAwait(false);
        }
        finally
        {
            // we must dispose the diagnostic scope first.
            formatScope?.Dispose();

            // query results use pooled memory and need to be disposed after we have
            // used them.
            if (result is not null)
            {
                await result.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    protected virtual async ValueTask<GraphQLRequest[]> ParseRequestsFromBodyAsync(
        HttpContext context,
        ExecutorSession session)
    {
        var requests =
            await session
                .ParseRequestAsync(context.Request.BodyReader, context.RequestAborted)
                .ConfigureAwait(false);

        foreach (var request in requests)
        {
            context.Response.RegisterForDispose(request);
        }

        return requests;
    }

    private static bool TryParseOperations(
        string operationNameString,
        [NotNullWhen(true)] out IReadOnlyList<string>? operationNames)
    {
        var reader = new Utf8GraphQLReader(Encoding.UTF8.GetBytes(operationNameString));
        reader.Read();

        if (reader.Kind != TokenKind.LeftBracket)
        {
            operationNames = null;
            return false;
        }

        var names = new List<string>();

        while (reader.Read() && reader.Kind == TokenKind.Name)
        {
            names.Add(reader.GetName());
        }

        if (reader.Kind != TokenKind.RightBracket)
        {
            operationNames = null;
            return false;
        }

        operationNames = names;
        return true;
    }
}
