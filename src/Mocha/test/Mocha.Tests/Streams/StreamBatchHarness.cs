using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Tests.Streams;

internal sealed record Item(int Id);

/// <summary>
/// A second message type that a batch handler takes.
/// </summary>
internal sealed record Note(int Id);

/// <summary>
/// A message type that a single handler takes.
/// </summary>
internal sealed record Notice(int Id);

/// <summary>
/// One call of a handler.
/// </summary>
internal sealed record HandlerCall(
    string Handler,
    int[] Ids,
    BatchCompletionMode? Mode,
    StreamRecordFeature[] Records,
    CancellationToken CancellationToken)
{
    public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int[] Partitions { get; } = [.. Records.Select(r => r.Partition)];

    public long[] Offsets { get; } = [.. Records.Select(r => r.Offset)];

    public override string ToString()
        => $"{Handler} {string.Join(',', Ids)}" + (Mode is { } mode ? $" {mode}" : "");
}

/// <summary>
/// The calls of the handlers of one bus. A test decides what happens with them.
/// </summary>
internal sealed class HandlerCalls
{
    private readonly ConcurrentQueue<HandlerCall> _all = new();
    private readonly Channel<HandlerCall> _started = Channel.CreateUnbounded<HandlerCall>();

    /// <summary>
    /// What a handler does with a call. It succeeds at once by default.
    /// </summary>
    public Func<HandlerCall, ValueTask> Handle { get; set; } = static _ => default;

    public IReadOnlyList<HandlerCall> All => [.. _all];

    public IReadOnlyList<string> Descriptions => [.. _all.Select(c => c.ToString())];

    /// <summary>
    /// Whether a call has started that no test has taken yet.
    /// </summary>
    public bool HasStarted => _started.Reader.TryPeek(out _);

    /// <summary>
    /// Makes every call wait until the test opens its gate.
    /// </summary>
    public void Hold() => Handle = static call => new ValueTask(call.Gate.Task);

    public async Task<HandlerCall> NextAsync()
        => await _started.Reader
            .ReadAsync(TestContext.Current.CancellationToken)
            .AsTask()
            .WaitAsync(StreamProcessorHarness.Timeout, TestContext.Current.CancellationToken);

    public ValueTask AddAsync(HandlerCall call)
    {
        _all.Enqueue(call);
        _started.Writer.TryWrite(call);
        return Handle(call);
    }
}

internal sealed class ItemBatchHandler(HandlerCalls calls) : IBatchEventHandler<Item>
{
    public ValueTask HandleAsync(IMessageBatch<Item> batch, CancellationToken cancellationToken)
        => calls.AddAsync(
            new HandlerCall(
                "items",
                [.. batch.Select(m => m.Id)],
                batch.CompletionMode,
                batch.GetRecords(),
                cancellationToken));
}

internal sealed class NoteBatchHandler(HandlerCalls calls) : IBatchEventHandler<Note>
{
    public ValueTask HandleAsync(IMessageBatch<Note> batch, CancellationToken cancellationToken)
        => calls.AddAsync(
            new HandlerCall(
                "notes",
                [.. batch.Select(m => m.Id)],
                batch.CompletionMode,
                batch.GetRecords(),
                cancellationToken));
}

internal sealed class ItemDeletedBatchHandler(HandlerCalls calls) : IBatchEventHandler<Tombstone<Item>>
{
    public ValueTask HandleAsync(
        IMessageBatch<Tombstone<Item>> batch,
        CancellationToken cancellationToken)
        => calls.AddAsync(
            new HandlerCall(
                "deleted",
                [.. batch.Select(m => int.Parse(m.Key))],
                batch.CompletionMode,
                batch.GetRecords(),
                cancellationToken));
}

internal sealed class NoticeHandler(HandlerCalls calls, ConsumeContextAccessor accessor)
    : IEventHandler<Notice>
{
    public ValueTask HandleAsync(Notice message, CancellationToken cancellationToken)
        => calls.AddAsync(
            new HandlerCall(
                "notice",
                [message.Id],
                Mode: null,
                [accessor.Context!.Features.Get<StreamRecordFeature>()!],
                cancellationToken));
}

file static class Extensions
{
    public static StreamRecordFeature[] GetRecords(this IMessageBatch batch)
    {
        var records = new StreamRecordFeature[batch.Count];

        for (var i = 0; i < records.Length; i++)
        {
            records[i] = batch.GetContext(i).Features.Get<StreamRecordFeature>()!;
        }

        return records;
    }
}

/// <summary>
/// A processor of a fake stream whose records run through the receive pipeline. The test is the
/// thread that reads the stream.
/// </summary>
internal sealed class StreamBatchHarness : IAsyncDisposable
{
    private readonly FakeStreamBus _bus;

    private StreamBatchHarness(FakeStreamBus bus, HandlerCalls calls, long bufferSize)
    {
        _bus = bus;
        Calls = calls;
        Processor = new StreamProcessor<FakeRecord>(
            bus.Endpoint,
            Source,
            bus.Endpoint.RunAsync,
            DeadLetters.WriteAsync,
            Time,
            bus.Endpoint.EndpointLogger,
            bufferSize);
    }

    public HandlerCalls Calls { get; }

    public FakeStreamSource Source { get; } = new();

    public ObservedTimeProvider Time { get; } = new();

    public FakeDeadLetters DeadLetters { get; } = new();

    public StreamProcessor<FakeRecord> Processor { get; }

    public static async Task<StreamBatchHarness> CreateAsync(
        int maxBatchSize = 5,
        TimeSpan? batchTimeout = null,
        int maxConcurrency = 4,
        long bufferSize = 1_000_000,
        bool deadLetters = false,
        Action<IMessageBusHostBuilder>? configureBus = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var calls = new HandlerCalls();

        void Configure(BatchOptions options)
        {
            options.MaxBatchSize = maxBatchSize;
            options.BatchTimeout = batchTimeout ?? TimeSpan.FromSeconds(1);
        }

        var bus = await FakeStreamBus.StartAsync(
            t => t.Stream(
                "orders",
                "billing",
                s =>
                {
                    s.StartFrom = StreamPosition.Earliest;
                    s.MaxConcurrency = maxConcurrency;
                    s.DeadLettersOnFailure = deadLetters;
                    s.ConsumerIdentities.Add(typeof(ItemBatchHandler));
                    s.ConsumerIdentities.Add(typeof(NoteBatchHandler));
                    s.ConsumerIdentities.Add(typeof(ItemDeletedBatchHandler));
                    s.ConsumerIdentities.Add(typeof(NoticeHandler));
                }),
            b =>
            {
                b.AddBatchHandler<ItemBatchHandler>(Configure);
                b.AddBatchHandler<NoteBatchHandler>(Configure);
                b.AddBatchHandler<ItemDeletedBatchHandler>(Configure);
                b.AddEventHandler<NoticeHandler>();
                configureBus?.Invoke(b);
            },
            services =>
            {
                services.AddSingleton(calls);
                configureServices?.Invoke(services);
            });

        return new StreamBatchHarness(bus, calls, bufferSize);
    }

    /// <summary>
    /// Assigns partitions and reads until their start offset is applied.
    /// </summary>
    public async Task AssignAsync(params int[] partitions)
    {
        foreach (var partition in partitions)
        {
            Processor.Assign(partition, isNew: false);
        }

        foreach (var partition in partitions)
        {
            if (Processor.GetAssignment(partition)!.Start is { } start)
            {
                await start.WaitAsync(
                    StreamProcessorHarness.Timeout,
                    TestContext.Current.CancellationToken);
            }

            Processor.Tick();
        }
    }

    /// <summary>
    /// The record of a message, whose ID is the offset plus 100 for each partition.
    /// </summary>
    public FakeRecord Record<TMessage>(long offset, int partition = 0)
        where TMessage : notnull
    {
        var id = (int)offset + (100 * partition);
        var messageType = _bus.Runtime.Messages.GetMessageType(typeof(TMessage))!;

        return new FakeRecord(partition, offset, JsonSerializer.SerializeToUtf8Bytes(new { Id = id }))
        {
            MessageType = messageType.Identity
        };
    }

    public FakeRecord Tombstone(long offset)
        => _bus.CreateTombstoneRecord<Item>(System.Text.Encoding.UTF8.GetBytes(offset.ToString()))
            with
        {
            Offset = offset
        };

    /// <summary>
    /// Reads a record that takes one byte of the buffer.
    /// </summary>
    public void Receive(FakeRecord record)
        => Processor.Receive(record.Partition, record.Offset, record, size: 1, timestamp: null);

    /// <summary>
    /// Reads items of partition 0.
    /// </summary>
    public void Items(params long[] offsets) => ItemsOf(partition: 0, offsets);

    public void ItemsOf(int partition, params long[] offsets)
    {
        foreach (var offset in offsets)
        {
            Receive(Record<Item>(offset, partition));
        }
    }

    public void Notices(int partition, params long[] offsets)
    {
        foreach (var offset in offsets)
        {
            Receive(Record<Notice>(offset, partition));
        }
    }

    /// <summary>
    /// Lets time pass while the stream is polled.
    /// </summary>
    public void Advance(TimeSpan time)
    {
        Time.Advance(time);
        Processor.Tick();
    }

    public long? Finished(int partition = 0) => Processor.GetAssignment(partition)!.Finished;

    public Task WaitForPositionAsync(long position, int partition = 0)
        => StreamProcessorHarness.WaitUntilAsync(() => Finished(partition) == position);

    /// <summary>
    /// Waits until a timer is started that waits for the time.
    /// </summary>
    public async Task WaitForTimerAsync(TimeSpan dueTime)
    {
        while (await Time.NextTimerAsync() != dueTime)
        {
        }
    }

    public Task WaitForCallsAsync(int count)
        => StreamProcessorHarness.WaitUntilAsync(() => Calls.All.Count >= count);

    public IReadOnlyList<MessageBusHealthFailure> CheckHealth()
    {
        var context = new MessageBusHealthContext();
        Processor.CheckHealth(context, "orders");

        return context.Failures;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var call in Calls.All)
        {
            call.Gate.TrySetResult();
        }

        Processor.Complete();
        await _bus.DisposeAsync();
    }
}
