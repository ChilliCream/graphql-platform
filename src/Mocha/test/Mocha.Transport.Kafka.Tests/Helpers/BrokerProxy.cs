using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Mocha.Transport.Kafka.Tests.Helpers;

/// <summary>
/// A proxy in front of the broker that can answer every 'OffsetFetch' of a group with
/// 'NOT_COORDINATOR', as a broker does while the coordinator of the group moves, can expel a member
/// from its group, can name no controller in its metadata answers, and can hold back every
/// 'CreateTopics'.
/// </summary>
internal sealed class BrokerProxy : IAsyncDisposable
{
    private const short MetadataKey = 3;
    private const short OffsetFetchKey = 9;
    private const short JoinGroupKey = 11;
    private const short HeartbeatKey = 12;
    private const short CreateTopicsKey = 19;
    private const short NotCoordinator = 16;
    private const short UnknownMemberId = 25;

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stopping = new();
    private readonly ConcurrentBag<Task> _connections = [];
    private readonly byte[] _group;
    private readonly Uri _broker;
    private readonly byte[] _brokerAddress;
    private readonly byte[] _proxyAddress;
    private readonly Task _accepting;
    private volatile bool _failsOffsetFetch;
    private TaskCompletionSource? _rejoin;
    private int _expels;
    private long _firstMetadataAnswer;
    private int _hiddenControllers;
    private int _creations;

    public BrokerProxy(string brokerAddress, string group)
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

    /// <summary>
    /// How long metadata answers name no controller, counted from the first of them.
    /// </summary>
    public TimeSpan ControllerHiddenFor { get; init; }

    /// <summary>
    /// The number of metadata answers that named no controller.
    /// </summary>
    public int HiddenControllers => Volatile.Read(ref _hiddenControllers);

    /// <summary>
    /// How long every 'CreateTopics' is held back before the broker gets it.
    /// </summary>
    public TimeSpan CreationHeldFor { get; init; }

    /// <summary>
    /// The number of 'CreateTopics' the client has sent.
    /// </summary>
    public int Creations => Volatile.Read(ref _creations);

    /// <summary>
    /// Answers the next heartbeat as if the group did not know the member anymore, and holds the joins
    /// back until <see cref="LetJoin"/> is called.
    /// </summary>
    public void ExpelMember()
    {
        _rejoin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref _expels, 1);
    }

    public void LetJoin() => _rejoin?.TrySetResult();

    public async ValueTask DisposeAsync()
    {
        LetJoin();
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

        // The correlation IDs of the heartbeats that expel, with the version of each.
        var expelled = new ConcurrentDictionary<int, short>();

        // The correlation IDs of the requests for metadata.
        var metadata = new ConcurrentDictionary<int, bool>();

        try
        {
            await broker.ConnectAsync(_broker.Host, _broker.Port, closing.Token);

            var requests = CopyAsync(
                client.GetStream(),
                broker.GetStream(),
                request => MarkAsync(request, failed, expelled, metadata, closing.Token),
                closing.Token);
            var responses = CopyAsync(
                broker.GetStream(),
                client.GetStream(),
                response => ValueTask.FromResult(Answer(response, failed, expelled, metadata)),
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
    private async ValueTask<byte[]> MarkAsync(
        byte[] request,
        ConcurrentDictionary<int, bool> failed,
        ConcurrentDictionary<int, short> expelled,
        ConcurrentDictionary<int, bool> metadata,
        CancellationToken cancellationToken)
    {
        var key = BinaryPrimitives.ReadInt16BigEndian(request);

        // Only the response of version 9 and later is read here.
        if (key == MetadataKey && BinaryPrimitives.ReadInt16BigEndian(request.AsSpan(2)) >= 9)
        {
            metadata[BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(4))] = true;
        }

        if (key == HeartbeatKey && Interlocked.Exchange(ref _expels, 0) == 1)
        {
            expelled[BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(4))] =
                BinaryPrimitives.ReadInt16BigEndian(request.AsSpan(2));
        }

        if (key == CreateTopicsKey)
        {
            Interlocked.Increment(ref _creations);
            await Task.Delay(CreationHeldFor, cancellationToken);
        }

        if (key == JoinGroupKey && _rejoin is { } rejoin)
        {
            await rejoin.Task.WaitAsync(cancellationToken);
        }

        // Only the response of version 8 and later is built here.
        if (_failsOffsetFetch
            && BinaryPrimitives.ReadInt16BigEndian(request) == OffsetFetchKey
            && BinaryPrimitives.ReadInt16BigEndian(request.AsSpan(2)) >= 8)
        {
            failed[BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(4))] = true;
        }

        return request;
    }

    private byte[] Answer(
        byte[] response,
        ConcurrentDictionary<int, bool> failed,
        ConcurrentDictionary<int, short> expelled,
        ConcurrentDictionary<int, bool> metadata)
    {
        if (metadata.TryRemove(BinaryPrimitives.ReadInt32BigEndian(response), out _))
        {
            HideController(response);
        }

        if (expelled.TryRemove(BinaryPrimitives.ReadInt32BigEndian(response), out var version))
        {
            // The correlation ID, no tagged fields from version 4 on, and the throttle time.
            var error = version >= 4 ? 9 : 8;
            BinaryPrimitives.WriteInt16BigEndian(response.AsSpan(error), UnknownMemberId);

            return response;
        }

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

    private void HideController(byte[] response)
    {
        Interlocked.CompareExchange(ref _firstMetadataAnswer, Stopwatch.GetTimestamp(), 0);

        if (Stopwatch.GetElapsedTime(Volatile.Read(ref _firstMetadataAnswer)) < ControllerHiddenFor)
        {
            BinaryPrimitives.WriteInt32BigEndian(response.AsSpan(FindController(response)), -1);
            Interlocked.Increment(ref _hiddenControllers);
        }
    }

    // The correlation ID, no tagged fields and the throttle time, then the brokers, the ID of the
    // cluster and the ID of the controller.
    private static int FindController(ReadOnlySpan<byte> response)
    {
        var at = 9;

        for (var brokers = ReadLength(response, ref at); brokers > 0; brokers--)
        {
            // The ID of the broker, its host, its port, its rack and no tagged fields.
            at += 4;
            SkipString(response, ref at);
            at += 4;
            SkipString(response, ref at);
            at++;
        }

        SkipString(response, ref at);

        return at;
    }

    private static void SkipString(ReadOnlySpan<byte> frame, ref int at)
    {
        var length = ReadLength(frame, ref at);
        at += length;
    }

    // Encoded as one more than the length, and as zero when there is no value.
    private static int ReadLength(ReadOnlySpan<byte> frame, ref int at)
    {
        var value = 0;
        var shift = 0;
        byte next;

        do
        {
            next = frame[at++];
            value |= (next & 0x7f) << shift;
            shift += 7;
        }
        while (next > 0x7f);

        return Math.Max(value - 1, 0);
    }

    private static async Task CopyAsync(
        NetworkStream source,
        NetworkStream target,
        Func<byte[], ValueTask<byte[]>> change,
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
                frame = await change(frame);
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
