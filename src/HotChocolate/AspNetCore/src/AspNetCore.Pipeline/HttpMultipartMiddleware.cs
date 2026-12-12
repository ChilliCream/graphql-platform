using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using HotChocolate.AspNetCore.Instrumentation;
using HotChocolate.AspNetCore.Parsers;
using HotChocolate.Buffers;
using HotChocolate.Language;
using HotChocolate.AspNetCore.Utilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using static System.Net.HttpStatusCode;
using static HotChocolate.AspNetCore.Utilities.ErrorHelper;
using HttpRequestDelegate = Microsoft.AspNetCore.Http.RequestDelegate;
using ThrowHelper = HotChocolate.AspNetCore.Utilities.ThrowHelper;

namespace HotChocolate.AspNetCore;

public sealed class HttpMultipartMiddleware : HttpPostMiddlewareBase
{
    private const string Operations = "operations";
    private const string Map = "map";
    private static readonly JsonReaderOptions s_variablesReaderOptions =
        new()
        {
            CommentHandling = JsonCommentHandling.Skip
        };
    private static readonly JsonWriterOptions s_variableWriterOptions =
        new()
        {
            Indented = false,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
    private readonly FormOptions _formOptions;
    private readonly OperationResult _multipartRequestError = MultiPartRequestPreflightRequired();

    public HttpMultipartMiddleware(
        HttpRequestDelegate next,
        HttpRequestExecutorProxy executor,
        GraphQLServerOptions baseOptions,
        IOptions<FormOptions> formOptions)
        : base(next, executor, baseOptions)
    {
        ArgumentNullException.ThrowIfNull(formOptions);
        _formOptions = formOptions.Value;
    }

    public override async Task InvokeAsync(HttpContext context)
    {
        if (HttpMethods.IsPost(context.Request.Method)
            && context.ParseContentType() == RequestContentType.Form)
        {
            var session = await Executor
                .GetOrCreateSessionAsync(context.RequestAborted)
                .ConfigureAwait(false);
            var options = GetOptions(context);

            if (!options.EnableMultipartRequests)
            {
                await NextAsync(context).ConfigureAwait(false);
                return;
            }

            if (!context.Request.Headers.ContainsKey(HttpHeaderKeys.Preflight)
                && options.EnforceMultipartRequestsPreflightHeader)
            {
                // The preflight check is a cross-site request guard and runs before content
                // negotiation, so the status stays 400. The client's media types still travel
                // with it so the formatter can tell whether the error body would be readable.
                var headerResult = HeaderUtilities.GetAcceptHeader(context.Request);
                await session
                    .WriteResultAsync(
                        context,
                        _multipartRequestError,
                        headerResult.AcceptMediaTypes,
                        BadRequest)
                    .ConfigureAwait(false);
                return;
            }

            using (session.DiagnosticEvents.ExecuteHttpRequest(context, HttpRequestKind.HttpMultiPart))
            {
                await HandleRequestAsync(context, session, context.RequestAborted)
                    .ConfigureAwait(false);
            }
        }
        else
        {
            // if the request is not a post multipart request or multipart requests are not enabled
            // we will just invoke the next middleware and do nothing:
            await NextAsync(context).ConfigureAwait(false);
        }
    }

    protected override async ValueTask<GraphQLRequest[]> ParseRequestsFromBodyAsync(
        HttpContext context,
        ExecutorSession session)
    {
        IFormCollection form;

        try
        {
            form = await MultipartFormReader
                .ReadAsync(
                    context.Request,
                    _formOptions,
                    session.MaxRequestSize,
                    context.RequestAborted)
                .ConfigureAwait(false);
        }
        catch (GraphQLRequestException)
        {
            throw;
        }
        catch (BadHttpRequestException exception)
            when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            throw ThrowHelper.RequestBodyTooLarge();
        }
        catch (Exception exception)
        {
            throw ThrowHelper.HttpMultipartMiddleware_Invalid_Form(exception);
        }

        var options = GetOptions(context);

        // Parse the string values of interest from the IFormCollection
        var multipartRequest = ParseMultipartRequest(form);
        var fileMap = multipartRequest.FileMap;
        var requests = session.ParseRequest(multipartRequest.Operations);

        foreach (var request in requests)
        {
            context.Response.RegisterForDispose(request);
        }

        if (requests.Length > 1
            && fileMap.HasUnindexedPaths
            && options.Batching.HasFlag(AllowedBatching.RequestBatching))
        {
            throw ThrowHelper.HttpMultipartMiddleware_MissingOperationIndex();
        }

        // we add the file lookup as a feature on the HttpContext and can grab it from
        // there and put it on the GraphQL request.
        context.Features.Set(multipartRequest.Files);

        for (var i = 0; i < requests.Length; i++)
        {
            var current = requests[i];
            FileMapTrieNode? operationRoot;

            if (fileMap.HasIndexedPaths)
            {
                var operationIndex = i.ToString(CultureInfo.InvariantCulture);

                if (!fileMap.Root.TryGetNode(operationIndex, out operationRoot))
                {
                    continue;
                }
            }
            else if (requests.Length == 1)
            {
                operationRoot = fileMap.Root;
            }
            else
            {
                continue;
            }

            if (current.Variables is null)
            {
                // the request is invalid as we have files for this request but no variables.
                throw new InvalidOperationException();
            }

            var json = JsonMarshal.GetRawUtf8Value(current.Variables.RootElement);
            var expectedBufferSize = json.Length + (json.Length / 5);
            var bufferWriter = new PooledArrayWriter(expectedBufferSize);
            var variablesReader = new Utf8JsonReader(json, s_variablesReaderOptions);
            var variablesWriter = new Utf8JsonWriter(bufferWriter, s_variableWriterOptions);
            await using var variablesWriterDisposal = variablesWriter.ConfigureAwait(false);

            try
            {
                RewriteVariables(
                    ref variablesReader,
                    variablesWriter,
                    operationRoot,
                    options.EnforceNullVariableValuesForMultipartFileUpload);
                await variablesWriter.FlushAsync().ConfigureAwait(false);

                current = current with
                {
                    Variables = JsonDocument.Parse(bufferWriter.WrittenMemory),
                    VariablesMemoryOwner = bufferWriter
                };
                context.Response.RegisterForDispose(current);

                requests[i] = current;
            }
            catch
            {
                variablesWriter.Reset();
                bufferWriter.Dispose();

                foreach (var request in requests)
                {
                    request.Dispose();
                }

                throw;
            }
        }

        return requests;
    }

    private static HttpMultipartRequest ParseMultipartRequest(IFormCollection form)
    {
        string? operations = null;
        Dictionary<string, string[]>? map = null;

        foreach (var field in form)
        {
            if (field.Key == Operations)
            {
                if (!field.Value.TryPeek(out operations) || string.IsNullOrEmpty(operations))
                {
                    throw ThrowHelper.HttpMultipartMiddleware_No_Operations_Specified();
                }
            }
            else if (field.Key == Map)
            {
                if (string.IsNullOrEmpty(operations))
                {
                    throw ThrowHelper.HttpMultipartMiddleware_Fields_Misordered();
                }

                field.Value.TryPeek(out var mapString);

                try
                {
                    map = JsonSerializer.Deserialize(mapString!, FormsMapJsonContext.Default.Map);
                }
                catch
                {
                    throw ThrowHelper.HttpMultipartMiddleware_InvalidMapJson();
                }
            }
        }

        if (operations is null)
        {
            throw ThrowHelper.HttpMultipartMiddleware_No_Operations_Specified();
        }

        if (map is null)
        {
            throw ThrowHelper.HttpMultipartMiddleware_MapNotSpecified();
        }

        // Validate file mappings and bring them in an easy-to-use format
        var files = FormFileLookup.Create(map, form.Files);
        var fileMap = FileMapTrie.Parse(map);

        return new HttpMultipartRequest(operations, files, fileMap);
    }

    private void RewriteVariables(
        ref Utf8JsonReader originalVariables,
        Utf8JsonWriter variables,
        FileMapTrieNode fileMapRoot,
        bool enforceNullValues)
    {
        if (!originalVariables.Read())
        {
            throw new JsonException("The variables JSON payload is empty.");
        }

        RewriteJsonValue(ref originalVariables, variables, fileMapRoot, enforceNullValues);
    }

    private static void RewriteJsonValue(
        ref Utf8JsonReader reader,
        Utf8JsonWriter writer,
        FileMapTrieNode currentNode,
        bool enforceNullValues)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.StartObject:
                writer.WriteStartObject();
                while (reader.Read() && reader.TokenType is not JsonTokenType.EndObject)
                {
                    // Read property name, we allocate here the string as we have a string as key in our trie.
                    var propertyName = reader.GetString()!;
                    writer.WritePropertyName(propertyName);

                    // Try to navigate to the child node in the trie
                    var hasChildNode = currentNode.TryGetNode(propertyName, out var childNode);

                    // Read the property value
                    reader.Read();

                    // If we have a file key, replace it
                    if (hasChildNode && childNode!.FileKey is not null)
                    {
                        if (reader.TokenType is not JsonTokenType.Null)
                        {
                            if (enforceNullValues)
                            {
                                throw ThrowHelper.HttpMultipartMiddleware_FileVariableValueNotNull(
                                    childNode.FileKey);
                            }

                            // lenient: discard the structured placeholder the client sent
                            if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                            {
                                reader.Skip();
                            }
                        }

                        writer.WriteStringValue(childNode.FileKey);
                    }
                    else if (hasChildNode)
                    {
                        // Recurse with the child node
                        RewriteJsonValue(ref reader, writer, childNode!, enforceNullValues);
                    }
                    else
                    {
                        // No mapping for this path, copy value as-is
                        CopyCurrentValue(ref reader, writer);
                    }
                }
                writer.WriteEndObject();
                break;

            case JsonTokenType.StartArray:
                writer.WriteStartArray();
                var index = 0;
                while (reader.Read() && reader.TokenType is not JsonTokenType.EndArray)
                {
                    // Try to navigate to the child node by array index
                    var indexKey = index.ToString();
                    var hasChildNode = currentNode.TryGetNode(indexKey, out var childNode);

                    // If we have a file key, replace it
                    if (hasChildNode && childNode!.FileKey is not null)
                    {
                        if (reader.TokenType is not JsonTokenType.Null)
                        {
                            if (enforceNullValues)
                            {
                                throw ThrowHelper.HttpMultipartMiddleware_FileVariableValueNotNull(
                                    childNode.FileKey);
                            }

                            // lenient: discard the structured placeholder the client sent
                            if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                            {
                                reader.Skip();
                            }
                        }

                        writer.WriteStringValue(childNode.FileKey);
                    }
                    else if (hasChildNode)
                    {
                        // Recurse with the child node
                        RewriteJsonValue(ref reader, writer, childNode!, enforceNullValues);
                    }
                    else
                    {
                        // No mapping for this path, copy value as-is
                        CopyCurrentValue(ref reader, writer);
                    }

                    index++;
                }
                writer.WriteEndArray();
                break;

            default:
                // For all other token types (strings, numbers, booleans, null), copy as-is
                CopyCurrentValue(ref reader, writer);
                break;
        }
    }

    private static void CopyCurrentValue(ref Utf8JsonReader reader, Utf8JsonWriter writer)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.StartObject:
                writer.WriteStartObject();
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    if (reader.TokenType == JsonTokenType.PropertyName)
                    {
                        writer.WritePropertyName(reader.GetString()!);
                        reader.Read();
                        CopyCurrentValue(ref reader, writer);
                    }
                }
                writer.WriteEndObject();
                break;

            case JsonTokenType.StartArray:
                writer.WriteStartArray();
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                {
                    CopyCurrentValue(ref reader, writer);
                }
                writer.WriteEndArray();
                break;

            case JsonTokenType.String:
                if (reader.ValueIsEscaped)
                {
                    byte[]? rented = null;
                    var length = reader.ValueSpan.Length;
                    var buffer = length < 256 ? stackalloc byte[256] : rented = ArrayPool<byte>.Shared.Rent(length);
                    var written = 0;

                    try
                    {
                        written = reader.CopyString(buffer);
                        writer.WriteStringValue(buffer[..written]);
                    }
                    finally
                    {
                        // The decoded value may carry secrets, so wipe what we wrote before the buffer is reused.
                        buffer[..written].Clear();

                        if (rented is not null)
                        {
                            ArrayPool<byte>.Shared.Return(rented);
                        }
                    }
                }
                else
                {
                    writer.WriteStringValue(reader.ValueSpan);
                }
                break;

            case JsonTokenType.Number:
                writer.WriteRawValue(reader.ValueSpan);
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
}

[JsonSerializable(typeof(Dictionary<string, string[]>), TypeInfoPropertyName = "Map")]
internal partial class FormsMapJsonContext : JsonSerializerContext;
