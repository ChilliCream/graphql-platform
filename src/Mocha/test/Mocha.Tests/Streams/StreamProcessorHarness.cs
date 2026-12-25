using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Mocha.Tests.Streams;

/// <summary>
/// A stream that answers at once, unless a test holds an answer back.
/// </summary>
internal sealed class FakeStreamSource : IStreamSource
{
    private readonly Lock _lock = new();
    private readonly List<StreamCommit[]> _commits = [];
    private readonly Dictionary<int, long> _committed = [];

    /// <summary>
    /// The partitions that are paused. Changed by the thread of the test only.
    /// </summary>
    public HashSet<int> Paused { get; } = [];

    /// <summary>
    /// The offsets the partitions were started at, in order.
    /// </summary>
    public List<(int Partition, long Offset)> Started { get; } = [];

    /// <summary>
    /// The offsets the partitions were moved to, in order.
    /// </summary>
    public List<(int Partition, long Offset)> Sought { get; } = [];

    /// <summary>
    /// Whether the client refuses to start or to move a partition.
    /// </summary>
    public bool Refuses { get; set; }

    /// <summary>
    /// The number of starts and moves that were refused.
    /// </summary>
    public int Refused { get; private set; }

    /// <summary>
    /// What 'ResolveStartAsync' returns for every partition.
    /// </summary>
    public long StartOffset { get; set; }

    public (long First, long End) Range { get; set; }

    /// <summary>
    /// What 'GetEndAsync' returns for every partition, unless 'GetEnd' is set.
    /// </summary>
    public long End { get; set; }

    public Func<int, Task<long>>? GetEnd { get; set; }

    public Func<int, Task<long?>>? GetCommitted { get; set; }

    public Func<StreamCommit[], Task>? Commit { get; set; }

    public List<StreamPosition> Resolved { get; } = [];

    /// <summary>
    /// The batches of positions that were stored, in order.
    /// </summary>
    public IReadOnlyList<StreamCommit[]> Commits
    {
        get
        {
            lock (_lock)
            {
                return _commits.ToArray();
            }
        }
    }

    public long? CommittedOffset(int partition)
    {
        lock (_lock)
        {
            return _committed.TryGetValue(partition, out var offset) ? offset : null;
        }
    }

    public void Store(int partition, long offset)
    {
        lock (_lock)
        {
            _committed[partition] = offset;
        }
    }

    public void Pause(int partition) => Paused.Add(partition);

    public void Resume(int partition) => Paused.Remove(partition);

    public bool TryStart(int partition, long offset) => TryApply(Started, partition, offset);

    public bool TrySeek(int partition, long offset) => TryApply(Sought, partition, offset);

    public Task<long?> GetCommittedAsync(int partition, CancellationToken cancellationToken)
        => GetCommitted?.Invoke(partition) ?? Task.FromResult(CommittedOffset(partition));

    public Task<long> ResolveStartAsync(
        int partition,
        StreamPosition position,
        CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            Resolved.Add(position);
        }

        return Task.FromResult(StartOffset);
    }

    public Task<(long First, long End)> GetRangeAsync(int partition, CancellationToken cancellationToken)
        => Task.FromResult(Range);

    public Task<long> GetEndAsync(int partition, CancellationToken cancellationToken)
        => GetEnd?.Invoke(partition).WaitAsync(cancellationToken) ?? Task.FromResult(End);

    public async Task CommitAsync(IReadOnlyList<StreamCommit> commits, CancellationToken cancellationToken)
    {
        var batch = commits.ToArray();

        if (Commit is { } commit)
        {
            await commit(batch);
        }

        lock (_lock)
        {
            _commits.Add(batch);

            foreach (var (partition, offset) in batch)
            {
                _committed[partition] = offset;
            }
        }
    }

    private bool TryApply(List<(int, long)> applied, int partition, long offset)
    {
        if (Refuses)
        {
            Refused++;
            return false;
        }

        applied.Add((partition, offset));
        return true;
    }
}

/// <summary>
/// One run of a record, which lasts until the test ends it.
/// </summary>
internal sealed class Execution(FakeRecord record, CancellationToken cancellationToken)
{
    private readonly TaskCompletionSource<bool> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Partition => record.Partition;

    public long Offset => record.Offset;

    public CancellationToken CancellationToken => cancellationToken;

    public Task<bool> Completion => _completion.Task;

    public void Succeed() => _completion.TrySetResult(true);

    /// <summary>
    /// Ends the run as one whose record no handler has handled.
    /// </summary>
    public void PassOver() => _completion.TrySetResult(false);

    public void Fail() => _completion.TrySetException(new InvalidOperationException("Failed by the test."));

    public void Fail(Exception exception) => _completion.TrySetException(exception);
}

/// <summary>
/// The handler of the records of a processor under test.
/// </summary>
internal sealed class RecordGate
{
    private readonly Channel<Execution> _started = Channel.CreateUnbounded<Execution>();

    /// <summary>
    /// Whether a run has started that no test has taken yet.
    /// </summary>
    public bool HasStarted => _started.Reader.TryPeek(out _);

    public async ValueTask<bool> ExecuteAsync(FakeRecord record, CancellationToken cancellationToken)
    {
        var execution = new Execution(record, cancellationToken);
        _started.Writer.TryWrite(execution);
        return await execution.Completion;
    }

    public async Task<Execution> NextAsync()
        => await _started.Reader
            .ReadAsync(TestContext.Current.CancellationToken)
            .AsTask()
            .WaitAsync(StreamProcessorHarness.Timeout, TestContext.Current.CancellationToken);
}

/// <summary>
/// The dead-letter copies of a processor under test. A copy is confirmed at once, unless a test says
/// otherwise.
/// </summary>
internal sealed class FakeDeadLetters
{
    private readonly ConcurrentQueue<(FakeRecord Record, Exception Failure)> _written = new();

    /// <summary>
    /// The copies that were asked for, in order.
    /// </summary>
    public IReadOnlyList<(FakeRecord Record, Exception Failure)> Written => [.. _written];

    public Func<FakeRecord, Task>? Write { get; set; }

    public Task WriteAsync(FakeRecord record, Exception failure, CancellationToken cancellationToken)
    {
        _written.Enqueue((record, failure));

        return Write?.Invoke(record) ?? Task.CompletedTask;
    }
}

/// <summary>
/// A controlled clock that tells which waits were started on it.
/// </summary>
internal sealed class ObservedTimeProvider : FakeTimeProvider
{
    private readonly Channel<TimeSpan> _timers = Channel.CreateUnbounded<TimeSpan>();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = base.CreateTimer(callback, state, dueTime, period);
        _timers.Writer.TryWrite(dueTime);
        return timer;
    }

    /// <summary>
    /// Waits until a timer is started, and returns how long it waits.
    /// </summary>
    public async Task<TimeSpan> NextTimerAsync()
        => await _timers.Reader
            .ReadAsync(TestContext.Current.CancellationToken)
            .AsTask()
            .WaitAsync(StreamProcessorHarness.Timeout, TestContext.Current.CancellationToken);
}

/// <summary>
/// A processor of a fake stream. The test is the thread that reads the stream.
/// </summary>
internal sealed class StreamProcessorHarness : IAsyncDisposable
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly FakeStreamBus _bus;

    private StreamProcessorHarness(FakeStreamBus bus, long bufferSize)
    {
        _bus = bus;
        Processor = new StreamProcessor<FakeRecord>(
            bus.Endpoint,
            Source,
            (record, _, cancellationToken) => Gate.ExecuteAsync(record, cancellationToken),
            DeadLetters.WriteAsync,
            Time,
            bus.Endpoint.EndpointLogger,
            bufferSize);
    }

    public FakeStreamSource Source { get; } = new();

    public RecordGate Gate { get; } = new();

    public ObservedTimeProvider Time { get; } = new();

    public FakeDeadLetters DeadLetters { get; } = new();

    public FakeStreamEndpoint Endpoint => _bus.Endpoint;

    public StreamProcessor<FakeRecord> Processor { get; }

    public static async Task<StreamProcessorHarness> CreateAsync(
        int maxConcurrency = 4,
        long bufferSize = 64,
        StreamPosition? startFrom = null,
        Action<IServiceCollection>? configureServices = null,
        bool deadLetters = false,
        string group = "billing",
        Action<IMessageBusHostBuilder>? configureBus = null)
    {
        var bus = await FakeStreamBus.StartAsync(
            t => t.Stream(
                "orders",
                group,
                s =>
                {
                    s.StartFrom = startFrom ?? StreamPosition.Earliest;
                    s.MaxConcurrency = maxConcurrency;
                    s.DeadLettersOnFailure = deadLetters;
                    s.ConsumerIdentities.Add(typeof(HarnessHandler));
                }),
            b =>
            {
                b.AddEventHandler<HarnessHandler>();
                configureBus?.Invoke(b);
            },
            configureServices);

        return new StreamProcessorHarness(bus, bufferSize);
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
            await StartAsync(partition);
        }
    }

    /// <summary>
    /// Waits for the pending lookup of a partition and applies it.
    /// </summary>
    public async Task StartAsync(int partition)
    {
        var assignment = Processor.GetAssignment(partition)!;

        if (assignment.Start is { } start)
        {
            await start.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        }

        Processor.Tick();
    }

    /// <summary>
    /// Reads records that each take one byte of the buffer.
    /// </summary>
    public void Receive(int partition, params long[] offsets)
    {
        foreach (var offset in offsets)
        {
            ReceiveSized(partition, offset, size: 1);
        }
    }

    public void ReceiveSized(int partition, long offset, int size)
        => Processor.Receive(partition, offset, new FakeRecord(partition, offset, []), size, timestamp: null);

    /// <summary>
    /// The problems that the processor reports, under the name 'orders'.
    /// </summary>
    public IReadOnlyList<MessageBusHealthFailure> CheckHealth()
    {
        var context = new MessageBusHealthContext();
        Processor.CheckHealth(context, "orders");

        return context.Failures;
    }

    /// <summary>
    /// Lets time pass while the stream is polled.
    /// </summary>
    public void Advance(TimeSpan time)
    {
        Time.Advance(time);
        Processor.Tick();
    }

    /// <summary>
    /// Waits until the record at the offset before is finished.
    /// </summary>
    public Task WaitForPositionAsync(int partition, long position)
        => WaitUntilAsync(() => Processor.GetAssignment(partition)!.Finished == position);

    /// <summary>
    /// Lets the commit interval pass.
    /// </summary>
    public void CommitInterval()
    {
        Time.Advance(TimeSpan.FromSeconds(5));
        Processor.Tick();
    }

    public static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(Timeout);

        while (!condition())
        {
            await Task.Delay(5, timeout.Token);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Processor.Complete();
        await _bus.DisposeAsync();
    }

    public sealed record HarnessEvent;

    public sealed class HarnessHandler : IEventHandler<HarnessEvent>
    {
        public ValueTask HandleAsync(HarnessEvent message, CancellationToken cancellationToken) => default;
    }
}
