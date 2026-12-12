using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using HotChocolate.AspNetCore.Formatters;
using HotChocolate.AspNetCore.Subscriptions.Protocols;
using HotChocolate.AspNetCore.Subscriptions.Protocols.GraphQLOverWebSocket;
using HotChocolate.Buffers;
using HotChocolate.Transport.Sockets;

namespace HotChocolate.AspNetCore.Tests.Utilities.Subscriptions.GraphQLOverWebSocket;

public static class WebSocketExtensions
{
    public static Task SendConnectionInitAsync(
        this WebSocket webSocket,
        CancellationToken cancellationToken)
        => SendConnectionInitAsync(webSocket, null, cancellationToken);

    public static async Task SendConnectionInitAsync(
        this WebSocket webSocket,
        Dictionary<string, object?>? payload,
        CancellationToken cancellationToken)
    {
        using var writer = new PooledArrayWriter();
        var formatter = new DefaultWebSocketPayloadFormatter();
        MessageUtilities.SerializeMessage(writer, formatter, Utf8Messages.ConnectionInitialize, payload);
        await SendMessageAsync(webSocket, writer.WrittenMemory, cancellationToken)
            .ConfigureAwait(false);
    }

    public static async Task SendSubscribeAsync(
        this WebSocket webSocket,
        string subscriptionId,
        SubscribePayload payload,
        CancellationToken cancellationToken)
    {
        var map = new Dictionary<string, object?>();

        if (payload.QueryId is not null)
        {
            map["id"] = payload.QueryId;
        }

        if (payload.Query is not null)
        {
            map["query"] = payload.Query;
        }

        if (payload.OperationName is not null)
        {
            map["operationName"] = payload.OperationName;
        }

        if (payload.Variables is not null)
        {
            map["variables"] = payload.Variables;
        }

        if (payload.Extensions is not null)
        {
            map["extensions"] = payload.Extensions;
        }

        using var writer = new PooledArrayWriter();
        var formatter = new DefaultWebSocketPayloadFormatter();
        MessageUtilities.SerializeMessage(writer, formatter, Utf8Messages.Subscribe, map, subscriptionId);
        await SendMessageAsync(webSocket, writer.WrittenMemory, cancellationToken)
            .ConfigureAwait(false);
    }

    public static async Task SendCompleteAsync(
        this WebSocket webSocket,
        string subscriptionId,
        CancellationToken cancellationToken)
    {
        using var writer = new PooledArrayWriter();
        var formatter = new DefaultWebSocketPayloadFormatter();
        MessageUtilities.SerializeMessage(writer, formatter, Utf8Messages.Complete, id: subscriptionId);
        await SendMessageAsync(webSocket, writer.WrittenMemory, cancellationToken)
            .ConfigureAwait(false);
    }

    public static Task SendPingAsync(
        this WebSocket webSocket,
        CancellationToken cancellationToken)
        => SendPingAsync(webSocket, null, cancellationToken);

    public static async Task SendPingAsync(
        this WebSocket webSocket,
        Dictionary<string, object?>? payload,
        CancellationToken cancellationToken)
    {
        using var writer = new PooledArrayWriter();
        var formatter = new DefaultWebSocketPayloadFormatter();
        MessageUtilities.SerializeMessage(writer, formatter, Utf8Messages.Ping, payload);
        await SendMessageAsync(webSocket, writer.WrittenMemory, cancellationToken)
            .ConfigureAwait(false);
    }

    public static Task SendPongAsync(
        this WebSocket webSocket,
        CancellationToken cancellationToken)
        => SendPongAsync(webSocket, null, cancellationToken);

    public static async Task SendPongAsync(
        this WebSocket webSocket,
        Dictionary<string, object?>? payload,
        CancellationToken cancellationToken)
    {
        using var writer = new PooledArrayWriter();
        var formatter = new DefaultWebSocketPayloadFormatter();
        MessageUtilities.SerializeMessage(writer, formatter, Utf8Messages.Pong, payload);
        await SendMessageAsync(webSocket, writer.WrittenMemory, cancellationToken)
            .ConfigureAwait(false);
    }

    public static Task SendMessageAsync(
        this WebSocket webSocket,
        string message,
        CancellationToken cancellationToken)
        => SendMessageAsync(webSocket, Encoding.UTF8.GetBytes(message), cancellationToken);

    private static async Task SendMessageAsync(
        this WebSocket webSocket,
        ReadOnlyMemory<byte> message,
        CancellationToken cancellationToken)
        => await webSocket
            .SendAsync(message, WebSocketMessageType.Text, endOfMessage: true, cancellationToken)
            .ConfigureAwait(false);

    public static async Task<JsonDocument?> ReceiveServerMessageAsync(
        this WebSocket webSocket,
        CancellationToken cancellationToken)
    {
        var stream = new MemoryStream();
        await using var streamDisposal = stream.ConfigureAwait(false);
        WebSocketReceiveResult result;
        var buffer = new byte[SocketDefaults.BufferSize];

        do
        {
            var array = new ArraySegment<byte>(buffer);
            result = await webSocket.ReceiveAsync(array, cancellationToken).ConfigureAwait(false);
            await stream
                .WriteAsync(buffer.AsMemory(0, result.Count), cancellationToken)
                .ConfigureAwait(false);
        }
        while (!result.EndOfMessage);

        if (stream.Length == 0)
        {
            return null;
        }

        return JsonDocument.Parse(stream.ToArray());
    }
}
