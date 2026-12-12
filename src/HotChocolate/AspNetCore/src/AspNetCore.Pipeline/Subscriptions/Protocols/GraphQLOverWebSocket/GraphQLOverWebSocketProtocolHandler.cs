using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text.Json;
using HotChocolate.AspNetCore.Formatters;
using HotChocolate.AspNetCore.Instrumentation;
using HotChocolate.Buffers;
using HotChocolate.Language;
using HotChocolate.AspNetCore.Utilities;
using HotChocolate.Text.Json;
using static HotChocolate.AspNetCore.Subscriptions.Protocols.GraphQLOverWebSocket.MessageProperties;
using static HotChocolate.AspNetCore.Subscriptions.Protocols.MessageUtilities;
using static HotChocolate.Language.Utf8GraphQLRequestParser;
using static HotChocolate.Transport.Sockets.WellKnownProtocols;

namespace HotChocolate.AspNetCore.Subscriptions.Protocols.GraphQLOverWebSocket;

internal sealed class GraphQLOverWebSocketProtocolHandler(
    ISocketSessionInterceptor interceptor,
    IWebSocketPayloadFormatter formatter,
    IDocumentCache documentCache,
    IDocumentHashProvider documentHashProvider,
    ParserOptions parserOptions,
    IServerDiagnosticEvents diagnosticEvents)
    : IGraphQLOverWebSocketProtocolHandler
{
    public string Name => GraphQL_Transport_WS;

    public async ValueTask OnReceiveAsync(
        ISocketSession session,
        ReadOnlySequence<byte> message,
        CancellationToken cancellationToken)
    {
        try
        {
            await OnReceiveInternalAsync(session, message, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await session.Connection
                .CloseUnexpectedErrorAsync(cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async ValueTask OnReceiveInternalAsync(
        ISocketSession session,
        ReadOnlySequence<byte> message,
        CancellationToken cancellationToken)
    {
        var connection = session.Connection;

        var connected = connection.IsConnected;

        JsonDocument parsedDocument;

        try
        {
            parsedDocument = JsonDocument.Parse(message);
        }
        catch (JsonException)
        {
            await connection.CloseInvalidMessageAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        using var document = parsedDocument;
        var root = document.RootElement;
        JsonElement idProp;

        if (root.ValueKind is not JsonValueKind.Object)
        {
            await connection
                .CloseMessageMustBeJsonObjectAsync(cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (!root.TryGetProperty(Utf8MessageProperties.Type, out var type)
            || type.ValueKind is not JsonValueKind.String)
        {
            await connection
                .CloseMessageTypeIsMandatoryAsync(cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (type.ValueEquals(Utf8Messages.Ping))
        {
            var operationMessageObj =
                TryGetPayload(root, out var payload)
                    ? new PingMessage(payload)
                    : PingMessage.Default;

            var responsePayload =
                await interceptor
                    .OnPingAsync(session, operationMessageObj, cancellationToken)
                    .ConfigureAwait(false);

            await SendPongMessageAsync(session, responsePayload, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (type.ValueEquals(Utf8Messages.Pong))
        {
            var operationMessageObj =
                TryGetPayload(root, out var payload)
                    ? new PongMessage(payload)
                    : PongMessage.Default;

            await interceptor
                .OnPongAsync(session, operationMessageObj, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (type.ValueEquals(Utf8Messages.ConnectionInitialize))
        {
            if (connected)
            {
                await connection
                    .CloseToManyInitializationsAsync(cancellationToken)
                    .ConfigureAwait(false);
                return;
            }

            // signal that the client sent the connection init in time, even if accepting the
            // connection (for example authentication) still needs to run.
            ((WebSocketConnection)connection).ConnectionInitReceived = true;

            var operationMessageObj =
                TryGetPayload(root, out var payload)
                    ? new ConnectionInitMessage(payload)
                    : ConnectionInitMessage.Default;

            var connectionStatus =
                await interceptor
                    .OnConnectAsync(session, operationMessageObj, cancellationToken)
                    .ConfigureAwait(false);

            if (connectionStatus.Accepted)
            {
                ((WebSocketConnection)connection).IsConnected = true;
                diagnosticEvents.WebSocketConnectionInitialized(session, operationMessageObj);
                await SendConnectionAcceptMessage(
                        session,
                        connectionStatus.Extensions,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            else if (connectionStatus.IsUnauthorized)
            {
                await connection
                    .CloseUnauthorizedAsync(connectionStatus.Message, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await connection
                    .CloseConnectionRefusedAsync(connectionStatus.Message, cancellationToken)
                    .ConfigureAwait(false);
            }

            return;
        }

        // if we have not received a connection init and connection was successfully accepted
        // then we will close the connection with an unauthorized error.
        if (!connected)
        {
            await connection.CloseUnauthorizedAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        if (type.ValueEquals(Utf8Messages.Subscribe))
        {
            // the parsed requests own pooled JSON buffers (variables and extensions). Ownership
            // transfers to the operation session only when Enqueue/EnqueueBatch succeeds. On every
            // rejection or error path we keep this reference non-null so the finally disposes them.
            GraphQLRequest[]? requests = null;

            try
            {
                if (!TryParseSubscribeMessage(root, out var subscribeId, out requests))
                {
                    await connection
                        .CloseInvalidSubscribeMessageAsync(cancellationToken)
                        .ConfigureAwait(false);
                    return;
                }

                foreach (var request in requests)
                {
                    if (request.Variables?.RootElement.ValueKind is JsonValueKind.Array)
                    {
                        throw new GraphQLRequestException(
                            ErrorHelper.VariableBatchingNotSupportedForWebSocket());
                    }
                }

                bool success;

                if (requests.Length == 1)
                {
                    success = session.Operations.Enqueue(subscribeId, requests[0]);
                }
                else
                {
                    var options = session.Connection.Features.Get<GraphQLServerOptions>();

                    if (options?.Batching.HasFlag(AllowedBatching.RequestBatching) == false)
                    {
                        throw new GraphQLRequestException(ErrorHelper.InvalidRequest());
                    }

                    if (options?.MaxBatchSize > 0 && requests.Length > options.MaxBatchSize)
                    {
                        throw new GraphQLRequestException(ErrorHelper.BatchSizeExceeded(options.MaxBatchSize));
                    }

                    success = session.Operations.EnqueueBatch(subscribeId, requests);
                }

                if (success)
                {
                    // the operation session now owns the requests and disposes them.
                    requests = null;
                }
                else
                {
                    await connection
                        .CloseSubscriptionIdNotUniqueAsync(cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            catch (GraphQLRequestException ex)
            {
                if (!root.TryGetProperty(Id, out idProp)
                    || idProp.ValueKind is not JsonValueKind.String
                    || string.IsNullOrEmpty(idProp.GetString()))
                {
                    await connection
                        .CloseInvalidSubscribeMessageAsync(cancellationToken)
                        .ConfigureAwait(false);
                    return;
                }

                await SendErrorMessageAsync(
                        session,
                        idProp.GetString()!,
                        ex.Errors,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (SyntaxException ex)
            {
                if (!root.TryGetProperty(Id, out idProp)
                    || idProp.ValueKind is not JsonValueKind.String
                    || string.IsNullOrEmpty(idProp.GetString()))
                {
                    await connection
                        .CloseInvalidSubscribeMessageAsync(cancellationToken)
                        .ConfigureAwait(false);
                    return;
                }

                var syntaxError = new Error { Message = ex.Message, Locations = [new Location(ex.Line, ex.Column)] };

                await SendErrorMessageAsync(
                        session,
                        idProp.GetString()!,
                        [syntaxError],
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                if (requests is not null)
                {
                    foreach (var request in requests)
                    {
                        request.Dispose();
                    }
                }
            }

            // the operation was excepted and we are done.
            return;
        }

        if (type.ValueEquals(Utf8Messages.Complete)
            && root.TryGetProperty(Id, out idProp)
            && idProp.ValueKind is JsonValueKind.String
            && idProp.GetString() is { Length: > 0 } id)
        {
            session.Operations.Complete(id);
            return;
        }

        await connection.CloseInvalidMessageTypeAsync(cancellationToken).ConfigureAwait(false);
    }

    public ValueTask SendKeepAliveMessageAsync(
        ISocketSession session,
        CancellationToken cancellationToken)
        => SendPingMessageAsync(session, null, cancellationToken);

    public async ValueTask SendResultMessageAsync(
        ISocketSession session,
        string operationSessionId,
        OperationResult result,
        CancellationToken cancellationToken)
    {
        using var arrayWriter = new PooledArrayWriter();
        var jsonWriter = new JsonWriter(arrayWriter, WriterOptions);
        jsonWriter.WriteStartObject();
        jsonWriter.WritePropertyName(Id);
        jsonWriter.WriteStringValue(operationSessionId);
        jsonWriter.WritePropertyName(MessageProperties.Type);
        jsonWriter.WriteStringValue(Utf8Messages.Next);
        jsonWriter.WritePropertyName(Payload);
        formatter.Format(result, jsonWriter);
        jsonWriter.WriteEndObject();
        await session.Connection
            .SendAsync(arrayWriter.WrittenMemory, cancellationToken)
            .ConfigureAwait(false);
    }

    public async ValueTask SendErrorMessageAsync(
        ISocketSession session,
        string operationSessionId,
        IReadOnlyList<IError> errors,
        CancellationToken cancellationToken)
    {
        using var arrayWriter = new PooledArrayWriter();
        var jsonWriter = new JsonWriter(arrayWriter, WriterOptions);
        jsonWriter.WriteStartObject();
        jsonWriter.WritePropertyName(Id);
        jsonWriter.WriteStringValue(operationSessionId);
        jsonWriter.WritePropertyName(MessageProperties.Type);
        jsonWriter.WriteStringValue(Utf8Messages.Error);
        jsonWriter.WritePropertyName(Payload);
        formatter.Format(errors, jsonWriter);
        jsonWriter.WriteEndObject();
        await session.Connection
            .SendAsync(arrayWriter.WrittenMemory, cancellationToken)
            .ConfigureAwait(false);
    }

    public async ValueTask SendCompleteMessageAsync(
        ISocketSession session,
        string operationSessionId,
        CancellationToken cancellationToken)
    {
        using var writer = new PooledArrayWriter();
        SerializeMessage(writer, formatter, Utf8Messages.Complete, id: operationSessionId);
        await session.Connection
            .SendAsync(writer.WrittenMemory, cancellationToken)
            .ConfigureAwait(false);
    }

    public async ValueTask SendPingMessageAsync(
        ISocketSession session,
        IReadOnlyDictionary<string, object?>? payload,
        CancellationToken cancellationToken)
    {
        if (payload is null)
        {
            await session.Connection
                .SendAsync(Utf8MessageBodies.DefaultPing, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            using var writer = new PooledArrayWriter();
            SerializeMessage(writer, formatter, Utf8Messages.Ping, payload);
            await session.Connection
                .SendAsync(writer.WrittenMemory, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async ValueTask SendPongMessageAsync(
        ISocketSession session,
        IReadOnlyDictionary<string, object?>? payload,
        CancellationToken cancellationToken)
    {
        if (payload is null)
        {
            await session.Connection
                .SendAsync(Utf8MessageBodies.DefaultPong, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            using var writer = new PooledArrayWriter();
            SerializeMessage(writer, formatter, Utf8Messages.Pong, payload);
            await session.Connection
                .SendAsync(writer.WrittenMemory, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async ValueTask SendConnectionAcceptMessage(
        ISocketSession session,
        IReadOnlyDictionary<string, object?>? payload,
        CancellationToken cancellationToken)
    {
        using var writer = new PooledArrayWriter();
        SerializeMessage(writer, formatter, Utf8Messages.ConnectionAccept, payload);
        await session.Connection
            .SendAsync(writer.WrittenMemory, cancellationToken)
            .ConfigureAwait(false);
    }

    public ValueTask OnConnectionInitTimeoutAsync(
        ISocketSession session,
        CancellationToken cancellationToken)
        => session.Connection.CloseConnectionInitTimeoutAsync(cancellationToken);

    private bool TryParseSubscribeMessage(
        JsonElement messageElement,
        [NotNullWhen(true)] out string? id,
        [NotNullWhen(true)] out GraphQLRequest[]? requests)
    {
        if (!messageElement.TryGetProperty(Id, out var idProp)
            || idProp.ValueKind is not JsonValueKind.String
            || string.IsNullOrEmpty(idProp.GetString()))
        {
            id = null;
            requests = null;
            return false;
        }

        if (!messageElement.TryGetProperty(Payload, out var payloadProp)
            || payloadProp.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
        {
            id = null;
            requests = null;
            return false;
        }

        id = idProp.GetString()!;
        var requestData = JsonMarshal.GetRawUtf8Value(payloadProp);
        requests = Parse(
            requestData,
            parserOptions,
            documentCache,
            documentHashProvider);

        if (requests.Length == 0)
        {
            id = null;
            requests = null;
            return false;
        }

        return true;
    }
}
