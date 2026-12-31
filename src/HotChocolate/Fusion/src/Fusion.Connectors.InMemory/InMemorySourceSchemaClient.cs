using System.Buffers;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Features;
using HotChocolate.Language;
using HotChocolate.Fusion.Properties;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Text.Json;
using HotChocolate.Transport.Formatters;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Execution.Clients;

/// <summary>
/// An <see cref="ISourceSchemaClient"/> implementation that executes GraphQL operations
/// directly in-process via <see cref="RequestExecutorProxy"/>, bypassing any network transport.
/// </summary>
public sealed class InMemorySourceSchemaClient : ISourceSchemaClient
{
    private static readonly Uri s_uri = new("inmemory://localhost");
    private static readonly byte[] s_fileMarkerPrefix = "$.file("u8.ToArray();

    private static readonly JsonWriterOptions s_jsonWriterOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly RequestExecutorProxy _executor;
    private readonly JsonResultFormatter _formatter;
    private readonly ErrorHandlingMode? _onError;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of <see cref="InMemorySourceSchemaClient"/>.
    /// </summary>
    /// <param name="executor">
    /// The request executor proxy for the source schema.
    /// </param>
    /// <param name="formatter">
    /// The JSON result formatter used to serialize execution results.
    /// </param>
    /// <param name="onError">
    /// The error handling mode requested by the source schema.
    /// </param>
    public InMemorySourceSchemaClient(
        RequestExecutorProxy executor,
        JsonResultFormatter formatter,
        ErrorHandlingMode? onError = null)
    {
        ArgumentNullException.ThrowIfNull(executor);
        ArgumentNullException.ThrowIfNull(formatter);

        _executor = executor;
        _formatter = formatter;
        _onError = onError;
    }

    /// <inheritdoc />
    public SourceSchemaClientCapabilities Capabilities
        => SourceSchemaClientCapabilities.VariableBatching
            | SourceSchemaClientCapabilities.RequestBatching;

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceSchemaResult> ExecuteAsync(
        OperationPlanContext context,
        SourceSchemaClientRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (request.OperationType == OperationType.Subscription)
        {
            throw new InvalidOperationException(
                FusionExecutionResources.SourceSchemaClient_SubscriptionsNotSupportedByExecute);
        }

        ChunkedArrayWriter? buffer = null;
        var operationRequest = BuildOperationRequest(context, request, _onError, ref buffer);
        IExecutionResult result;

        try
        {
            result = await _executor
                .ExecuteAsync(operationRequest, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            operationRequest.Dispose();
            buffer?.Dispose();
            throw;
        }

        context.TrackTransport(request.Node, s_uri, "application/json");

        try
        {
            var variables = request.Variables;

            switch (variables.Length)
            {
                case 0:
                {
                    var document = OperationResultSerializer.SerializeToDocument(
                        context.Memory,
                        result.ExpectOperationResult(),
                        _formatter);
                    yield return new SourceSchemaResult(CompactPath.Root, document);
                    break;
                }

                case 1:
                {
                    var document = OperationResultSerializer.SerializeToDocument(
                        context.Memory,
                        result.ExpectOperationResult(),
                        _formatter);
                    var variable = variables[0];

                    yield return variable.AdditionalPaths.IsDefaultOrEmpty
                        ? new SourceSchemaResult(variable.Path, document)
                        : new SourceSchemaResult(variable.Path, document, additionalPaths: variable.AdditionalPaths);
                    break;
                }

                default:
                {
                    if (result is OperationResult singleResult)
                    {
                        // Single result for all variable sets (e.g. validation error).
                        var document = OperationResultSerializer.SerializeToDocument(
                            context.Memory,
                            singleResult,
                            _formatter);
                        var errorResult = new SourceSchemaResult(variables[0].Path, document);

                        for (var i = 0; i < variables.Length; i++)
                        {
                            var variable = variables[i];
                            yield return errorResult.WithPath(variable.Path, variable.AdditionalPaths);
                        }
                    }
                    else
                    {
                        // Variable batching, one result per variable set.
                        var resultBatch = (OperationResultBatch)result;

                        for (var i = 0; i < resultBatch.Results.Count; i++)
                        {
                            if (resultBatch.Results[i] is not OperationResult operationResult)
                            {
                                continue;
                            }

                            if (operationResult.VariableIndex is not { } index
                                || (uint)index >= (uint)variables.Length)
                            {
                                throw new InvalidOperationException(
                                    "The operation result is missing a valid variable index.");
                            }

                            var variable = variables[index];
                            var document = OperationResultSerializer.SerializeToDocument(
                                context.Memory,
                                operationResult,
                                _formatter);

                            yield return variable.AdditionalPaths.IsDefaultOrEmpty
                                ? new SourceSchemaResult(variable.Path, document)
                                : new SourceSchemaResult(variable.Path, document, additionalPaths: variable.AdditionalPaths);
                        }
                    }

                    break;
                }
            }
        }
        finally
        {
            await result.DisposeAsync().ConfigureAwait(false);
            buffer?.Dispose();
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceSchemaBatchResult> ExecuteBatchAsync(
        OperationPlanContext context,
        ImmutableArray<SourceSchemaClientRequest> requests,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ObjectDisposedException.ThrowIf(_disposed, this);

        // Build one IOperationRequest per source request.
        var operationRequests = new IOperationRequest[requests.Length];
        ChunkedArrayWriter? buffer = null;

        try
        {
            for (var i = 0; i < requests.Length; i++)
            {
                operationRequests[i] = BuildOperationRequest(context, requests[i], _onError, ref buffer);
            }
        }
        catch
        {
            for (var i = 0; i < operationRequests.Length; i++)
            {
                operationRequests[i]?.Dispose();
            }

            buffer?.Dispose();
            throw;
        }

        var batch = new OperationRequestBatch(operationRequests);
        IResponseStream responseStream;

        try
        {
            responseStream = await _executor
                .ExecuteBatchAsync(batch, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            buffer?.Dispose();
            throw;
        }

        context.TrackTransport(requests[0].Node, s_uri, "application/json");

        try
        {
            await foreach (var operationResult in responseStream
                .ReadResultsAsync()
                .WithCancellation(cancellationToken)
                .ConfigureAwait(false))
            {
                var requestIndex = ResolveRequestIndex(requests, operationResult);

                if (requestIndex == -1)
                {
                    // No request index — fan out to all requests.
                    var document = OperationResultSerializer.SerializeToDocument(
                        context.Memory,
                        operationResult,
                        _formatter);

                    for (var i = 0; i < requests.Length; i++)
                    {
                        if (TryGetResultPath(requests[i], variableIndex: 0, out var p, out var ap))
                        {
                            var ssr = ap.IsDefaultOrEmpty
                                ? new SourceSchemaResult(p, document)
                                : new SourceSchemaResult(p, document, additionalPaths: ap);

                            yield return new SourceSchemaBatchResult(i, ssr);
                        }
                    }

                    continue;
                }

                var request = requests[requestIndex];
                var variableIndex = ResolveVariableIndex(request, operationResult);

                if (variableIndex == -1)
                {
                    // No variable index — fan out to all variable sets of this request.
                    var document = OperationResultSerializer.SerializeToDocument(
                        context.Memory,
                        operationResult,
                        _formatter);

                    for (var vi = 0; vi < request.Variables.Length; vi++)
                    {
                        if (TryGetResultPath(request, vi, out var vp, out var vap))
                        {
                            var variableSetResult = vap.IsDefaultOrEmpty
                                ? new SourceSchemaResult(vp, document)
                                : new SourceSchemaResult(vp, document, additionalPaths: vap);

                            yield return new SourceSchemaBatchResult(
                                requestIndex,
                                variableSetResult);
                        }
                    }

                    continue;
                }

                if (!TryGetResultPath(request, variableIndex, out var path, out var additionalPaths))
                {
                    throw new InvalidOperationException(
                        $"Invalid variable index '{variableIndex}' for request {requestIndex}.");
                }

                var resultDocument = OperationResultSerializer.SerializeToDocument(
                    context.Memory,
                    operationResult,
                    _formatter);

                var sourceSchemaResult = additionalPaths.IsDefaultOrEmpty
                    ? new SourceSchemaResult(path, resultDocument)
                    : new SourceSchemaResult(path, resultDocument, additionalPaths: additionalPaths);

                yield return new SourceSchemaBatchResult(requestIndex, sourceSchemaResult);
            }
        }
        finally
        {
            await responseStream.DisposeAsync().ConfigureAwait(false);
            buffer?.Dispose();
        }
    }

    /// <inheritdoc />
    public async ValueTask<ISourceSchemaSubscription> StartSubscriptionAsync(
        OperationPlanContext context,
        SourceSchemaClientRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ObjectDisposedException.ThrowIf(_disposed, this);

        ChunkedArrayWriter? buffer = null;
        IOperationRequest operationRequest;

        try
        {
            operationRequest = BuildOperationRequest(context, request, _onError, ref buffer);
        }
        catch
        {
            buffer?.Dispose();
            throw;
        }

        CancellationTokenSource? subscriptionLifetime = new();
        IExecutionResult? result;

        try
        {
            var startRegistration = cancellationToken.UnsafeRegister(
                static state => Unsafe.As<CancellationTokenSource>(state)!.Cancel(),
                subscriptionLifetime);

            try
            {
                result = await _executor
                    .ExecuteAsync(operationRequest, subscriptionLifetime.Token)
                    .ConfigureAwait(false);
            }
            finally
            {
                await startRegistration.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch
        {
            subscriptionLifetime.Dispose();
            operationRequest.Dispose();
            buffer?.Dispose();
            throw;
        }

        try
        {
            // The start token was cancelled before the start returned.
            subscriptionLifetime.Token.ThrowIfCancellationRequested();

            context.TrackTransport(request.Node, s_uri, "application/json");

            if (result is IResponseStream stream)
            {
                var subscription = new InMemorySourceSchemaSubscription(
                    context,
                    stream,
                    buffer,
                    _formatter,
                    subscriptionLifetime);

                // The subscription owns the result, the buffer, and its lifetime from here on.
                result = null;
                buffer = null;
                subscriptionLifetime = null;
                return subscription;
            }

            if (result is OperationResult { Data: null, Errors.Count: > 0 } rejection)
            {
                throw new GraphQLException(GetRequestErrors(rejection));
            }

            throw ThrowHelper.SubscriptionRequiresResponseStream();
        }
        finally
        {
            try
            {
                if (result is not null)
                {
                    await result.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch
            {
                // Teardown failures do not replace the start failure.
            }
            finally
            {
                buffer?.Dispose();
                subscriptionLifetime?.Dispose();
            }
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _executor.Dispose();
            _disposed = true;
        }

        return ValueTask.CompletedTask;
    }

    private static IOperationRequest BuildOperationRequest(
        OperationPlanContext context,
        SourceSchemaClientRequest request,
        ErrorHandlingMode? onError,
        ref ChunkedArrayWriter? buffer)
    {
        IFeatureCollection? features = null;

        if (request.RequiresFileUpload
            && context.RequestContext.Features.Get<IFileLookup>() is { } fileLookup)
        {
            features = new FeatureCollection();
            features.Set(fileLookup);
        }

        // The operation executes in-process, so the source text is parsed here directly
        // instead of routing the request through a source-text document that would parse again.
        var document = new OperationDocument(
            Utf8GraphQLParser.Parse(
                request.OperationSourceText.Value.Span,
                ParserOptions.Trusted));

        if (request.Variables.Length == 0)
        {
            return CreateOperationRequest(document, onError, features: features);
        }

        if (request.Variables.Length == 1)
        {
            var sequence = request.Variables[0].Values.AsSequence();

            if (!request.RequiresFileUpload)
            {
                return CreateOperationRequest(
                    document,
                    onError,
                    variableValues: JsonDocument.Parse(sequence));
            }

            buffer ??= new ChunkedArrayWriter();
            var cleanedJson = StripFileMarkers(buffer, sequence);
            return CreateOperationRequest(
                document,
                onError,
                variableValues: JsonDocument.Parse(cleanedJson.AsSequence()),
                features: features);
        }

        buffer ??= new ChunkedArrayWriter();
        var startPosition = buffer.Position;
        var writer = new JsonWriter(buffer, s_jsonWriterOptions);

        writer.WriteStartArray();

        for (var i = 0; i < request.Variables.Length; i++)
        {
            request.Variables[i].Values.WriteTo(writer);
        }

        writer.WriteEndArray();

        var variables = JsonSegment.Create(buffer.GetSequence(startPosition, buffer.Position - startPosition));

        var variableSequence = request.RequiresFileUpload
            ? StripFileMarkers(buffer, variables.AsSequence()).AsSequence()
            : variables.AsSequence();

        return new VariableBatchRequest(
            document,
            documentId: null,
            documentHash: null,
            operationName: null,
            errorHandlingMode: onError,
            variableValues: new JsonDocumentOwner(JsonDocument.Parse(variableSequence)),
            extensions: null,
            contextData: null,
            features: features,
            services: null,
            flags: RequestFlags.AllowAll);
    }

    private static IError[] GetRequestErrors(OperationResult rejection)
    {
        var errors = new IError[rejection.Errors.Count];

        for (var i = 0; i < errors.Length; i++)
        {
            errors[i] = ErrorHelper.WithoutPathAndLocations(rejection.Errors[i]);
        }

        return errors;
    }

    private static OperationRequest CreateOperationRequest(
        IOperationDocument document,
        ErrorHandlingMode? onError,
        JsonDocument? variableValues = null,
        IFeatureCollection? features = null)
        => new(
            document,
            documentId: null,
            documentHash: null,
            operationName: null,
            errorHandlingMode: onError,
            variableValues: variableValues is null ? null : new JsonDocumentOwner(variableValues),
            extensions: null,
            contextData: null,
            features: features,
            services: null,
            flags: RequestFlags.AllowAll);

    /// <summary>
    /// Scans JSON for <c>$.file(key)</c> string markers and replaces them with just <c>key</c>.
    /// </summary>
    private static JsonSegment StripFileMarkers(
        ChunkedArrayWriter buffer,
        ReadOnlySequence<byte> json)
    {
        var reader = new Utf8JsonReader(json, isFinalBlock: true, default);
        var startPosition = buffer.Position;
        var writer = new JsonWriter(buffer, s_jsonWriterOptions);

        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    writer.WriteStartObject();
                    break;

                case JsonTokenType.EndObject:
                    writer.WriteEndObject();
                    break;

                case JsonTokenType.StartArray:
                    writer.WriteStartArray();
                    break;

                case JsonTokenType.EndArray:
                    writer.WriteEndArray();
                    break;

                case JsonTokenType.PropertyName:
                    writer.WritePropertyName(GetValueBytes(ref reader));
                    break;

                case JsonTokenType.String:
                    var span = GetValueBytes(ref reader);
                    if (span.Length > s_fileMarkerPrefix.Length + 1
                        && span.StartsWith(s_fileMarkerPrefix)
                        && span[^1] == (byte)')')
                    {
                        // $.file(key) → key
                        span = span.Slice(s_fileMarkerPrefix.Length, span.Length - s_fileMarkerPrefix.Length - 1);
                        writer.WriteStringValue(span, skipEscaping: true);
                    }
                    else
                    {
                        writer.WriteStringValue(span, skipEscaping: true);
                    }
                    break;

                case JsonTokenType.Number:
                    writer.WriteNumberValue(GetValueBytes(ref reader));
                    break;

                case JsonTokenType.True:
                    writer.WriteBooleanValue(true);
                    break;

                case JsonTokenType.False:
                    writer.WriteBooleanValue(false);
                    break;

                case JsonTokenType.Null:
                    writer.WriteNullValue();
                    break;
            }
        }

        return JsonSegment.Create(buffer.GetSequence(startPosition, buffer.Position - startPosition));
    }

    // a token that spans memory segments is copied into one span
    private static ReadOnlySpan<byte> GetValueBytes(ref Utf8JsonReader reader)
        => reader.HasValueSequence ? reader.ValueSequence.ToArray() : reader.ValueSpan;

    private static int ResolveRequestIndex(
        ImmutableArray<SourceSchemaClientRequest> requests,
        OperationResult result)
        => requests.Length == 1 ? 0 : result.RequestIndex ?? -1;

    private static int ResolveVariableIndex(
        SourceSchemaClientRequest request,
        OperationResult result)
        => request.Variables.Length <= 1 ? 0 : result.VariableIndex ?? -1;

    private static bool TryGetResultPath(
        SourceSchemaClientRequest request,
        int variableIndex,
        out CompactPath path,
        out CompactPathSegment additionalPaths)
    {
        if (request.Variables.Length == 0)
        {
            path = CompactPath.Root;
            additionalPaths = default;
            return true;
        }

        if ((uint)variableIndex >= (uint)request.Variables.Length)
        {
            path = CompactPath.Root;
            additionalPaths = default;
            return false;
        }

        var variable = request.Variables[variableIndex];
        path = variable.Path;
        additionalPaths = variable.AdditionalPaths;
        return true;
    }
}
