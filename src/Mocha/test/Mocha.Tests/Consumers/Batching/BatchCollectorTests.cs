using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Features;
using Mocha.Middlewares;
using Mocha.Transport.InMemory;

namespace Mocha.Tests.Consumers.Batching;

public sealed class BatchCollectorTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Add_Should_DispatchBatch_When_MaxBatchSizeReached()
    {
        // arrange
        var dispatched = new BatchRecorder<TestEvent>();
        await using var collector = CreateCollector(dispatched, opts => opts.MaxBatchSize = 3);

        // act
        await AddEntries(collector, 3);

        // assert
        Assert.True(await dispatched.WaitAsync(s_timeout), "Batch was not dispatched when MaxBatchSize reached");

        var batch = dispatched.Single();
        Assert.Equal(3, batch.Count);
        Assert.Equal(BatchCompletionMode.Size, batch.CompletionMode);
    }

    [Fact]
    public async Task Add_Should_DispatchBatch_When_TimerFires()
    {
        // arrange
        var fakeTime = new FakeTimeProvider();
        var dispatched = new BatchRecorder<TestEvent>();
        var timeout = TimeSpan.FromSeconds(2);
        await using var collector = CreateCollector(
            dispatched,
            opts =>
            {
                opts.MaxBatchSize = 100;
                opts.BatchTimeout = timeout;
            },
            timeProvider: fakeTime);

        // act - add 1 message (below max size), advance time past timeout
        await AddEntries(collector, 1);
        fakeTime.Advance(timeout.Add(TimeSpan.FromMilliseconds(10)));

        // assert
        Assert.True(await dispatched.WaitAsync(s_timeout), "Batch was not dispatched when timer fired");

        var batch = dispatched.Single();
        Assert.Single(batch);
        Assert.Equal(BatchCompletionMode.Time, batch.CompletionMode);
    }

    [Fact]
    public async Task Add_Should_DispatchBatch_When_ClockReachesLongestBatchTimeout()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var dispatched = new BatchRecorder<TestEvent>();
        var timeout = TimeSpan.FromMilliseconds(4_294_967_294);
        await using var collector = CreateCollector(
            dispatched,
            opts => opts.BatchTimeout = timeout,
            timeProvider: clock);
        await AddEntries(collector, 1);

        // act
        clock.Advance(timeout);

        // assert
        var wasDispatched = await dispatched.WaitAsync(s_timeout);
        Assert.True(wasDispatched, "Batch was not dispatched when timer fired");
        Assert.Equal(BatchCompletionMode.Time, dispatched.Single().CompletionMode);
    }

    [Fact]
    public async Task TryRemove_Should_ExcludeEntryFromBatch_When_EntryIsBuffered()
    {
        // arrange
        var dispatched = new BatchRecorder<TestEvent>();
        await using var collector = CreateCollector(dispatched, opts => opts.MaxBatchSize = 2);
        var removed = await collector.Add(CreateContext("removed"));

        // act
        var wasRemoved = collector.TryRemove(removed);
        await AddEntries(collector, 2);

        // assert
        Assert.True(wasRemoved);
        Assert.True(await dispatched.WaitAsync(s_timeout), "Batch was not dispatched when MaxBatchSize reached");
        Assert.Equal(["msg-0", "msg-1"], dispatched.Single().Select(e => e.Id));
    }

    [Fact]
    public async Task TryRemove_Should_ReturnFalse_When_EntryWasDispatched()
    {
        // arrange
        var dispatched = new BatchRecorder<TestEvent>();
        await using var collector = CreateCollector(dispatched, opts => opts.MaxBatchSize = 1);
        var entry = await collector.Add(CreateContext("dispatched"));

        // act
        var wasRemoved = collector.TryRemove(entry);

        // assert
        Assert.False(wasRemoved);
        Assert.Single(dispatched.Single());
    }

    [Fact]
    public async Task Add_Should_LeaveOutCancelledEntry_When_BufferReachesMaxBatchSize()
    {
        // arrange
        var dispatched = new BatchRecorder<TestEvent>();
        await using var collector = CreateCollector(dispatched, opts => opts.MaxBatchSize = 3);
        using var lostChannel = new CancellationTokenSource();
        var cancelled = await collector.Add(
            CreateCancellableContext("cancelled", lostChannel.Token));
        await lostChannel.CancelAsync();

        // act
        await AddEntries(collector, 3);

        // assert
        var wasDispatched = await dispatched.WaitAsync(s_timeout);
        Assert.True(wasDispatched, "Batch was not dispatched when MaxBatchSize reached");
        Assert.Equal(["msg-0", "msg-1", "msg-2"], dispatched.Single().Select(e => e.Id));
        Assert.True(cancelled.Task.IsCanceled);
    }

    [Fact]
    public async Task Add_Should_KeepOriginalDeadline_When_NewEntryIsAlreadyCancelled()
    {
        // arrange
        var fakeTime = new FakeTimeProvider();
        var dispatched = new BatchRecorder<TestEvent>();
        await using var collector = CreateCollector(
            dispatched,
            opts =>
            {
                opts.MaxBatchSize = 2;
                opts.BatchTimeout = TimeSpan.FromSeconds(10);
            },
            timeProvider: fakeTime);
        await collector.Add(CreateContext("live"));
        fakeTime.Advance(TimeSpan.FromSeconds(9));

        // act
        var cancelled = await collector.Add(
            CreateCancellableContext("cancelled", new CancellationToken(canceled: true)));
        fakeTime.Advance(TimeSpan.FromSeconds(1));

        // assert
        Assert.True(cancelled.Task.IsCanceled);
        Assert.True(await dispatched.WaitAsync(s_timeout), "Batch missed its original deadline");
        var batch = dispatched.Single();
        Assert.Equal(BatchCompletionMode.Time, batch.CompletionMode);
        Assert.Equal(["live"], batch.Select(e => e.Id));
    }

    [Fact]
    public async Task Add_Should_LeaveOutCancelledEntry_When_TimerFires()
    {
        // arrange
        var fakeTime = new FakeTimeProvider();
        var dispatched = new BatchRecorder<TestEvent>();
        var timeout = TimeSpan.FromSeconds(2);
        await using var collector = CreateCollector(
            dispatched,
            opts =>
            {
                opts.MaxBatchSize = 100;
                opts.BatchTimeout = timeout;
            },
            timeProvider: fakeTime);
        using var lostChannel = new CancellationTokenSource();
        var cancelled = await collector.Add(
            CreateCancellableContext("cancelled", lostChannel.Token));
        await AddEntries(collector, 1);
        await lostChannel.CancelAsync();

        // act
        fakeTime.Advance(timeout.Add(TimeSpan.FromMilliseconds(10)));

        // assert
        var wasDispatched = await dispatched.WaitAsync(s_timeout);
        Assert.True(wasDispatched, "Batch was not dispatched when timer fired");
        Assert.Equal(["msg-0"], dispatched.Single().Select(e => e.Id));
        Assert.True(cancelled.Task.IsCanceled);
    }

    [Fact]
    public async Task DisposeAsync_Should_FlushRemaining_When_BufferHasMessages()
    {
        // arrange
        var dispatched = new BatchRecorder<TestEvent>();
        var collector = CreateCollector(dispatched, opts => opts.MaxBatchSize = 100);

        await AddEntries(collector, 5);

        // act
        await collector.DisposeAsync();

        // assert
        Assert.True(await dispatched.WaitAsync(s_timeout), "Remaining buffer was not flushed on dispose");

        var batch = dispatched.Single();
        Assert.Equal(5, batch.Count);
        Assert.Equal(BatchCompletionMode.Forced, batch.CompletionMode);
    }

    [Fact]
    public async Task Add_Should_Throw_When_CollectorDisposed()
    {
        // arrange
        var dispatched = new BatchRecorder<TestEvent>();
        var collector = CreateCollector(dispatched, opts => opts.MaxBatchSize = 100);

        await collector.DisposeAsync();

        // act & assert
        await Assert.ThrowsAsync<ObjectDisposedException>(() => collector.Add(CreateContext("x")).AsTask());
    }

    [Fact]
    public async Task Add_Should_DispatchMultipleBatches_When_MoreThanMaxSizeAdded()
    {
        // arrange
        var dispatched = new BatchRecorder<TestEvent>();
        await using var collector = CreateCollector(dispatched, opts => opts.MaxBatchSize = 3);

        // act - add 7 entries: expect 2 full batches (3 + 3) and 1 remaining
        await AddEntries(collector, 7);

        // wait for the two size-triggered batches
        Assert.True(await dispatched.WaitAsync(s_timeout, expectedCount: 2));

        // dispose to flush the remaining 1
        await collector.DisposeAsync();

        // wait for 1 more batch (the forced flush)
        Assert.True(await dispatched.WaitAsync(s_timeout, expectedCount: 1));

        // assert
        Assert.Equal(3, dispatched.Batches.Count);

        var sizes = dispatched.Batches.Select(b => b.Count).OrderByDescending(s => s).ToList();
        Assert.Equal([3, 3, 1], sizes);
    }

    [Fact]
    public async Task Add_Should_BeThreadSafe_When_CalledConcurrently()
    {
        // arrange
        var dispatched = new BatchRecorder<TestEvent>();
        const int batchSize = 10;
        const int totalMessages = 100;
        await using var collector = CreateCollector(dispatched, opts => opts.MaxBatchSize = batchSize);

        // act - add messages concurrently from multiple threads
        var tasks = Enumerable
            .Range(0, totalMessages)
            .Select(i => Task.Run(async () => await collector.Add(CreateContext($"msg-{i}"))))
            .ToArray();

        await Task.WhenAll(tasks);

        // wait for all full batches (100/10 = 10 batches)
        Assert.True(
            await dispatched.WaitAsync(s_timeout, expectedCount: totalMessages / batchSize),
            "Not all batches were dispatched under concurrent load");

        // assert - total messages across all batches should equal totalMessages
        var totalDispatched = dispatched.Batches.Sum(b => b.Count);
        Assert.Equal(totalMessages, totalDispatched);
    }

    [Fact]
    public async Task Add_Should_DispatchTwoFullBatches_When_ConcurrentProducersSendDoubleMaxSize()
    {
        // arrange
        var dispatched = new BatchRecorder<TestEvent>();
        const int batchSize = 5;
        const int totalMessages = batchSize * 2;
        await using var collector = CreateCollector(dispatched, opts => opts.MaxBatchSize = batchSize);

        // act - add 2×MaxBatchSize messages concurrently
        var tasks = Enumerable
            .Range(0, totalMessages)
            .Select(_ => Task.Run(async () => await collector.Add(CreateContext("x"))))
            .ToArray();

        await Task.WhenAll(tasks);

        // assert - exactly 2 batches dispatched
        Assert.True(
            await dispatched.WaitAsync(s_timeout, expectedCount: 2),
            "Expected exactly 2 batches to be dispatched");

        Assert.Equal(2, dispatched.Batches.Count);
        Assert.All(dispatched.Batches, b => Assert.Equal(batchSize, b.Count));

        // verify all entries dispatched
        var totalDispatched = dispatched.Batches.Sum(b => b.Count);
        Assert.Equal(totalMessages, totalDispatched);
    }

    [Fact]
    public async Task Add_Should_PreserveOrdering_When_MessagesAddedSequentially()
    {
        // arrange
        var dispatched = new BatchRecorder<TestEvent>();
        await using var collector = CreateCollector(dispatched, opts => opts.MaxBatchSize = 5);

        // act - add 5 messages sequentially
        for (var i = 0; i < 5; i++)
        {
            await collector.Add(CreateContext($"msg-{i}"));
        }

        // assert - batch dispatched in order
        Assert.True(await dispatched.WaitAsync(s_timeout), "Batch was not dispatched");

        var batch = dispatched.Single();
        Assert.Equal(5, batch.Count);

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal($"msg-{i}", batch[i].Id);
        }
    }

    [Fact]
    public async Task Add_Should_GiveNewBufferItsOwnDueTime_When_FirstBufferWasDispatched()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var start = clock.GetUtcNow();
        var waiting = new WaitingRecorder();
        await using var provider = CreateObservedBus(waiting);
        await using var collector = CreateWaitingCollector(provider, clock, maxBatchSize: 2);

        // act
        await collector.Add(CreateContext("first"));
        clock.Advance(TimeSpan.FromSeconds(3));
        await collector.Add(CreateContext("full"));
        clock.Advance(TimeSpan.FromSeconds(1));
        await collector.Add(CreateContext("next"));

        // assert
        Assert.Equal(
            [("first", start.AddSeconds(10)), ("next", start.AddSeconds(14))],
            waiting.Events);
    }

    [Fact]
    public async Task Add_Should_KeepDueTimeOfBuffer_When_FirstEntryWasRemoved()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var due = clock.GetUtcNow().AddSeconds(10);
        var waiting = new WaitingRecorder();
        await using var provider = CreateObservedBus(waiting);
        await using var collector = CreateWaitingCollector(provider, clock, maxBatchSize: 3);
        var first = await collector.Add(CreateContext("first"));
        await collector.Add(CreateContext("second"));
        clock.Advance(TimeSpan.FromSeconds(3));

        // act
        collector.TryRemove(first);
        await collector.Add(CreateContext("third"));

        // assert
        Assert.Equal([("first", due), ("second", due), ("third", due)], waiting.Events);
    }

    private static ServiceProvider CreateObservedBus(WaitingRecorder recorder)
        => new ServiceCollection()
            .AddMessageBus()
            .AddDiagnosticEventListener(recorder)
            .AddInMemory()
            .Services.BuildServiceProvider();

    private static BatchCollector<TestEvent> CreateWaitingCollector(
        IServiceProvider provider,
        TimeProvider timeProvider,
        int maxBatchSize)
        => new(
            new BatchOptions
            {
                MaxBatchSize = maxBatchSize,
                BatchTimeout = TimeSpan.FromSeconds(10)
            },
            static _ => ValueTask.CompletedTask,
            timeProvider,
            provider.GetRequiredService<IMessagingRuntime>().GetDeliveryObservers());

    private static BatchCollector<TestEvent> CreateCollector(
        BatchRecorder<TestEvent> recorder,
        Action<BatchOptions>? configure = null,
        TimeProvider? timeProvider = null)
    {
        return CreateCollector(
            onBatch: batch =>
            {
                recorder.Record(batch);
                return ValueTask.CompletedTask;
            },
            configure,
            timeProvider);
    }

    private static BatchCollector<TestEvent> CreateCollector(
        Func<MessageBatch<TestEvent>, ValueTask> onBatch,
        Action<BatchOptions>? configure = null,
        TimeProvider? timeProvider = null)
    {
        var options = new BatchOptions();
        configure?.Invoke(options);

        return new BatchCollector<TestEvent>(
            options,
            onBatch,
            timeProvider ?? TimeProvider.System,
            observers: null);
    }

    private static async Task AddEntries(BatchCollector<TestEvent> collector, int count)
    {
        for (var i = 0; i < count; i++)
        {
            await collector.Add(CreateContext($"msg-{i}"));
        }
    }

    private static StubConsumeContext CreateContext(string id) => new(new TestEvent { Id = id }, id);

    private static StubConsumeContext CreateCancellableContext(
        string id,
        CancellationToken cancellationToken)
        => new(new TestEvent { Id = id }, id) { CancellationToken = cancellationToken };

    public sealed class TestEvent
    {
        public required string Id { get; init; }
    }

    private sealed class StubConsumeContext(TestEvent message, string? messageId = null) : IConsumeContext<TestEvent>
    {
        public TestEvent Message => message;
        public IFeatureCollection Features { get; } = new FeatureCollection();
        public IReadOnlyHeaders Headers { get; } = new Headers();
        public MessagingTransport Transport { get; set; } = null!;
        public ReceiveEndpoint Endpoint { get; set; } = null!;
        public string? MessageId { get; set; } = messageId;
        public string? CorrelationId { get; set; }
        public string? ConversationId { get; set; }
        public string? CausationId { get; set; }
        public Uri? SourceAddress { get; set; }
        public Uri? DestinationAddress { get; set; }
        public Uri? ResponseAddress { get; set; }
        public Uri? FaultAddress { get; set; }
        public MessageContentType? ContentType { get; set; }
        public MessageType? MessageType { get; set; }
        public DateTimeOffset? SentAt { get; set; }
        public DateTimeOffset? DeliverBy { get; set; }
        public int? DeliveryCount { get; set; }
        public ReadOnlyMemory<byte> Body => ReadOnlyMemory<byte>.Empty;
        public MessageEnvelope? Envelope { get; set; }
        public IRemoteHostInfo Host { get; set; } = null!;
        public IMessagingRuntime Runtime { get; set; } = null!;
        public CancellationToken CancellationToken { get; set; }
        public IServiceProvider Services { get; set; } = null!;

        public IConsumeContext Clone(IServiceProvider services)
            => new StubConsumeContext(message, MessageId) { Services = services };
    }

    private sealed class WaitingRecorder
        : MessagingDiagnosticEventListener
        , IMessageDeliveryObserver
    {
        public List<(string?, DateTimeOffset)> Events { get; } = [];

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind is MessageDeliveryKind.BatchWaiting)
            {
                var message = (IMessageContext)delivery.Context!;
                Events.Add((message.MessageId, delivery.DueTime!.Value));
            }
        }
    }

    /// <summary>
    /// Thread-safe recorder for batch dispatches.
    /// </summary>
    private sealed class BatchRecorder<TEvent>
    {
        private readonly SemaphoreSlim _semaphore = new(0);
        private readonly Lock _sync = new();
        private readonly List<MessageBatch<TEvent>> _batches = [];

        public IReadOnlyList<MessageBatch<TEvent>> Batches
        {
            get
            {
                lock (_sync)
                {
                    return _batches.ToList();
                }
            }
        }

        public void Record(MessageBatch<TEvent> batch)
        {
            lock (_sync)
            {
                _batches.Add(batch);
            }

            _semaphore.Release();
        }

        public MessageBatch<TEvent> Single()
        {
            lock (_sync)
            {
                return Assert.Single(_batches);
            }
        }

        public async Task<bool> WaitAsync(TimeSpan timeout, int expectedCount = 1)
        {
            for (var i = 0; i < expectedCount; i++)
            {
                if (!await _semaphore.WaitAsync(timeout))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
