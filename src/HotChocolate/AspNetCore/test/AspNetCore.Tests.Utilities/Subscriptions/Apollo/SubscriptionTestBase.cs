using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;
using HotChocolate.AspNetCore.Subscriptions.Protocols.Apollo;
using Microsoft.AspNetCore.TestHost;

namespace HotChocolate.AspNetCore.Tests.Utilities.Subscriptions.Apollo;

public class SubscriptionTestBase : ServerTestBase
{
    public SubscriptionTestBase(TestServerFactory serverFactory)
        : base(serverFactory)
    {
    }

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
    {
        using var timeoutCts = new CancellationTokenSource(timeout);
        using var combinedCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            timeoutCts.Token);

        try
        {
            while (!combinedCts.Token.IsCancellationRequested)
            {
                await Task.Delay(50, combinedCts.Token).ConfigureAwait(false);

                var message = await webSocket
                    .ReceiveServerMessageAsync(combinedCts.Token)
                    .ConfigureAwait(false);
                var messageType = message?.RootElement.GetProperty(MessageProperties.Type).GetString();

                if (type.Equals(messageType))
                {
                    return message;
                }

                if (!"ka".Equals(messageType))
                {
                    throw new InvalidOperationException(
                        $"Unexpected message type: {messageType}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // no massage was received in the specified time.
        }

        return null;
    }

    protected Task WaitForConditions(
        Func<bool> condition,
        CancellationToken cancellationToken)
        => WaitForConditions(condition, TimeSpan.FromSeconds(5), cancellationToken);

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
        await webSocket.SendConnectionInitializeAsync(cancellationToken).ConfigureAwait(false);
        var message = await webSocket
            .ReceiveServerMessageAsync(cancellationToken)
            .ConfigureAwait(false);
        Assert.NotNull(message);
        Assert.Equal("connection_ack", message.RootElement.GetProperty(MessageProperties.Type).GetString());
        return webSocket;
    }

    protected static WebSocketClient CreateWebSocketClient(TestServer testServer)
    {
        var client = testServer.CreateWebSocketClient();
        client.ConfigureRequest = r => r.Headers.SecWebSocketProtocol = "graphql-ws";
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
