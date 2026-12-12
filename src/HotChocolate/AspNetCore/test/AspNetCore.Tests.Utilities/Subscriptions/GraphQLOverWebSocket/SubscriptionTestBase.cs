using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;
using HotChocolate.Transport.Sockets;
using Microsoft.AspNetCore.TestHost;

namespace HotChocolate.AspNetCore.Tests.Utilities.Subscriptions.GraphQLOverWebSocket;

public class SubscriptionTestBase(TestServerFactory serverFactory)
    : ServerTestBase(serverFactory)
{
    private static readonly HashSet<string> s_transportMessageTypes =
    [
        "ping",
        "pong"
    ];

    protected Uri SubscriptionUri { get; } = new("ws://localhost:5000/graphql");

    protected Task<JsonDocument?> WaitForMessage(
        WebSocket webSocket,
        string type,
        CancellationToken cancellationToken)
        => WaitForMessage(webSocket, type, TimeSpan.FromSeconds(5), cancellationToken);

    protected async Task<JsonDocument?> WaitForMessage(
        WebSocket webSocket,
        string type,
        TimeSpan timeout,
        CancellationToken cancellationToken)
        => await WaitForMessage(
                webSocket,
                message => message.RootElement.GetProperty("type").GetString() is { } messageType
                    && type.Equals(messageType, StringComparison.Ordinal),
                timeout,
                cancellationToken)
            .ConfigureAwait(false);

    protected Task<bool> AssertNoMessage(
        WebSocket webSocket,
        string type,
        CancellationToken cancellationToken)
        => AssertNoMessage(webSocket, type, TimeSpan.FromSeconds(1), cancellationToken);

    protected async Task<bool> AssertNoMessage(
        WebSocket webSocket,
        string type,
        TimeSpan timeout,
        CancellationToken cancellationToken)
        => await WaitForMessage(
                webSocket,
                message => message.RootElement.GetProperty("type").GetString() is { } messageType
                    && type.Equals(messageType, StringComparison.Ordinal),
                timeout,
                cancellationToken)
            .ConfigureAwait(false)
            is null;

    protected async Task<JsonDocument?> WaitForMessage(
        WebSocket webSocket,
        Func<JsonDocument, bool> predicate,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = new CancellationTokenSource(timeout);
        using var combinedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        try
        {
            while (!combinedCts.Token.IsCancellationRequested)
            {
                var message = await webSocket
                    .ReceiveServerMessageAsync(combinedCts.Token)
                    .ConfigureAwait(false);

                if (message is null)
                {
                    await Task.Delay(5, combinedCts.Token).ConfigureAwait(false);
                    continue;
                }

                var messageType = message.RootElement.GetProperty("type").GetString()!;

                if (predicate(message))
                {
                    return message;
                }

                if (s_transportMessageTypes.Contains(messageType))
                {
                    message.Dispose();
                    continue;
                }

                message.Dispose();
            }
        }
        catch (OperationCanceledException)
        {
            // no message was received in the specified time.
        }

        return null;
    }

    protected Task WaitForConditions(
        Func<bool> condition,
        CancellationToken cancellationToken)
        => WaitForConditions(condition, TimeSpan.FromMilliseconds(500), cancellationToken);

    protected async Task WaitForConditions(
        Func<bool> condition,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();

        try
        {
            while (timer.Elapsed <= timeout)
            {
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);

                if (condition())
                {
                    return;
                }
            }
        }
        finally
        {
            timer.Stop();
        }
    }

    protected async Task<WebSocket> ConnectToServerAsync(
        WebSocketClient client,
        CancellationToken cancellationToken)
    {
        var webSocket = await client
            .ConnectAsync(SubscriptionUri, cancellationToken)
            .ConfigureAwait(false);
        await webSocket.SendConnectionInitAsync(cancellationToken).ConfigureAwait(false);
        var message = await WaitForMessage(webSocket, "connection_ack", cancellationToken)
            .ConfigureAwait(false);
        Assert.NotNull(message);
        Assert.Equal("connection_ack", message.RootElement.GetProperty("type").GetString());
        return webSocket;
    }

    protected async Task SendSubscribeAndWaitForRegistrationAsync(
        WebSocket webSocket,
        string subscriptionId,
        SubscribePayload payload,
        Func<CancellationToken, Task> waitForSubscription,
        CancellationToken cancellationToken)
    {
        await webSocket
            .SendSubscribeAsync(subscriptionId, payload, cancellationToken)
            .ConfigureAwait(false);
        await waitForSubscription(cancellationToken).ConfigureAwait(false);
    }

    protected static WebSocketClient CreateWebSocketClient(TestServer testServer)
    {
        var client = testServer.CreateWebSocketClient();
        client.ConfigureRequest = r => r.Headers.SecWebSocketProtocol = WellKnownProtocols.GraphQL_Transport_WS;
        return client;
    }

    protected static async Task RunTest(Func<CancellationToken, Task> action)
    {
        using var cts = new CancellationTokenSource(Debugger.IsAttached ? 600_000_000 : 30_000);
        await action(cts.Token).ConfigureAwait(false);
    }

    protected static async Task WaitForServerClose(
        WebSocket webSocket,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[256];

        while (webSocket.State is WebSocketState.Open or WebSocketState.CloseSent)
        {
            var result = await webSocket
                .ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken)
                .ConfigureAwait(false);

            if (result.MessageType == WebSocketMessageType.Close)
            {
                return;
            }
        }
    }
}
