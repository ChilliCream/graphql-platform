using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text.Json;
using HotChocolate.AspNetCore.Formatters;
using HotChocolate.AspNetCore.Instrumentation;
using HotChocolate.AspNetCore.Utilities;
using HotChocolate.Buffers;
using HotChocolate.Language;
using HotChocolate.Text.Json;
using static HotChocolate.AspNetCore.Properties.AspNetCorePipelineResources;
using static HotChocolate.AspNetCore.Subscriptions.Protocols.Apollo.MessageProperties;
using static HotChocolate.AspNetCore.Subscriptions.Protocols.MessageUtilities;
using static HotChocolate.Language.Utf8GraphQLRequestParser;
using static HotChocolate.Transport.Sockets.WellKnownProtocols;

namespace HotChocolate.AspNetCore.Subscriptions.Protocols.Apollo;

internal sealed class ApolloSubscriptionProtocolHandler : IProtocolHandler
{
    private readonly ISocketSessionInterceptor _interceptor;
    private readonly IWebSocketPayloadFormatter _formatter;
    private readonly ParserOptions _parserOptions;
    private readonly IServerDiagnosticEvents _diagnosticEvents;

    public ApolloSubscriptionProtocolHandler(
        ISocketSessionInterceptor interceptor,
        IWebSocketPayloadFormatter formatter,
        ParserOptions parserOptions,
        IServerDiagnosticEvents diagnosticEvents)
    {
        _interceptor = interceptor;
        _formatter = formatter;
        _parserOptions = parserOptions;
        _diagnosticEvents = diagnosticEvents;
    }

    public string Name => GraphQL_WS;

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
                .CloseAsync(
                    "Unexpected Error",
                    ConnectionCloseReason.InternalServerError,
                    cancellationToken)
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

        using var document = JsonDocument.Parse(message);
        var root = document.RootElement;
        JsonElement idProp;

        if (root.ValueKind is not JsonValueKind.Object)
        {
            await connection
                .CloseAsync(
                    Apollo_OnReceive_MessageMustBeJson,
                    CloseReasons.InvalidMessage,
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (!root.TryGetProperty(Utf8MessageProperties.Type, out var type)
            || type.ValueKind is not JsonValueKind.String)
        {
            await connection
                .CloseAsync(
                    Apollo_OnReceive_TypePropMissing,
                    CloseReasons.InvalidMessage,
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (type.ValueEquals("ka"u8))
        {
            // a client keep-alive is a no-op, we must not close the connection.
            return;
        }

        if (type.ValueEquals(Utf8Messages.ConnectionInitialize))
        {
            if (connected)
            {
                await connection
                    .CloseAsync(
                        Apollo_OnReceive_ToManyInitializations,
                        ConnectionCloseReason.ProtocolError,
                        cancellationToken)
                    .ConfigureAwait(false);
                return;
            }

            // signal that the client sent the connection init in time, even if accepting the
            // connection (for example authentication) still needs to run.
            ((WebSocketConnection)connection).ConnectionInitReceived = true;

            var operationMessageObj =
                TryGetPayload(root, out var payload)
                    ? new InitializeConnectionMessage(payload)
                    : InitializeConnectionMessage.Default;

            var connectionStatus =
                await _interceptor
                    .OnConnectAsync(session, operationMessageObj, cancellationToken)
                    .ConfigureAwait(false);

            if (connectionStatus.Accepted)
            {
                ((WebSocketConnection)connection).IsConnected = true;
                _diagnosticEvents.WebSocketConnectionInitialized(session, operationMessageObj);
                await SendConnectionAcceptMessage(
                        session,
                        connectionStatus.Extensions,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await SendConnectionRejectMessage(
                        session,
                        connectionStatus.Message,
                        connectionStatus.Extensions,
                        cancellationToken)
                    .ConfigureAwait(false);

                await connection
                    .CloseAsync(
                        connectionStatus.Message,
                        ConnectionCloseReason.NormalClosure,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            return;
        }

        if (connected && type.ValueEquals(Utf8Messages.Start))
        {
            GraphQLRequest? request = null;

            try
            {
                if (!TryParseSubscribeMessage(root, out var dataStartMessage))
                {
                    await connection
                        .CloseAsync(
                            Apollo_OnReceive_InvalidSubscribeMessage,
                            CloseReasons.InvalidMessage,
                            cancellationToken)
                        .ConfigureAwait(false);
                    return;
                }

                request = dataStartMessage.Payload;

                if (request.Variables?.RootElement.ValueKind is JsonValueKind.Array)
                {
                    throw new GraphQLRequestException(
                        ErrorHelper.VariableBatchingNotSupportedForWebSocket());
                }

                if (session.Operations.Enqueue(dataStartMessage.Id, request))
                {
                    // the operation session now owns the request and disposes it.
                    request = null;
                }
                else
                {
                    await connection
                        .CloseAsync(
                            Apollo_OnReceive_SubscriptionIdNotUnique,
                            ConnectionCloseReason.InternalServerError,
                            cancellationToken)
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
                        .CloseAsync(
                            Apollo_OnReceive_InvalidMessageType,
                            CloseReasons.InvalidMessage,
                            cancellationToken)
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
                        .CloseAsync(
                            Apollo_OnReceive_InvalidMessageType,
                            CloseReasons.InvalidMessage,
                            cancellationToken)
                        .ConfigureAwait(false);
                    return;
                }

                var syntaxError = new Error
                {
                    Message = ex.Message,
                    Locations = [new Location(ex.Line, ex.Column)]
                };

                await SendErrorMessageAsync(
                        session,
                        idProp.GetString()!,
                        [syntaxError],
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                request?.Dispose();
            }

            // the operation is registered and we are done.
            return;
        }

        if (connected && type.ValueEquals(Utf8Messages.Stop))
        {
            if (root.TryGetProperty(Utf8MessageProperties.Id, out idProp)
                && idProp.ValueKind is JsonValueKind.String
                && idProp.GetString() is { Length: > 0 }
                id)
            {
                session.Operations.Complete(id);
            }
            return;
        }

        if (connected && type.ValueEquals(Utf8Messages.ConnectionTerminate))
        {
            await _interceptor.OnCloseAsync(session, cancellationToken).ConfigureAwait(false);

            await connection
                .CloseAsync(
                    TerminateConnectionMessageHandler_Message,
                    ConnectionCloseReason.NormalClosure,
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        await connection
            .CloseAsync(
                Apollo_OnReceive_InvalidMessageType,
                CloseReasons.InvalidMessage,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public ValueTask SendKeepAliveMessageAsync(
        ISocketSession session,
        CancellationToken cancellationToken)
        => session.Connection.SendAsync(Utf8MessageBodies.KeepAlive, cancellationToken);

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
        jsonWriter.WriteStringValue(Utf8Messages.Data);
        jsonWriter.WritePropertyName(Payload);
        _formatter.Format(result, jsonWriter);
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
        _formatter.Format(errors[0], jsonWriter);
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
        SerializeMessage(writer, _formatter, Utf8Messages.Complete, id: operationSessionId);
        await session.Connection
            .SendAsync(writer.WrittenMemory, cancellationToken)
            .ConfigureAwait(false);
    }

    private async ValueTask SendConnectionAcceptMessage(
        ISocketSession session,
        IReadOnlyDictionary<string, object?>? payload,
        CancellationToken cancellationToken)
    {
        using var writer = new PooledArrayWriter();
        SerializeMessage(writer, _formatter, Utf8Messages.ConnectionAccept, payload);
        await session.Connection
            .SendAsync(writer.WrittenMemory, cancellationToken)
            .ConfigureAwait(false);
    }

    private async ValueTask SendConnectionRejectMessage(
        ISocketSession session,
        string message,
        IReadOnlyDictionary<string, object?>? extensions,
        CancellationToken cancellationToken)
    {
        using var arrayWriter = new PooledArrayWriter();
        var jsonWriter = new JsonWriter(arrayWriter, WriterOptions);

        jsonWriter.WriteStartObject();
        jsonWriter.WritePropertyName(MessageProperties.Type);
        jsonWriter.WriteStringValue(Utf8Messages.ConnectionError);
        jsonWriter.WritePropertyName(Payload);
        jsonWriter.WriteStartObject();
        jsonWriter.WritePropertyName(Message);
        jsonWriter.WriteStringValue(message);
        jsonWriter.WritePropertyName(MessageProperties.Extensions);

        if (extensions is null)
        {
            jsonWriter.WriteNullValue();
        }
        else
        {
            _formatter.Format(extensions, jsonWriter);
        }

        jsonWriter.WriteEndObject();
        jsonWriter.WriteEndObject();
        await session.Connection
            .SendAsync(arrayWriter.WrittenMemory, cancellationToken)
            .ConfigureAwait(false);
    }

    public ValueTask OnConnectionInitTimeoutAsync(
        ISocketSession session,
        CancellationToken cancellationToken)
        => session.Connection.CloseAsync(
            "Connection initialization timeout.",
            ConnectionCloseReason.ProtocolError,
            cancellationToken);

    private bool TryParseSubscribeMessage(
        JsonElement messageElement,
        [NotNullWhen(true)] out DataStartMessage? message)
    {
        if (!messageElement.TryGetProperty(Id, out var idProp)
            || idProp.ValueKind is not JsonValueKind.String
            || string.IsNullOrEmpty(idProp.GetString()))
        {
            message = null;
            return false;
        }

        if (!messageElement.TryGetProperty(Payload, out var payloadProp)
            || payloadProp.ValueKind is not JsonValueKind.Object)
        {
            message = null;
            return false;
        }

        var id = idProp.GetString()!;
        var request = Parse(JsonMarshal.GetRawUtf8Value(payloadProp), _parserOptions);

        if (request.Length == 0)
        {
            message = null;
            return false;
        }

        message = new DataStartMessage(id, request[0]);
        return true;
    }
}
