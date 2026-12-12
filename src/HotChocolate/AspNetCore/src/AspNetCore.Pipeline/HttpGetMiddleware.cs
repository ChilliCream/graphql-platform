using System.Net;
using Microsoft.AspNetCore.Http;
using HotChocolate.AspNetCore.Instrumentation;
using HotChocolate.AspNetCore.Utilities;
using static HotChocolate.AspNetCore.Parsers.DefaultHttpRequestParser;
using HttpRequestDelegate = Microsoft.AspNetCore.Http.RequestDelegate;

namespace HotChocolate.AspNetCore;

public sealed class HttpGetMiddleware : MiddlewareBase
{
    public HttpGetMiddleware(
        HttpRequestDelegate next,
        HttpRequestExecutorProxy executor,
        GraphQLServerOptions baseOptions)
        : base(next, executor, baseOptions)
    {
    }

    public async Task InvokeAsync(HttpContext context)
    {
        // RFC 9110, section 9.3.2 defines HEAD as GET without the response content, so a
        // GraphQL request carried over HEAD is answered on the same terms as over GET.
        if (context.Request.IsGetOrHeadMethod())
        {
            var session = await Executor
                .GetOrCreateSessionAsync(context.RequestAborted)
                .ConfigureAwait(false);
            var options = GetOptions(context);

            if (options.EnableGetRequests

                // Verify that the request is relevant to this middleware.
                && (context.Request.Query.ContainsKey(QueryKey)
                    || context.Request.Query.ContainsKey(IdKey)
                    || context.Request.Query.ContainsKey(DocumentIdKey)
                    || context.Request.Query.ContainsKey(ExtensionsKey))

                // Allow ALL GET requests if we do NOT enforce preflight
                // requests on HTTP GraphQL GET requests
                && (!options.EnforceGetRequestsPreflightHeader

                    // Allow HTTP GraphQL GET requests if the preflight header is set.
                    || context.Request.Headers.ContainsKey(HttpHeaderKeys.Preflight)

                    // Allow HTTP GraphQL GET requests if the content type is set to
                    // application/json.
                    || context.ParseContentType() is RequestContentType.Json))
            {
                using (session.DiagnosticEvents.ExecuteHttpRequest(context, HttpRequestKind.HttpGet))
                {
                    await HandleRequestAsync(context, session, options).ConfigureAwait(false);
                }

                return;
            }
        }

        // if the request is not a get request or if the content type is not correct
        // we will just invoke the next middleware and do nothing.
        await NextAsync(context).ConfigureAwait(false);
    }

    private static async Task HandleRequestAsync(
        HttpContext context,
        ExecutorSession session,
        GraphQLServerOptions options)
    {
        HttpStatusCode? statusCode;
        IExecutionResult? result;

        // first we validate the accept headers.
        var validationResult = MiddlewareHelper.ValidateAcceptContentType(context, session);

        var acceptMediaTypes = validationResult.AcceptMediaTypes;

        if (!validationResult.IsValid)
        {
            statusCode = validationResult.StatusCode.Value;
            result = validationResult.Error;
            goto HANDLE_RESULT;
        }

        // next we parse the GraphQL request.
        var parserResult = MiddlewareHelper.ParseRequestFromParams(context, session);

        if (!parserResult.IsValid)
        {
            statusCode = parserResult.StatusCode;
            result = parserResult.Error;
            goto HANDLE_RESULT;
        }

        // before we can execute the request we need to determine the request flags.
        var request = parserResult.Request!;
        var requestFlags =
            MiddlewareHelper.DetermineHttpGetRequestFlags(
                validationResult.RequestFlags,
                options);

        // next we will execute the request.
        var executionResult =
            await MiddlewareHelper
                .ExecuteRequestAsync(request, requestFlags, options, context, session)
                .ConfigureAwait(false);
        statusCode = executionResult.StatusCode;
        result = executionResult.Result;

        if (!options.EnableQueriesOverPost)
        {
            MiddlewareHelper.MarkRefusedQuery(result, options, isPersistedRoute: false);
        }

HANDLE_RESULT:
        await MiddlewareHelper
            .WriteResultAsync(result!, acceptMediaTypes, statusCode, context, session)
            .ConfigureAwait(false);
    }
}
