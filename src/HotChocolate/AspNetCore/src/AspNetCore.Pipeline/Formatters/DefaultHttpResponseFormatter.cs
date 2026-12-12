using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using HotChocolate.AspNetCore.Utilities;
using HotChocolate.Serialization;
using HotChocolate.Transport.Formatters;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using static HotChocolate.AspNetCore.AcceptMediaTypeKind;
using static HotChocolate.Execution.ExecutionResultKind;
using HttpStatusCode = System.Net.HttpStatusCode;
using ThrowHelper = HotChocolate.AspNetCore.Utilities.ThrowHelper;

namespace HotChocolate.AspNetCore.Formatters;

/// <summary>
/// This represents the default implementation for the <see cref="IHttpResponseFormatter" />
/// that abides by the GraphQL over HTTP specification.
/// https://http-spec.graphql.org/September2026/
/// </summary>
public class DefaultHttpResponseFormatter : IHttpResponseFormatter
{
    private const HttpTransportVersion LatestTransportVersion = HttpTransportVersion.Draft20250508;
    private const HttpStatusCode PartialSuccess = (HttpStatusCode)294;

    private static readonly ResponseContentType[] s_responseContentTypes =
    [
        ResponseContentType.GraphQLResponse,
        ResponseContentType.GraphQLResponseStream,
        ResponseContentType.Json,
        ResponseContentType.JsonLines,
        ResponseContentType.MultiPartMixed,
        ResponseContentType.EventStream
    ];

    private readonly ConcurrentDictionary<SchemaCacheKey, CachedSchemaOutput> _schemaCache = [];
    private readonly ConcurrentDictionary<SchemaCacheKey, CachedSemanticNonNullSchemaOutput> _semanticNonNullSchemaCache = [];
    private readonly ITimeProvider _timeProvider;
    private readonly FormatInfo _defaultFormat;
    private readonly FormatInfo _graphqlResponseFormat;
    private readonly FormatInfo _graphqlResponseStreamFormat;
    private readonly FormatInfo _multiPartFormat;
    private readonly FormatInfo _eventStreamFormat;
    private readonly FormatInfo _jsonLinesFormat;
    private readonly FormatInfo _legacyFormat;
    private readonly FormatInfo[] _singleFormats;
    private readonly FormatInfo[] _streamFormats;
    private readonly FormatInfo[] _subscriptionFormats;
    private readonly FormatInfo[] _singlePreferred;
    private readonly FormatInfo[] _streamPreferred;
    private readonly IncrementalDeliveryFormat _incrementalDeliveryDefaultFormat;
    private readonly bool _jsonFollowsGraphQLResponseRules;
    private readonly bool _reportsContentTooLarge;
    private readonly bool _reportsPartialSuccess;
    private readonly bool _reportsUnprocessableRequest;

    /// <summary>
    /// Creates a new instance of <see cref="DefaultHttpResponseFormatter" />.
    /// </summary>
    /// <param name="indented">
    /// Defines whether the underlying <see cref="Utf8JsonWriter"/>
    /// should pretty print the JSON which includes:
    /// indenting nested JSON tokens, adding new lines, and adding
    /// white space between property names and values.
    /// By default, the JSON is written without extra white spaces.
    /// </param>
    /// <param name="encoder">
    /// Gets or sets the encoder to use when escaping strings, or null to use the default encoder.
    /// </param>
    /// <param name="timeProvider">
    /// The time provider.
    /// </param>
    /// <param name="incrementalDeliveryFormat">
    /// The default incremental delivery format to use when the Accept header does not specify one.
    /// </param>
    public DefaultHttpResponseFormatter(
        bool indented = false,
        JavaScriptEncoder? encoder = null,
        ITimeProvider? timeProvider = null,
        IncrementalDeliveryFormat incrementalDeliveryFormat = IncrementalDeliveryFormat.Version_0_2)
        : this(
            new HttpResponseFormatterOptions
            {
                Json = new JsonResultFormatterOptions
                {
                    Indented = indented,
                    Encoder = encoder
                }
            },
            timeProvider,
            incrementalDeliveryFormat)
    {
    }

    /// <summary>
    /// Creates a new instance of <see cref="DefaultHttpResponseFormatter" />.
    /// </summary>
    /// <param name="options">
    /// The JSON result formatter options
    /// </param>
    /// <param name="timeProvider">
    /// The time provider.
    /// </param>
    /// <param name="incrementalDeliveryFormat">
    /// The default incremental delivery format to use when the Accept header does not specify one.
    /// </param>
    public DefaultHttpResponseFormatter(
        HttpResponseFormatterOptions options,
        ITimeProvider? timeProvider = null,
        IncrementalDeliveryFormat incrementalDeliveryFormat = IncrementalDeliveryFormat.Version_0_2)
    {
        _timeProvider = timeProvider ?? new DefaultTimeProvider();

        var jsonFormatter = new JsonResultFormatter(options.Json);
        var multiPartFormatter = new MultiPartResultFormatter(jsonFormatter);
        var eventStreamResultFormatter = new EventStreamResultFormatter(options.Json);
        var jsonLinesResultFormatter = new JsonLinesResultFormatter(options.Json);

        _graphqlResponseFormat = new FormatInfo(
            ContentType.GraphQLResponse,
            ResponseContentType.GraphQLResponse,
            jsonFormatter);
        _graphqlResponseStreamFormat = new FormatInfo(
            ContentType.GraphQLResponseStream,
            ResponseContentType.GraphQLResponseStream,
            jsonLinesResultFormatter);
        _legacyFormat = new FormatInfo(
            ContentType.Json,
            ResponseContentType.Json,
            jsonFormatter);
        _multiPartFormat = new FormatInfo(
            ContentType.MultiPartMixed,
            ResponseContentType.MultiPartMixed,
            multiPartFormatter);
        _eventStreamFormat = new FormatInfo(
            ContentType.EventStream,
            ResponseContentType.EventStream,
            eventStreamResultFormatter);
        _jsonLinesFormat = new FormatInfo(
            ContentType.JsonLines,
            ResponseContentType.JsonLines,
            jsonLinesResultFormatter);
        TransportVersion = ResolveTransportVersion(options.HttpTransportVersion, nameof(options));
        _defaultFormat = TransportVersion is HttpTransportVersion.Legacy
            ? _legacyFormat
            : _graphqlResponseFormat;

        // From the September 2026 edition on, a client that accepts application/json is answered as
        // if it had asked for application/graphql-response+json, and only a 2xx response is
        // written with application/json as its Content-Type. The same edition answers a request
        // body over the maximum request size with 413 rather than 400, a result that carries
        // errors beside its data with 294, a request the server read but cannot execute with 422
        // rather than 400, and a request whose method or Content-Type the endpoint does not
        // support with 405 or 415 rather than 404.
        var usesSeptember2026 = TransportVersion is not
            (HttpTransportVersion.Legacy or HttpTransportVersion.Draft20250508);
        _jsonFollowsGraphQLResponseRules = usesSeptember2026;
        _reportsContentTooLarge = usesSeptember2026;
        _reportsPartialSuccess = usesSeptember2026;
        _reportsUnprocessableRequest = usesSeptember2026;
        ReportsUnsupportedMethodOrMediaType = usesSeptember2026;

        // The formats the server can produce for each result kind, in the order it prefers them.
        // A tie on quality is resolved by this order.
        _singleFormats =
        [
            _graphqlResponseFormat,
            _legacyFormat,
            _multiPartFormat,
            _eventStreamFormat
        ];
        _streamFormats =
        [
            _graphqlResponseStreamFormat,
            _jsonLinesFormat,
            _multiPartFormat,
            _eventStreamFormat
        ];
        _subscriptionFormats =
        [
            _graphqlResponseStreamFormat,
            _jsonLinesFormat,
            _eventStreamFormat
        ];

        // Naming one of these outright is a request the server grants as it stands. Every other
        // format it can produce is a fallback, never something the client's ordering promotes.
        _singlePreferred = [_graphqlResponseFormat];
        _streamPreferred = [_graphqlResponseStreamFormat, _jsonLinesFormat];

        _incrementalDeliveryDefaultFormat = incrementalDeliveryFormat is IncrementalDeliveryFormat.Undefined
            ? IncrementalDeliveryFormat.Version_0_2
            : incrementalDeliveryFormat;
    }

    /// <summary>
    /// Gets the transport version the formatter writes responses against, with
    /// <see cref="HttpTransportVersion.Latest"/> resolved to the revision it stands for.
    /// </summary>
    internal HttpTransportVersion TransportVersion { get; }

    /// <summary>
    /// Whether a request whose method the GraphQL endpoint does not support is answered 405,
    /// and a POST request whose Content-Type it does not support is answered 415, rather than
    /// 404.
    /// </summary>
    internal bool ReportsUnsupportedMethodOrMediaType { get; }

    public RequestFlags CreateRequestFlags(
        AcceptMediaType[] acceptMediaTypes)
    {
        if (acceptMediaTypes.Length == 0)
        {
            return RequestFlags.AllowLegacy;
        }

        var flags = RequestFlags.None;

        ref var searchSpace = ref MemoryMarshal.GetReference(acceptMediaTypes.AsSpan());

        for (var i = 0; i < acceptMediaTypes.Length; i++)
        {
            var acceptMediaType = Unsafe.Add(ref searchSpace, i);

            // RFC 9110, section 12.4.2: a media type with q=0 is not acceptable. Excluding it
            // here leaves the request with no usable media type, which the middleware answers
            // with 406 before a response is ever formatted.
            if (GetQuality(acceptMediaType) is 0)
            {
                continue;
            }

            flags |= CreateRequestFlags(acceptMediaType);

            if (flags is RequestFlags.AllowAll)
            {
                return RequestFlags.AllowAll;
            }
        }

        return flags;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected virtual RequestFlags CreateRequestFlags(
        AcceptMediaType acceptMediaType)
    {
        var flags = RequestFlags.None;

        if (acceptMediaType.Kind is ApplicationGraphQL or ApplicationJson or AllApplication)
        {
            flags |= RequestFlags.AllowQuery;
            flags |= RequestFlags.AllowMutation;
        }

        if (acceptMediaType.Kind is MultiPartMixed or AllMultiPart)
        {
            flags |= RequestFlags.AllowQuery;
            flags |= RequestFlags.AllowMutation;
            flags |= RequestFlags.AllowStreams;
        }

        if (acceptMediaType.Kind
            is ApplicationGraphQLStream or EventStream or AllText or ApplicationJsonLines or All)
        {
            flags = RequestFlags.AllowAll;
        }

        return flags;
    }

    public async ValueTask FormatAsync(
        HttpResponse response,
        IExecutionResult result,
        AcceptMediaType[] acceptMediaTypes,
        HttpStatusCode? proposedStatusCode,
        CancellationToken cancellationToken)
    {
        var resultToWrite = result;
        var statusCode =
            ProposeStatusCodeForRefusedOperationKind(result, acceptMediaTypes, proposedStatusCode);
        OperationResult? notAcceptable = null;

        if (!TryGetFormatter(result, acceptMediaTypes, out var selectedAcceptMediaType, out var format))
        {
            // The request flags are validated before the operation runs, but they cannot know
            // which result kind it will produce, so an Accept header that excludes every format
            // this kind can be written in only becomes visible here. RFC 9110, section 15.5.7
            // answers that with a 406, and section 15.5.7 only recommends content rather than
            // requiring it. The error is written in the server's default format while the client
            // still accepts that format, and the status stands alone once it does not: a result
            // kind can be unwritable while a plain error remains readable, as a deferred result
            // is for a client that rejects every streaming media type but not application/json.
            if (MatchFormat(acceptMediaTypes, _defaultFormat.Kind).Quality is 0)
            {
                response.StatusCode = (int)(proposedStatusCode ?? HttpStatusCode.NotAcceptable);
                return;
            }

            notAcceptable = OperationResult.FromError(ErrorHelper.NoSupportedAcceptMediaType());
            resultToWrite = notAcceptable;
            selectedAcceptMediaType = default;
            format = _defaultFormat;
            statusCode = proposedStatusCode ?? HttpStatusCode.NotAcceptable;
        }

        try
        {
            await FormatInternalAsync(
                    response,
                    resultToWrite,
                    statusCode,
                    format,
                    selectedAcceptMediaType,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // if the request is aborted, we will fail gracefully.
        }
        finally
        {
            if (notAcceptable is not null)
            {
                await notAcceptable.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Resolves the status code for an operation kind the executor refused. RFC 9110, section
    /// 15.5.6 scopes a 405 to a method the target resource does not support, so a refusal no
    /// change of method can resolve is a 406 instead. An operation kind the client's own
    /// <c>Accept</c> header never granted is such a refusal, because every other method carries
    /// the same header and is refused alike.
    /// </summary>
    private HttpStatusCode? ProposeStatusCodeForRefusedOperationKind(
        IExecutionResult result,
        AcceptMediaType[] acceptMediaTypes,
        HttpStatusCode? proposedStatusCode)
    {
        if (proposedStatusCode.HasValue
            || result.ContextData is not { } contextData
            || !contextData.TryGetValue(ExecutionContextData.OperationNotAllowed, out var value)
            || value is not RequestFlags requiredFlag)
        {
            return proposedStatusCode;
        }

        return (CreateRequestFlags(acceptMediaTypes) & requiredFlag) == requiredFlag
            ? proposedStatusCode
            : HttpStatusCode.NotAcceptable;
    }

    private async ValueTask FormatInternalAsync(
        HttpResponse response,
        IExecutionResult result,
        HttpStatusCode? proposedStatusCode,
        FormatInfo format,
        AcceptMediaType acceptMediaType,
        CancellationToken cancellationToken)
    {
        var formatFlags = ResolveResultFormatFlags(acceptMediaType);

        switch (result)
        {
            case OperationResult operationResult:
            {
                var statusCode = (int)OnDetermineStatusCode(operationResult, format, proposedStatusCode);

                response.ContentType = GetContentType(format, statusCode);
                response.StatusCode = statusCode;

                // A 405 lists the methods that can satisfy the request, per RFC 9110, sections
                // 15.5.6 and 10.2.1: the ones a refused result names, otherwise POST for a GET or
                // HEAD. A status code an overriding formatter chose is left alone, along with its
                // Allow header.
                if (statusCode is (int)HttpStatusCode.MethodNotAllowed
                    && result.ContextData.ContainsKey(ExecutionContextData.OperationNotAllowed))
                {
                    if (result.ContextData.TryGetValue(
                            HttpResultContextData.AllowedMethods,
                            out var allowed)
                        && allowed is string allowedMethods)
                    {
                        response.Headers.Allow = allowedMethods;

                        if (result.ContextData.ContainsKey(HttpResultContextData.AcceptQuery))
                        {
                            response.Headers[HttpHeaderKeys.AcceptQuery] =
                                HttpHeaderValues.AcceptQueryMediaTypes;
                        }
                    }
                    else if (response.HttpContext.Request.IsGetOrHeadMethod())
                    {
                        response.Headers.Allow = HttpMethods.Post;
                    }
                }

                if (result.ContextData.TryGetValue(ExecutionContextData.CacheControlHeaderValue, out var value)
                    && value is CacheControlHeaderValue cacheControlHeaderValue)
                {
                    response.GetTypedHeaders().CacheControl = cacheControlHeaderValue;
                }

                if (result.ContextData.TryGetValue(ExecutionContextData.VaryHeaderValue, out var varyValue)
                    && varyValue is string varyHeaderValue)
                {
                    response.Headers.AppendVary(varyHeaderValue);
                }

                if (statusCode is (int)HttpStatusCode.Unauthorized
                    && result.ContextData.TryGetValue(
                        ExecutionContextData.WwwAuthenticateHeaderValue,
                        out var challengeValue)
                    && challengeValue is string challengeHeaderValue)
                {
                    response.Headers.WWWAuthenticate = challengeHeaderValue;
                }

                OnWriteResponseHeaders(operationResult, format, response.Headers);

                if (format.Kind is ResponseContentType.GraphQLResponse or ResponseContentType.Json)
                {
                    await FormatWithContentLengthAsync(
                            response,
                            operationResult,
                            format,
                            formatFlags,
                            cancellationToken)
                        .ConfigureAwait(false);
                    break;
                }

                await format.Formatter
                    .FormatAsync(
                        result,
                        response.BodyWriter,
                        formatFlags,
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                break;
            }

            case OperationResultBatch resultBatch:
            {
                var statusCode = (int)OnDetermineStatusCode(resultBatch, format, proposedStatusCode);

                response.ContentType = format.ContentType;
                response.StatusCode = statusCode;
                response.Headers.CacheControl = HttpHeaderValues.NoCache;
                OnWriteResponseHeaders(resultBatch, format, response.Headers);

                if (format.Formatter is JsonLinesResultFormatter jsonLinesFormatter)
                {
                    await SendBatchAsync(
                            response,
                            jsonLinesFormatter.FormatBatchAsync(
                                resultBatch,
                                response.BodyWriter,
                                formatFlags,
                                cancellationToken),
                            cancellationToken)
                        .ConfigureAwait(false);
                    break;
                }

                await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);

                await format.Formatter
                    .FormatAsync(
                        result,
                        response.BodyWriter,
                        formatFlags,
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                break;
            }

            case IResponseStream responseStream:
            {
                var statusCode = (int)OnDetermineStatusCode(responseStream, format, proposedStatusCode);

                response.ContentType = format.ContentType;
                response.StatusCode = statusCode;
                response.Headers.CacheControl = HttpHeaderValues.NoCache;
                OnWriteResponseHeaders(responseStream, format, response.Headers);

                if (responseStream.Kind is BatchResult
                    && format.Formatter is JsonLinesResultFormatter jsonLinesFormatter)
                {
                    await SendBatchAsync(
                            response,
                            jsonLinesFormatter.FormatBatchAsync(
                                responseStream,
                                response.BodyWriter,
                                formatFlags,
                                cancellationToken),
                            cancellationToken)
                        .ConfigureAwait(false);
                    break;
                }

                await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);

                await format.Formatter
                    .FormatAsync(
                        result,
                        response.BodyWriter,
                        formatFlags,
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                break;
            }

            default:
                // we should not hit this point except in the case that we introduce a new
                // ExecutionResultKind and forget to update this method.
                throw ThrowHelper.Formatter_ResultKindNotSupported();
        }
    }

    /// <summary>
    /// Writes a single result with a <c>Content-Length</c>. A formatter exception aborts the
    /// request instead of producing an error response.
    /// </summary>
    private static async ValueTask FormatWithContentLengthAsync(
        HttpResponse response,
        OperationResult result,
        FormatInfo format,
        ExecutionResultFormatFlags formatFlags,
        CancellationToken cancellationToken)
    {
        var buffer = ResponseBodyBuffer.Rent();

        try
        {
            try
            {
                // The default JSON formatter writes into the buffer without batching writes first.
                if (format.Formatter is JsonResultFormatter jsonFormatter
                    && (formatFlags is ExecutionResultFormatFlags.None || !result.IsIncremental))
                {
                    jsonFormatter.Format(result, buffer);
                }
                else
                {
                    await format.Formatter
                        .FormatAsync(
                            result,
                            buffer,
                            formatFlags,
                            cancellationToken: cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            catch (Exception ex)
                when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                response.HttpContext.Abort();
                throw;
            }

            if (buffer.CompletionException is { } completionException)
            {
                await response.StartAsync(cancellationToken).ConfigureAwait(false);
                await response.BodyWriter.CompleteAsync(completionException).ConfigureAwait(false);
                return;
            }

            response.ContentLength = buffer.Length;

            await response.StartAsync(cancellationToken).ConfigureAwait(false);

            var bodyWriter = response.BodyWriter;

            while (buffer.CopyTo(bodyWriter))
            {
                var flushResult = await bodyWriter
                    .FlushAsync(cancellationToken)
                    .ConfigureAwait(false);

                if (flushResult.IsCompleted)
                {
                    return;
                }
            }

            await bodyWriter.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            buffer.Dispose();
        }
    }

    /// <summary>
    /// Sends a batch answer that <paramref name="format"/> left unflushed with a
    /// <c>Content-Length</c>; a negative length means the formatter has flushed the answer.
    /// A formatter exception before the response has started aborts the request instead of
    /// producing an error response.
    /// </summary>
    private static async ValueTask SendBatchAsync(
        HttpResponse response,
        ValueTask<long> format,
        CancellationToken cancellationToken)
    {
        long length;

        try
        {
            length = await format.ConfigureAwait(false);
        }
        catch (Exception ex)
            when (!response.HasStarted
                && (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
        {
            response.HttpContext.Abort();
            throw;
        }

        if (length < 0)
        {
            return;
        }

        if (!response.HasStarted)
        {
            response.ContentLength = length;
        }

        await response.BodyWriter.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ExecutionResultFormatFlags ResolveResultFormatFlags(
        AcceptMediaType acceptMediaType)
    {
        var format = acceptMediaType.IncrementalDeliveryFormat is IncrementalDeliveryFormat.Undefined
            ? _incrementalDeliveryDefaultFormat
            : acceptMediaType.IncrementalDeliveryFormat;

        return format is IncrementalDeliveryFormat.Version_0_1
            ? ExecutionResultFormatFlags.IncrementalRfc1
            : ExecutionResultFormatFlags.None;
    }

    /// <summary>
    /// Gets the <c>Content-Type</c> of a single result. From the September 2026 edition on, a
    /// response written as <c>application/json</c> keeps that media type only when its status
    /// is a <c>2xx</c>, and otherwise carries <c>application/graphql-response+json</c>.
    /// </summary>
    private string GetContentType(FormatInfo format, int statusCode)
    {
        if (_jsonFollowsGraphQLResponseRules
            && format.Kind is ResponseContentType.Json
            && statusCode is < 200 or >= 300)
        {
            return _graphqlResponseFormat.ContentType;
        }

        return format.ContentType;
    }

    public ValueTask FormatAsync(
        HttpResponse response,
        ISchemaDefinition schema,
        ulong version,
        CancellationToken cancellationToken)
        => FormatAsync(response, schema, version, specVersion: null, cancellationToken);

    public async ValueTask FormatAsync(
        HttpResponse response,
        ISchemaDefinition schema,
        ulong version,
        GraphQLSpecVersion? specVersion,
        CancellationToken cancellationToken)
    {
        var key = new SchemaCacheKey(schema.Name, specVersion);
        var output = _schemaCache.GetOrAdd(key, Update);

        if (output.Version < version)
        {
            lock (_schemaCache)
            {
                if (!_schemaCache.TryGetValue(key, out output)
                    || output.Version < version)
                {
                    _schemaCache[key] = output = Update(key);
                }
            }
        }

        var memory = output.AsMemory();
        response.ContentType = ContentType.GraphQL;
        response.Headers.SetContentDisposition(output.FileName);
        response.Headers.ETag = output.ETag;
        response.Headers.LastModified = output.LastModified;
        response.Headers.CacheControl = "public, max-age=3600, must-revalidate";
        response.Headers.ContentLength = memory.Length;
        await response.Body.WriteAsync(memory, cancellationToken).ConfigureAwait(false);
        return;

        CachedSchemaOutput Update(SchemaCacheKey _)
            => new(schema, version, specVersion, _timeProvider.UtcNow);
    }

    public ValueTask FormatSemanticNonNullSchemaAsync(
        HttpResponse response,
        ISchemaDefinition schema,
        ulong version,
        CancellationToken cancellationToken)
        => FormatSemanticNonNullSchemaAsync(response, schema, version, specVersion: null, cancellationToken);

    public async ValueTask FormatSemanticNonNullSchemaAsync(
        HttpResponse response,
        ISchemaDefinition schema,
        ulong version,
        GraphQLSpecVersion? specVersion,
        CancellationToken cancellationToken)
    {
        var key = new SchemaCacheKey(schema.Name, specVersion);
        var output = _semanticNonNullSchemaCache.GetOrAdd(key, Update);

        if (output.Version < version)
        {
            lock (_semanticNonNullSchemaCache)
            {
                if (!_semanticNonNullSchemaCache.TryGetValue(key, out output)
                    || output.Version < version)
                {
                    _semanticNonNullSchemaCache[key] = output = Update(key);
                }
            }
        }

        var memory = output.AsMemory();
        response.ContentType = ContentType.GraphQL;
        response.Headers.SetContentDisposition(output.FileName);
        response.Headers.ETag = output.ETag;
        response.Headers.LastModified = output.LastModified;
        response.Headers.CacheControl = "public, max-age=3600, must-revalidate";
        response.Headers.ContentLength = memory.Length;
        await response.Body.WriteAsync(memory, cancellationToken).ConfigureAwait(false);
        return;

        CachedSemanticNonNullSchemaOutput Update(SchemaCacheKey _)
            => new(schema, version, specVersion, _timeProvider.UtcNow);
    }

    /// <summary>
    /// Determines which status code shall be returned for this result.
    /// </summary>
    /// <param name="result">
    /// The <see cref="OperationResult"/>.
    /// </param>
    /// <param name="format">
    /// Provides information about the transport format that is applied.
    /// </param>
    /// <param name="proposedStatusCode">
    /// The proposed status code of the middleware.
    /// </param>
    /// <returns>
    /// Returns the <see cref="HttpStatusCode"/> that the formatter must use.
    /// </returns>
    protected virtual HttpStatusCode OnDetermineStatusCode(
        OperationResult result,
        FormatInfo format,
        HttpStatusCode? proposedStatusCode)
    {
        if (format.Kind is ResponseContentType.Json && !_jsonFollowsGraphQLResponseRules)
        {
            // the legacy transport preserves the pre-spec behavior of always returning
            // 200 for the application/json response content-type.
            if (TransportVersion is HttpTransportVersion.Legacy)
            {
                return HttpStatusCode.OK;
            }

            // under the 2025-05-08 revision, the application/json response content-type
            // returns 200 for every well-formed request regardless of errors raised. the
            // only 4xx is 400 for requests the server cannot interpret, such as a JSON body
            // or a request parameter it cannot read. honor a proposed 400; everything else,
            // including an unexpected 500, stays 200.
            return proposedStatusCode is HttpStatusCode.BadRequest
                ? HttpStatusCode.BadRequest
                : HttpStatusCode.OK;
        }

        // a text/event-stream response of a request error without data that requests
        // 401 or 403 keeps that status.
        if (format.Kind is ResponseContentType.EventStream
            && !result.Data.HasValue
            && RequestedStatusCode.TryGet(result.ContextData, out var requested)
            && requested is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return requested;
        }

        // if we are sending a single result with the multipart/mixed header or
        // with a text/event-stream response content-type, we as well will just
        // respond with an OK status code.
        if (format.Kind is ResponseContentType.MultiPartMixed or ResponseContentType.EventStream)
        {
            return HttpStatusCode.OK;
        }

        // in the case of the application/graphql-response+json, and of application/json from
        // the September 2026 edition on, we will use status code to indicate certain kinds of
        // error categories.
        if (format.Kind is ResponseContentType.GraphQLResponse or ResponseContentType.Json)
        {
            // if a status code was proposed by the middleware, we will in general accept it.
            // the middleware is implemented in a way that they will propose status code for
            // the application/graphql-response+json response content-type.
            if (proposedStatusCode.HasValue)
            {
                // From the September 2026 edition on, a request the server read but that is not a
                // well-formed GraphQL over HTTP request is answered 422 rather than the proposed
                // 400, which stays for a body the server could not read at all.
                if (_reportsUnprocessableRequest
                    && proposedStatusCode is HttpStatusCode.BadRequest
                    && result.ContextData.ContainsKey(HttpResultContextData.RequestNotWellFormed))
                {
                    return HttpStatusCode.UnprocessableContent;
                }

                // From the September 2026 edition on, a request body over the maximum request size
                // is answered 413.
                if (_reportsContentTooLarge
                    && proposedStatusCode is HttpStatusCode.BadRequest
                    && result.ContextData.ContainsKey(HttpResultContextData.RequestTooLarge))
                {
                    return HttpStatusCode.RequestEntityTooLarge;
                }

                return proposedStatusCode.Value;
            }

            // if the GraphQL result has context data, we will check if some middleware provided
            // a status code or indicated an error that should be interpreted as a status code.
            if (result.ContextData is { Count: > 0 } contextData)
            {
                // First, we check if there is an explicit HTTP status code override by the user.
                if (RequestedStatusCode.TryGet(contextData, out var statusCode))
                {
                    return statusCode;
                }

                // Next, we check if the validation of the request failed. Such a request is
                // answered 400, or 422 from the September 2026 edition on.
                if (contextData.ContainsKey(ExecutionContextData.ValidationErrors))
                {
                    return _reportsUnprocessableRequest
                        ? HttpStatusCode.UnprocessableContent
                        : HttpStatusCode.BadRequest;
                }

                if (contextData.ContainsKey(ExecutionContextData.OperationNotAllowed))
                {
                    return HttpStatusCode.MethodNotAllowed;
                }
            }

            // If data is set, then the execution as begun and has produced a result.
            // The result of executing GraphQL operation may contain partial data as
            // well as encountered errors. Errors that happen during execution of the
            // GraphQL operation typically become part of the result, as long as the
            // server is still able to produce a well-formed response.
            // Even null represents a valid response, in this case of a non-null propagation
            // that erased the result.
            if (result.Data.HasValue)
            {
                // From the September 2026 edition on, a result that carries errors beside its data
                // is a partial success and is answered with 294.
                return _reportsPartialSuccess && result.Errors.Count > 0
                    ? PartialSuccess
                    : HttpStatusCode.OK;
            }

            // if data was never set the result is not valid and execution has never started. such
            // a request is answered 400, or 422 from the September 2026 edition on, unless the user
            // overrode the status code above.
            return _reportsUnprocessableRequest
                ? HttpStatusCode.UnprocessableContent
                : HttpStatusCode.BadRequest;
        }

        // we allow for users to implement alternative protocols or response content-type.
        // if we end up here, the user did not fully implement all necessary parts to add support
        // for an alternative protocols or response content-type.
        throw ThrowHelper.Formatter_ResponseContentTypeNotSupported(format.ContentType);
    }

    /// <summary>
    /// Override to write response headers to the response message before
    /// the formatter starts writing the response body.
    /// </summary>
    /// <param name="result">
    /// The <see cref="OperationResult"/>.
    /// </param>
    /// <param name="format">
    /// Provides information about the transport format that is applied.
    /// </param>
    /// <param name="headers">
    /// The header dictionary.
    /// </param>
    protected virtual void OnWriteResponseHeaders(
        OperationResult result,
        FormatInfo format,
        IHeaderDictionary headers)
    {
    }

    /// <summary>
    /// Determines which status code shall be returned for this response stream.
    /// </summary>
    /// <param name="responseStream">
    /// The <see cref="IResponseStream"/>.
    /// </param>
    /// <param name="format">
    /// Provides information about the transport format that is applied.
    /// </param>
    /// <param name="proposedStatusCode">
    /// The proposed status code of the middleware.
    /// </param>
    /// <returns>
    /// Returns the <see cref="HttpStatusCode"/> that the formatter must use.
    /// </returns>
    protected virtual HttpStatusCode OnDetermineStatusCode(
        IResponseStream responseStream,
        FormatInfo format,
        HttpStatusCode? proposedStatusCode)
    {
        // if we are sending a response stream with the multipart/mixed header or
        // with a text/event-stream response content-type, we as well will just
        // respond with an OK status code.
        if (format.Kind is ResponseContentType.MultiPartMixed
            or ResponseContentType.EventStream
            or ResponseContentType.GraphQLResponseStream
            or ResponseContentType.JsonLines)
        {
            return HttpStatusCode.OK;
        }

        // we allow for users to implement alternative protocols or response content-type.
        // if we end up here, the user did not fully implement all necessary parts to add support
        // for an alternative protocols or response content-type.
        throw ThrowHelper.Formatter_ResponseContentTypeNotSupported(format.ContentType);
    }

    /// <summary>
    /// Override to write response headers to the response message before
    /// the formatter starts writing the response body.
    /// </summary>
    /// <param name="responseStream">
    /// The <see cref="IResponseStream"/>.
    /// </param>
    /// <param name="format">
    /// Provides information about the transport format that is applied.
    /// </param>
    /// <param name="headers">
    /// The header dictionary.
    /// </param>
    protected virtual void OnWriteResponseHeaders(
        IResponseStream responseStream,
        FormatInfo format,
        IHeaderDictionary headers)
    {
    }

    /// <summary>
    /// Determines which status code shall be returned for a result batch.
    /// </summary>
    /// <param name="resultBatch">
    /// The <see cref="OperationResultBatch"/>.
    /// </param>
    /// <param name="format">
    /// Provides information about the transport format that is applied.
    /// </param>
    /// <param name="proposedStatusCode">
    /// The proposed status code of the middleware.
    /// </param>
    /// <returns>
    /// Returns the <see cref="HttpStatusCode"/> that the formatter must use.
    /// </returns>
    protected virtual HttpStatusCode OnDetermineStatusCode(
        OperationResultBatch resultBatch,
        FormatInfo format,
        HttpStatusCode? proposedStatusCode)
        => HttpStatusCode.OK;

    /// <summary>
    /// Override to write response headers to the response message before
    /// the formatter starts writing the response body.
    /// </summary>
    /// <param name="resultBatch">
    /// The <see cref="OperationResultBatch"/>.
    /// </param>
    /// <param name="format">
    /// Provides information about the transport format that is applied.
    /// </param>
    /// <param name="headers">
    /// The header dictionary.
    /// </param>
    protected virtual void OnWriteResponseHeaders(
        OperationResultBatch resultBatch,
        FormatInfo format,
        IHeaderDictionary headers)
    {
    }

    private bool TryGetFormatter(
        IExecutionResult result,
        AcceptMediaType[] acceptMediaTypes,
        out AcceptMediaType selectedAcceptMediaType,
        [NotNullWhen(true)] out FormatInfo? format)
    {
        selectedAcceptMediaType = default;
        format = null;

        // There is no Accept header present, so the server is allowed
        // to select what makes the most sense for the response.
        if (acceptMediaTypes.Length == 0)
        {
            format = result.Kind switch
            {
                SingleResult => _defaultFormat,
                DeferredResult or BatchResult => _multiPartFormat,
                SubscriptionResult => _eventStreamFormat,
                _ => null
            };

            return format is not null;
        }

        var candidates = result.Kind switch
        {
            SingleResult => _singleFormats,
            SubscriptionResult => _subscriptionFormats,
            _ => _streamFormats
        };

        // The format each result kind falls back to, which is the one chosen above for a request
        // that carries no Accept header at all. It settles ties between formats that only a
        // wildcard matched, because such a header names none of them in particular.
        var wildcardDefault = result.Kind switch
        {
            SingleResult => _defaultFormat,
            SubscriptionResult => _eventStreamFormat,
            _ => _multiPartFormat
        };

        var preferred = result.Kind is SingleResult ? _singlePreferred : _streamPreferred;

        // Every format the server can produce for this result is scored against the header, on
        // three keys in order.
        //
        // Quality first, per RFC 9110, sections 12.4.2 and 12.5.1. Scoring the server's formats
        // rather than walking the client's ranges is what lets a specific range override a
        // wildcard in both directions, whether it raises or removes a format.
        //
        // Then whether the client asked for the format or merely allowed it. Naming a preferred
        // format outright is a request, and so is a wildcard, which asks for the default; any
        // other match is a fallback.
        //
        // Then, between two requests, the one the client wrote first. Section 12.5.1 gives that
        // order no meaning, so this is the server's own choice among equally acceptable media
        // types, and it keeps a named format from losing to a wildcard beside it.
        var bestQuality = 0d;
        var bestRequested = false;
        var bestPosition = int.MaxValue;

        foreach (var candidate in candidates)
        {
            var match = MatchFormat(acceptMediaTypes, candidate.Kind);

            if (match.Quality is 0)
            {
                continue;
            }

            // For a single result, */* covers the two JSON media types only, so multipart/mixed
            // and text/event-stream are candidates only when named or covered by a type/* range.
            if (result.Kind is SingleResult
                && candidate.Kind is ResponseContentType.MultiPartMixed
                    or ResponseContentType.EventStream
                && acceptMediaTypes[match.RangeIndex].Kind is All)
            {
                continue;
            }

            var named = match.NamedPosition >= 0 && Contains(preferred, candidate);
            var byWildcard =
                match.WildcardPosition >= 0 && ReferenceEquals(candidate, wildcardDefault);
            var position = int.MaxValue;

            if (named)
            {
                position = match.NamedPosition;
            }

            if (byWildcard && match.WildcardPosition < position)
            {
                position = match.WildcardPosition;
            }

            var requested = named || byWildcard;

            if (match.Quality > bestQuality
                || (match.Quality.Equals(bestQuality)
                    && requested
                    && (!bestRequested || position < bestPosition)))
            {
                bestQuality = match.Quality;
                bestRequested = requested;
                bestPosition = position;
                selectedAcceptMediaType = acceptMediaTypes[match.RangeIndex];
                format = candidate;
            }
        }

        return format is not null;
    }

    private static bool Contains(FormatInfo[] formats, FormatInfo format)
    {
        foreach (var candidate in formats)
        {
            if (ReferenceEquals(candidate, format))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Matches one response content type against the header. The quality comes from the media
    /// range with the highest precedence that matches it, per RFC 9110, section 12.5.1, where a
    /// specific media type outranks <c>type/*</c>, which outranks <c>*/*</c>; a quality of zero
    /// means not acceptable, per section 12.4.2. The two positions are reported separately
    /// because a format can be both named and covered by a wildcard, and each carries a
    /// different request from the client.
    /// </summary>
    private static FormatMatch MatchFormat(
        AcceptMediaType[] acceptMediaTypes,
        ResponseContentType contentType)
    {
        var exactKind = GetExactKind(contentType);
        var wildcardKind = GetWildcardKind(contentType);
        var precedence = 0;
        var quality = 0d;
        var namedPosition = -1;
        var wildcardPosition = -1;
        var rangeIndex = -1;

        for (var i = 0; i < acceptMediaTypes.Length; i++)
        {
            ref readonly var acceptMediaType = ref acceptMediaTypes[i];
            int candidate;

            if (acceptMediaType.Kind == exactKind)
            {
                candidate = ExactRange;
            }
            else if (acceptMediaType.Kind == wildcardKind)
            {
                candidate = TypeWildcardRange;
            }
            else if (acceptMediaType.Kind is All)
            {
                candidate = FullWildcardRange;
            }
            else
            {
                continue;
            }

            if (candidate is ExactRange)
            {
                if (namedPosition < 0)
                {
                    namedPosition = i;
                }
            }
            else if (wildcardPosition < 0)
            {
                wildcardPosition = i;
            }

            if (candidate < precedence)
            {
                continue;
            }

            var candidateQuality = GetQuality(acceptMediaType);

            if (candidate > precedence || candidateQuality > quality)
            {
                precedence = candidate;
                quality = candidateQuality;
                rangeIndex = i;
            }
        }

        return new FormatMatch(quality, namedPosition, wildcardPosition, rangeIndex);
    }

    /// <summary>
    /// How one response content type fared against the client's Accept header. The range the
    /// quality came from is carried as an index into the header, <c>-1</c> when none matched,
    /// so that scoring a format does not copy an <see cref="AcceptMediaType"/>.
    /// </summary>
    private readonly record struct FormatMatch(
        double Quality,
        int NamedPosition,
        int WildcardPosition,
        int RangeIndex);

    /// <summary>
    /// Gets the media range that names a response content type exactly.
    /// </summary>
    private static AcceptMediaTypeKind GetExactKind(ResponseContentType contentType)
        => contentType switch
        {
            ResponseContentType.GraphQLResponse => ApplicationGraphQL,
            ResponseContentType.GraphQLResponseStream => ApplicationGraphQLStream,
            ResponseContentType.Json => ApplicationJson,
            ResponseContentType.JsonLines => ApplicationJsonLines,
            ResponseContentType.MultiPartMixed => MultiPartMixed,
            ResponseContentType.EventStream => EventStream,
            _ => Unknown
        };

    /// <summary>
    /// Gets the <c>type/*</c> range that covers a response content type.
    /// </summary>
    private static AcceptMediaTypeKind GetWildcardKind(ResponseContentType contentType)
        => contentType switch
        {
            ResponseContentType.MultiPartMixed => AllMultiPart,
            ResponseContentType.EventStream => AllText,
            _ => AllApplication
        };

    /// <summary>
    /// The media-range precedence levels of RFC 9110, section 12.5.1, from most to least
    /// specific: a named media type, then <c>type/*</c>, then <c>*/*</c>.
    /// </summary>
    private const int ExactRange = 3;
    private const int TypeWildcardRange = 2;
    private const int FullWildcardRange = 1;

    private static double GetQuality(AcceptMediaType mediaType)
        => mediaType.Quality ?? 1.0;

    /// <summary>
    /// Returns whether the Accept header rates <c>text/html</c> strictly above every media
    /// type the formatter writes, where a media type no range covers has quality zero.
    /// </summary>
    internal static bool PrefersHtml(AcceptMediaType[] acceptMediaTypes)
    {
        var htmlQuality = GetHtmlQuality(acceptMediaTypes);

        foreach (var contentType in s_responseContentTypes)
        {
            if (MatchFormat(acceptMediaTypes, contentType).Quality >= htmlQuality)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Gets the quality of the most specific media range that covers <c>text/html</c>, or
    /// zero when no range covers it.
    /// </summary>
    private static double GetHtmlQuality(AcceptMediaType[] acceptMediaTypes)
    {
        var precedence = 0;
        var quality = 0d;

        for (var i = 0; i < acceptMediaTypes.Length; i++)
        {
            ref readonly var acceptMediaType = ref acceptMediaTypes[i];
            int candidate;

            if (acceptMediaType.Type.Equals(
                    ContentType.Types.Text,
                    StringComparison.OrdinalIgnoreCase)
                && acceptMediaType.SubType.Equals(
                    ContentType.SubTypes.Html,
                    StringComparison.OrdinalIgnoreCase))
            {
                candidate = ExactRange;
            }
            else if (acceptMediaType.Kind is AllText)
            {
                candidate = TypeWildcardRange;
            }
            else if (acceptMediaType.Kind is All)
            {
                candidate = FullWildcardRange;
            }
            else
            {
                continue;
            }

            if (candidate < precedence)
            {
                continue;
            }

            var candidateQuality = GetQuality(acceptMediaType);

            if (candidate > precedence || candidateQuality > quality)
            {
                precedence = candidate;
                quality = candidateQuality;
            }
        }

        return quality;
    }

    /// <summary>
    /// Throws <see cref="ArgumentOutOfRangeException"/> when <paramref name="version"/> is not a
    /// member of <see cref="HttpTransportVersion"/>.
    /// </summary>
    internal static void EnsureTransportVersionIsSupported(
        HttpTransportVersion version,
        string paramName)
        => ResolveTransportVersion(version, paramName);

    private static HttpTransportVersion ResolveTransportVersion(
        HttpTransportVersion version,
        string paramName)
        => version switch
        {
            HttpTransportVersion.Latest => LatestTransportVersion,
            HttpTransportVersion.Legacy => HttpTransportVersion.Legacy,
#pragma warning disable CS0618 // The obsolete value stays supported.
            HttpTransportVersion.Draft20230127 => HttpTransportVersion.Draft20250508,
#pragma warning restore CS0618
            HttpTransportVersion.Draft20250508 => HttpTransportVersion.Draft20250508,
            HttpTransportVersion.September2026 => HttpTransportVersion.September2026,
            _ => throw ThrowHelper.Formatter_TransportVersionNotSupported(paramName, version)
        };

    internal static DefaultHttpResponseFormatter Create(
        HttpResponseFormatterOptions options,
        ITimeProvider timeProvider,
        IncrementalDeliveryFormat incrementalDeliveryFormat)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        return new SealedDefaultHttpResponseFormatter(options, timeProvider, incrementalDeliveryFormat);
    }

    /// <summary>
    /// Representation of a resolver format, containing the formatter and the content type.
    /// </summary>
    protected sealed class FormatInfo
    {
        /// <summary>
        /// Initializes a new instance of <see cref="FormatInfo"/>.
        /// </summary>
        public FormatInfo(
            string contentType,
            ResponseContentType kind,
            IExecutionResultFormatter formatter)
        {
            ContentType = contentType;
            Kind = kind;
            Formatter = formatter;
        }

        /// <summary>
        /// Gets the response content type.
        /// </summary>
        public string ContentType { get; }

        /// <summary>
        /// Gets an enum value representing well-known response content types.
        /// This prop is an optimization that helps to avoid comparing strings.
        /// </summary>
        public ResponseContentType Kind { get; }

        /// <summary>
        /// Gets the formatter that creates the body of the HTTP response.
        /// </summary>
        public IExecutionResultFormatter Formatter { get; }
    }

    private enum ResultKind
    {
        Single,
        Stream,
        Subscription
    }

    private sealed class SealedDefaultHttpResponseFormatter(
        HttpResponseFormatterOptions options,
        ITimeProvider timeProvider,
        IncrementalDeliveryFormat incrementalDeliveryFormat)
        : DefaultHttpResponseFormatter(options, timeProvider, incrementalDeliveryFormat);

    private sealed class CachedSchemaOutput
    {
        private readonly byte[] _schema;

        public CachedSchemaOutput(
            ISchemaDefinition schema,
            ulong version,
            GraphQLSpecVersion? specVersion,
            DateTimeOffset lastModifiedTime)
        {
            _schema = Encoding.UTF8.GetBytes(
                SchemaFormatter.FormatAsString(
                    schema,
                    new SchemaFormatterOptions
                    {
                        IncludeInternalDirectives = false,
                        SpecVersion = specVersion
                    }));
            FileName = GetSchemaFileName(schema);
            ETag = CreateETag(_schema, version);
            LastModified = lastModifiedTime.ToString("R");
            Version = version;
        }

        public string FileName { get; }

        public string ETag { get; }

        public ulong Version { get; }

        public string LastModified { get; }

        public ReadOnlyMemory<byte> AsMemory() => _schema;

        private static string CreateETag(byte[] schema, ulong version)
        {
            Span<byte> hashBytes = stackalloc byte[32];
            SHA256.HashData(schema, hashBytes);
            var hash = Convert.ToBase64String(hashBytes);
            return $"\"{version}-{hash}\"";
        }

        private static string GetSchemaFileName(ISchemaDefinition schema)
            => schema.Name.Equals(ISchemaDefinition.DefaultName, StringComparison.OrdinalIgnoreCase)
                ? "schema.graphql"
                : schema.Name + ".schema.graphql";
    }

    private sealed class CachedSemanticNonNullSchemaOutput
    {
        private readonly byte[] _schema;

        public CachedSemanticNonNullSchemaOutput(
            ISchemaDefinition schema,
            ulong version,
            GraphQLSpecVersion? specVersion,
            DateTimeOffset lastModifiedTime)
        {
            _schema = Encoding.UTF8.GetBytes(
                SchemaFormatter.FormatAsString(
                    schema,
                    new SchemaFormatterOptions
                    {
                        IncludeInternalDirectives = false,
                        SpecVersion = specVersion,
                        RewriteToSemanticNonNull = true
                    }));
            FileName = GetSchemaFileName(schema);
            ETag = CreateETag(_schema, version);
            LastModified = lastModifiedTime.ToString("R");
            Version = version;
        }

        public string FileName { get; }

        public string ETag { get; }

        public ulong Version { get; }

        public string LastModified { get; }

        public ReadOnlyMemory<byte> AsMemory() => _schema;

        private static string CreateETag(byte[] schema, ulong version)
        {
            Span<byte> hashBytes = stackalloc byte[32];
            SHA256.HashData(schema, hashBytes);
            var hash = Convert.ToBase64String(hashBytes);
            return $"\"{version}-{hash}\"";
        }

        private static string GetSchemaFileName(ISchemaDefinition schema)
            => schema.Name.Equals(ISchemaDefinition.DefaultName, StringComparison.OrdinalIgnoreCase)
                ? "schema.graphql"
                : schema.Name + ".schema.graphql";
    }

    private readonly record struct SchemaCacheKey(string SchemaName, GraphQLSpecVersion? SpecVersion);
}
