using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Mocha.Transport.Kafka.Tests.Helpers;

/// <summary>
/// A proxy in front of the broker that can answer every 'OffsetFetch' of a group with
/// 'NOT_COORDINATOR', as a broker does while the coordinator of the group moves.
/// </summary>
internal sealed class OffsetFetchProxy : IAsyncDisposable
{
    private const short OffsetFetchKey = 9;
    private const short NotCoordinator = 16;

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stopping = new();
    private readonly ConcurrentBag<Task> _connections = [];
    private readonly byte[] _group;
    private readonly Uri _broker;
    private readonly byte[] _brokerAddress;
    private readonly byte[] _proxyAddress;
    private readonly Task _accepting;
    private volatile bool _failsOffsetFetch;

    public OffsetFetchProxy(string brokerAddress, string group)
    {
        _group = Encoding.UTF8.GetBytes(group);
        _broker = new Uri(brokerAddress.Contains("://") ? brokerAddress : "tcp://" + brokerAddress);
        _listener.Start();

        var port = ((IPEndPoint)_listener.LocalEndpoint).Port;

        BootstrapServers = $"{_broker.Host}:{port}";
        _brokerAddress = ToAddress(_broker.Host, _broker.Port);
        _proxyAddress = ToAddress(_broker.Host, port);
        _accepting = AcceptAsync();
    }

    public string BootstrapServers { get; }

    /// <summary>
    /// Whether 'OffsetFetch' is answered with the error.
    /// </summary>
    public bool FailsOffsetFetch
    {
        get => _failsOffsetFetch;
        set => _failsOffsetFetch = value;
    }

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        _listener.Stop();
        await _accepting;
        await Task.WhenAll(_connections);
        _stopping.Dispose();
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stopping.Token);
                _connections.Add(ForwardAsync(client));
            }
        }
        catch (OperationCanceledException)
        {
            // The proxy is disposed.
        }
    }

    private async Task ForwardAsync(TcpClient client)
    {
        using var ownedClient = client;
        using var broker = new TcpClient();
        using var closing = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);

        // The correlation IDs of the requests that are answered with the error.
        var failed = new ConcurrentDictionary<int, bool>();

        try
        {
            await broker.ConnectAsync(_broker.Host, _broker.Port, closing.Token);

            var requests = CopyAsync(
                client.GetStream(),
                broker.GetStream(),
                request => Mark(request, failed),
                closing.Token);
            var responses = CopyAsync(
                broker.GetStream(),
                client.GetStream(),
                response => Answer(response, failed),
                closing.Token);

            await Task.WhenAny(requests, responses);
            await closing.CancelAsync();
            await Task.WhenAll(requests, responses);
        }
        catch (Exception ex)
            when (ex is IOException or SocketException or OperationCanceledException)
        {
            // Either side closed the connection.
        }
    }

    // A request starts with the key of its API, the version and the correlation ID.
    private byte[] Mark(byte[] request, ConcurrentDictionary<int, bool> failed)
    {
        // Only the response of version 8 and later is built here.
        if (_failsOffsetFetch
            && BinaryPrimitives.ReadInt16BigEndian(request) == OffsetFetchKey
            && BinaryPrimitives.ReadInt16BigEndian(request.AsSpan(2)) >= 8)
        {
            failed[BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(4))] = true;
        }

        return request;
    }

    private byte[] Answer(byte[] response, ConcurrentDictionary<int, bool> failed)
    {
        if (failed.TryRemove(BinaryPrimitives.ReadInt32BigEndian(response), out _))
        {
            return
            [
                // The correlation ID, no tagged fields and no throttle time.
                .. response.AsSpan(0, 4), 0, 0, 0, 0, 0,
                // One group with its name, no topics, the error and no tagged fields.
                2, .. EncodeLength(_group.Length + 1), .. _group, 1, 0, (byte)NotCoordinator, 0,
                // No tagged fields.
                0
            ];
        }

        // The client must connect to the proxy, not to the address the broker advertises.
        for (var at = response.AsSpan().IndexOf(_brokerAddress);
            at >= 0;
            at = response.AsSpan().IndexOf(_brokerAddress))
        {
            _proxyAddress.CopyTo(response, at);
        }

        return response;
    }

    private static async Task CopyAsync(
        NetworkStream source,
        NetworkStream target,
        Func<byte[], byte[]> change,
        CancellationToken cancellationToken)
    {
        var size = new byte[4];

        try
        {
            while (true)
            {
                await source.ReadExactlyAsync(size, cancellationToken);
                var frame = new byte[BinaryPrimitives.ReadInt32BigEndian(size)];
                await source.ReadExactlyAsync(frame, cancellationToken);
                frame = change(frame);
                BinaryPrimitives.WriteInt32BigEndian(size, frame.Length);
                await target.WriteAsync((byte[])[.. size, .. frame], cancellationToken);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            // Either side closed the connection.
        }
    }

    // The broker names itself by its host, followed by the port as four bytes.
    private static byte[] ToAddress(string host, int port)
    {
        var address = new byte[Encoding.UTF8.GetByteCount(host) + 4];
        var length = Encoding.UTF8.GetBytes(host, address);
        BinaryPrimitives.WriteInt32BigEndian(address.AsSpan(length), port);

        return address;
    }

    // Seven bits to a byte, the lowest first, with the high bit set on all but the last.
    private static IEnumerable<byte> EncodeLength(int value)
    {
        for (; value > 0x7f; value >>= 7)
        {
            yield return (byte)(value | 0x80);
        }

        yield return (byte)value;
    }
}
