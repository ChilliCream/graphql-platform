using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Transport.Kafka.Tests.Helpers;

public sealed record StreamEvent(string Name);

/// <summary>
/// What the consumer of a test saw of one delivery of a record.
/// </summary>
public sealed record Delivery(
    string Name,
    StreamRecordFeature Record,
    string? MessageId,
    CancellationToken CancellationToken)
{
    public int Partition { get; } = Record.Partition;

    public long Offset { get; } = Record.Offset;

    public byte[]? Key { get; } = Record.Key?.ToArray();

    public string Stream { get; } = Record.Stream;

    public string Group { get; } = Record.Group;

    public DateTimeOffset? Timestamp { get; } = Record.Timestamp;
}

/// <summary>
/// The deliveries of one bus. A test decides what happens with them.
/// </summary>
public sealed class StreamRecorder
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(60);

    private readonly Channel<Delivery> _deliveries = Channel.CreateUnbounded<Delivery>();
    private readonly ConcurrentQueue<Delivery> _all = new();

    /// <summary>
    /// What the consumer does with a delivery. It succeeds at once by default.
    /// </summary>
    public Func<Delivery, ValueTask> Handle { get; set; } = static _ => default;

    public IReadOnlyList<Delivery> All => _all.ToArray();

    public bool HasMore => _deliveries.Reader.TryPeek(out _);

    public async Task<Delivery> NextAsync()
        => await _deliveries.Reader
            .ReadAsync(TestContext.Current.CancellationToken)
            .AsTask()
            .WaitAsync(s_timeout, TestContext.Current.CancellationToken);

    public async Task<IReadOnlyList<Delivery>> NextAsync(int count)
    {
        var deliveries = new Delivery[count];

        for (var i = 0; i < count; i++)
        {
            deliveries[i] = await NextAsync();
        }

        return deliveries;
    }

    internal ValueTask AddAsync(Delivery delivery)
    {
        _all.Enqueue(delivery);
        _deliveries.Writer.TryWrite(delivery);
        return Handle(delivery);
    }
}

public sealed class StreamEventConsumer(StreamRecorder recorder) : IConsumer<StreamEvent>
{
    public ValueTask ConsumeAsync(IConsumeContext<StreamEvent> context)
    {
        var feature = context.Features.Get<StreamRecordFeature>()!;

        return recorder.AddAsync(
            new Delivery(context.Message.Name, feature, context.MessageId, context.CancellationToken));
    }
}

/// <summary>
/// A bus that consumes one stream.
/// </summary>
public static class StreamBus
{
    public static Task<TestBus> StartAsync(
        string bootstrapServers,
        string topic,
        string group,
        StreamRecorder recorder,
        Action<IKafkaStreamDescriptor>? configureStream = null,
        Action<IKafkaMessagingTransportDescriptor>? configureTransport = null,
        Action<IMessageBusHostBuilder>? configureBus = null)
        => TestBus.StartAsync(
            bootstrapServers,
            transport =>
            {
                var stream = transport
                    .Stream(topic, group)
                    .Consumer<StreamEventConsumer>()
                    .StartFrom(StreamPosition.Earliest);
                configureStream?.Invoke(stream);
                configureTransport?.Invoke(transport);
            },
            builder =>
            {
                builder.Services.AddSingleton(recorder);
                builder.AddConsumer<StreamEventConsumer>();
                configureBus?.Invoke(builder);
            });

    internal static KafkaStreamEndpoint StreamEndpoint(this TestBus bus)
        => bus.Transport.ReceiveEndpoints.OfType<KafkaStreamEndpoint>().Single();

    internal static StreamProcessor<Confluent.Kafka.ConsumeResult<byte[]?, byte[]>> Processor(this TestBus bus)
        => bus.StreamEndpoint().Consumer!.Processor;

    /// <summary>
    /// Waits until the partition is read from its start offset.
    /// </summary>
    public static Task WaitForPartitionAsync(this TestBus bus, int partition = 0)
        => WaitUntilAsync(
            () => bus.Processor().GetAssignment(partition) is { Start: null, IsPaused: false });

    public static Task WaitUntilAsync(Func<bool> condition)
        => WaitUntilAsync(() => Task.FromResult(condition()));

    public static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));

        while (!await condition())
        {
            await Task.Delay(50, timeout.Token);
        }
    }
}
