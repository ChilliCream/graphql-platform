namespace StrawberryShake.Transport.WebSockets;

internal sealed class DefaultSocketConnectionInterceptor : ISocketConnectionInterceptor
{
    public ValueTask<object?> CreateConnectionInitPayload(
        ISocketProtocol protocol,
        CancellationToken cancellationToken)
    {
        return default;
    }

    public void OnConnectionOpened(ISocketClient client)
    {
    }

    public void OnConnectionClosed(ISocketClient client)
    {
    }

    public static readonly DefaultSocketConnectionInterceptor Instance = new();
}
