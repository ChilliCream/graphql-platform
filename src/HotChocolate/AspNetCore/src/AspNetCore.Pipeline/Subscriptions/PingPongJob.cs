using System.Net.WebSockets;

namespace HotChocolate.AspNetCore.Subscriptions;

internal sealed class PingPongJob(ISocketSession session, GraphQLSocketOptions options)
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var connection = session.Connection;
        var protocolHandler = session.Protocol;

        try
        {
            // first, we will wait for a connection to be established
            await Task
                .Delay(options.ConnectionInitializationTimeout, cancellationToken)
                .ConfigureAwait(false);

            // if after the timeout no connection initialization was sent by the client, we will
            // close the connection. We check that the init message was received rather than that
            // the connection was fully accepted, so a slow OnConnectAsync does not trigger a
            // spurious timeout for a client that initialized in time.
            if (!connection.ConnectionInitReceived)
            {
                await session.Protocol
                    .OnConnectionInitTimeoutAsync(session, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }

            // if a keep alive interval is configured we will start sending connection
            // keep alive messages to the client.
            if (options.KeepAliveInterval is not null)
            {
                var interval = options.KeepAliveInterval.Value;

                while (!connection.IsClosed && !cancellationToken.IsCancellationRequested)
                {
                    await Task.Delay(interval, cancellationToken).ConfigureAwait(false);

                    if (!connection.IsClosed)
                    {
                        await protocolHandler
                            .SendKeepAliveMessageAsync(session, cancellationToken)
                            .ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // the message processing was canceled.
        }
        catch (WebSocketException)
        {
            // we will just stop receiving
        }
    }
}
