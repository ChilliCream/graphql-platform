// ReSharper disable RedundantSuppressNullableWarningExpression

using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using HotChocolate.AspNetCore.Utilities;
using HotChocolate.Language;
using Microsoft.AspNetCore.Http;
using static HotChocolate.AspNetCore.Utilities.ThrowHelper;
using static HotChocolate.Language.Utf8GraphQLRequestParser;

namespace HotChocolate.AspNetCore.Parsers;

internal sealed class DefaultHttpRequestParser : IHttpRequestParser
{
    internal const int MinRequestSize = 256;
    internal const string DocumentIdKey = "documentId";
    internal const string IdKey = "id";
    private const string OperationNameKey = "operationName";
    private const string OnErrorKey = "onError";
    internal const string QueryKey = "query";
    private const string VariablesKey = "variables";
    internal const string ExtensionsKey = "extensions";

    private static readonly Encoding s_utf8 = Encoding.UTF8;
    private readonly IDocumentCache _documentCache;
    private readonly IDocumentHashProvider _documentHashProvider;
    private readonly DocumentHashCache? _documentHashCache;
    private readonly ParserOptions _parserOptions;
    private readonly int _maxRequestSize;

    public DefaultHttpRequestParser(
        IDocumentCache documentCache,
        IDocumentHashProvider documentHashProvider,
        int maxRequestSize,
        ParserOptions parserOptions)
    {
        ArgumentNullException.ThrowIfNull(documentCache);
        ArgumentNullException.ThrowIfNull(documentHashProvider);
        ArgumentNullException.ThrowIfNull(parserOptions);

        _documentCache = documentCache;
        _documentHashProvider = documentHashProvider;
        _documentHashCache = DocumentHashCache.TryCreate(documentHashProvider);
        _maxRequestSize = maxRequestSize < MinRequestSize ? MinRequestSize : maxRequestSize;
        _parserOptions = parserOptions;
    }

    public async ValueTask<GraphQLRequest[]> ParseRequestAsync(
        PipeReader requestBody,
        bool skipDocumentBody,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await ReadFullBodyAsync(requestBody, cancellationToken)
                .ConfigureAwait(false);

            // After the loop, the final ReadAsync has not yet been advanced. The pipe
            // contract requires every successful ReadAsync to be followed by an AdvanceTo,
            // otherwise the next ReadAsync (e.g. Kestrel draining the request body)
            // throws "Reading is already in progress".
            try
            {
                if (result.IsCanceled)
                {
                    throw new OperationCanceledException();
                }

                var requestParser = new Utf8GraphQLRequestParser(
                    _parserOptions,
                    _documentCache,
                    _documentHashProvider,
                    skipDocumentBody,
                    _documentHashCache);

                return requestParser.Parse(result.Buffer);
            }
            finally
            {
                requestBody.AdvanceTo(result.Buffer.End);
            }
        }
        catch (GraphQLRequestException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SyntaxException ex)
        {
            throw DefaultHttpRequestParser_SyntaxError(ex);
        }
        catch (Exception ex)
        {
            throw DefaultHttpRequestParser_UnexpectedError(ex);
        }
    }

    public async ValueTask<GraphQLRequest> ParsePersistedOperationRequestAsync(
        string documentId,
        string? operationName,
        PipeReader requestBody,
        bool skipDocumentBody,
        CancellationToken cancellationToken)
    {
        if (!OperationDocumentId.TryParse(documentId, out var parsedDocumentId))
        {
            throw new InvalidGraphQLRequestException(
                "The GraphQL document ID contains invalid characters.");
        }

        try
        {
            var result = await ReadFullBodyAsync(requestBody, cancellationToken)
                .ConfigureAwait(false);

            // After the loop, the final ReadAsync has not yet been advanced. The pipe
            // contract requires every successful ReadAsync to be followed by an AdvanceTo,
            // otherwise the next ReadAsync (e.g. Kestrel draining the request body)
            // throws "Reading is already in progress".
            try
            {
                if (result.IsCanceled)
                {
                    throw new OperationCanceledException();
                }

                var requestParser = new Utf8GraphQLRequestParser(
                    _parserOptions,
                    _documentCache,
                    _documentHashProvider,
                    skipDocumentBody);

                return requestParser.ParsePersistedOperation(parsedDocumentId, operationName, result.Buffer);
            }
            finally
            {
                requestBody.AdvanceTo(result.Buffer.End);
            }
        }
        catch (GraphQLRequestException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SyntaxException ex)
        {
            throw DefaultHttpRequestParser_SyntaxError(ex);
        }
        catch (Exception ex)
        {
            throw DefaultHttpRequestParser_UnexpectedError(ex);
        }
    }

    private async ValueTask<ReadResult> ReadFullBodyAsync(
        PipeReader requestBody,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            ReadResult result;

            try
            {
                result = await requestBody.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (BadHttpRequestException exception)
                when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                throw RequestBodyTooLarge();
            }

            if (result.Buffer.Length > _maxRequestSize)
            {
                requestBody.AdvanceTo(result.Buffer.End);
                throw DefaultHttpRequestParser_MaxRequestSizeExceeded();
            }

            if (result.IsCompleted || result.IsCanceled)
            {
                return result;
            }

            // We tell the pipe that we've examined everything but consumed nothing yet.
            requestBody.AdvanceTo(result.Buffer.Start, result.Buffer.End);
        }
    }

    public GraphQLRequest ParseRequestFromParams(IQueryCollection parameters, bool skipDocumentBody = false)
    {
        // next, we deserialize the GET request with the query request builder ...
        var hasDocumentBody = false;
        string? query = null;

        if (skipDocumentBody)
        {
            if (!string.IsNullOrWhiteSpace((string?)parameters[QueryKey]))
            {
                hasDocumentBody = true;
            }
        }
        else
        {
            query = parameters[QueryKey];
        }

        string? documentId = parameters[IdKey];

        if (string.IsNullOrWhiteSpace(documentId))
        {
            documentId = parameters[DocumentIdKey];
        }

        string? operationName = parameters[OperationNameKey];
        string? onError = parameters[OnErrorKey];
        JsonDocument? extensions = null;
        JsonDocument? variableSet = null;

        try
        {
            // if we have no query or document ID, we cannot execute anything.
            if (string.IsNullOrWhiteSpace(query) && string.IsNullOrWhiteSpace(documentId))
            {
                // so, if we do not find a top-level query or top-level id, we will try to parse
                // the extensions and look in the extensions for Apollo's active persisted
                // query extensions.
                if ((string?)parameters[ExtensionsKey] is { Length: > 0 } se)
                {
                    try
                    {
                        extensions = JsonDocument.Parse(se);
                    }
                    catch (JsonException ex)
                    {
                        throw DefaultHttpRequestParser_UnexpectedError(ex);
                    }
                }

                // we will use the request parser utils to extract the hash from the extensions.
                if (!TryExtractHash(extensions, _documentHashProvider, out var hash))
                {
                    if (hasDocumentBody)
                    {
                        // The request had a query parameter, but we skipped it because we are
                        // in strict trusted documents mode. Let it through so the execution
                        // pipeline can reject it with HC0067.
                        hash = null;
                    }
                    else
                    {
                        // if we cannot find any query hash in the extensions, or if the
                        // extensions are null, we are unable to execute and will throw a
                        // request error.
                        throw DefaultHttpRequestParser_QueryAndIdMissing();
                    }
                }

                // if we however found a query hash, we will use it as a document ID and move on
                // to execute the query.
                documentId = hash;
            }

            if (!string.IsNullOrWhiteSpace(documentId))
            {
                EnsureValidDocumentId(documentId);
            }

            try
            {
                OperationDocumentHash? documentHash = null;
                DocumentNode? document = null;

                if (query?.Length > 0)
                {
                    var result = ParseQueryString(query);
                    documentHash = result.DocumentHash;
                    document = result.Document;
                }

                if ((string?)parameters[VariablesKey] is { Length: > 0 } sv)
                {
                    variableSet = JsonDocument.Parse(sv);
                }

                if (extensions is null
                    && (string?)parameters[ExtensionsKey] is { Length: > 0 } se)
                {
                    extensions = JsonDocument.Parse(se);
                }

                var errorHandlingMode = ParseErrorHandlingMode(onError);

                return new GraphQLRequest(
                    document,
                    documentId,
                    documentHash,
                    operationName,
                    errorHandlingMode,
                    variableSet,
                    extensions,
                    hasDocumentBody);
            }
            catch (SyntaxException ex)
            {
                throw DefaultHttpRequestParser_SyntaxError(ex);
            }
            catch (Exception ex)
            {
                throw DefaultHttpRequestParser_UnexpectedError(ex);
            }
        }
        catch
        {
            variableSet?.Dispose();
            extensions?.Dispose();
            throw;
        }
    }

    public GraphQLRequest ParsePersistedOperationRequestFromParams(
        string operationId,
        string? operationName,
        IQueryCollection parameters)
    {
        operationName ??= parameters[OperationNameKey];
        EnsureValidDocumentId(operationId);

        JsonDocument? variableSet = null;
        JsonDocument? extensions = null;

        try
        {
            try
            {
                if ((string?)parameters[VariablesKey] is { Length: > 0 } sv)
                {
                    variableSet = JsonDocument.Parse(sv);
                }

                if (extensions is null
                    && (string?)parameters[ExtensionsKey] is { Length: > 0 } se)
                {
                    extensions = JsonDocument.Parse(se);
                }

                string? onError = parameters[OnErrorKey];

                ErrorHandlingMode? errorHandlingMode = null;
                if (!string.IsNullOrEmpty(onError))
                {
                    errorHandlingMode = ParseErrorHandlingMode(onError);
                }

                return new GraphQLRequest(
                    null,
                    operationId,
                    null,
                    operationName,
                    errorHandlingMode,
                    variableSet,
                    extensions);
            }
            catch (SyntaxException ex)
            {
                throw DefaultHttpRequestParser_SyntaxError(ex);
            }
            catch (Exception ex)
            {
                throw DefaultHttpRequestParser_UnexpectedError(ex);
            }
        }
        catch
        {
            variableSet?.Dispose();
            extensions?.Dispose();
            throw;
        }
    }

    private (OperationDocumentHash DocumentHash, DocumentNode Document) ParseQueryString(string sourceText)
    {
        var length = checked(sourceText.Length * 4);
        byte[]? source = null;

        var sourceSpan = length <= GraphQLCharacters.StackallocThreshold
            ? stackalloc byte[length]
            : source = ArrayPool<byte>.Shared.Rent(length);

        var written = Encoding.UTF8.GetBytes(sourceText, sourceSpan);
        sourceSpan = sourceSpan[..written];

        var document = Utf8GraphQLParser.Parse(sourceSpan, _parserOptions);
        var documentHash = _documentHashProvider.ComputeHash(sourceSpan);

        if (source != null)
        {
            sourceSpan.Clear();
            ArrayPool<byte>.Shared.Return(source);
        }

        return (documentHash, document);
    }

    private static ErrorHandlingMode? ParseErrorHandlingMode(string? onError)
    {
        if (string.IsNullOrEmpty(onError))
        {
            return null;
        }

        if (onError.Equals("PROPAGATE", StringComparison.OrdinalIgnoreCase))
        {
            return ErrorHandlingMode.Propagate;
        }

        if (onError.Equals("NULL", StringComparison.OrdinalIgnoreCase))
        {
            return ErrorHandlingMode.Null;
        }

        throw new InvalidGraphQLRequestException(
            $"Unknown 'onError' value '{onError}'. Allowed values are 'PROPAGATE' or 'NULL'.");
    }

    public GraphQLRequest[] ParseRequest(string sourceText, bool skipDocumentBody = false)
    {
        byte[]? rented = null;
        var maxLength = s_utf8.GetMaxByteCount(sourceText.Length);
        var span = maxLength < 256 ? stackalloc byte[256] : rented = ArrayPool<byte>.Shared.Rent(maxLength);

        try
        {
            var written = s_utf8.GetBytes(sourceText, span);
            span = span[..written];

            var requestParser = new Utf8GraphQLRequestParser(
                _parserOptions,
                _documentCache,
                _documentHashProvider,
                skipDocumentBody);
            return requestParser.Parse(span);
        }
        catch (SyntaxException ex)
        {
            throw DefaultHttpRequestParser_SyntaxError(ex);
        }
        catch (InvalidGraphQLRequestException ex)
        {
            throw ErrorHelper.InvalidRequest(ex);
        }
        finally
        {
            if (rented is not null)
            {
                span.Clear();
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    private static void EnsureValidDocumentId(string documentId)
    {
        if (!OperationDocumentId.IsValidId(documentId))
        {
            throw ErrorHelper.InvalidOperationIdFormat();
        }
    }
}
