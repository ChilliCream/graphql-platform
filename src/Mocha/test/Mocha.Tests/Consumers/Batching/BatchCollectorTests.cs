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
    public async Task Add_Should_CountOnlyLiveEntries_When_ReceiveWasCancelled()
    {
        // arrange
        using var retired = new CancellationTokenSource();
        using var active = new CancellationTokenSource();
        var dispatched = new BatchRecorder<TestEvent>();
        await using var collector = CreateCollector(dispatched, opts => opts.MaxBatchSize = 10, new FakeTimeProvider());
        var cancelled = new List<BufferedEntry<TestEvent>>();
        for (var i = 0; i < 6; i++)
        {
            cancelled.Add(await collector.Add(new StubConsumeContext(new TestEvent { Id = $"old-{i}" })
            {
                CancellationToken = retired.Token
            }));
        }

        // act
        retired.Cancel();
        for (var i = 0; i < 10; i++)
        {
            await collector.Add(new StubConsumeContext(new TestEvent { Id = $"live-{i}" })
            {
                CancellationToken = active.Token
            });
            if (i == 3)
            {
                Assert.Empty(dispatched.Batches);
                Assert.True(cancelled.All(entry => entry.Task.IsCanceled));
            }
        }

        // assert
        var batch = dispatched.Single();
        Assert.Equal(BatchCompletionMode.Size, batch.CompletionMode);
        Assert.Equal(Enumerable.Range(0, 10).Select(i => $"live-{i}"), batch.Select(message => message.Id));
    }

    [Fact]
    public async Task Add_Should_DispatchOnlyLiveEntries_When_MixedBufferTimesOut()
    {
        // arrange
        using var retired = new CancellationTokenSource();
        var time = new FakeTimeProvider();
        var timeout = TimeSpan.FromSeconds(2);
        var dispatched = new BatchRecorder<TestEvent>();
        await using var collector = CreateCollector(dispatched, opts => opts.BatchTimeout = timeout, time);
        var cancelled = await collector.Add(new StubConsumeContext(new TestEvent { Id = "old" })
        {
            CancellationToken = retired.Token
        });
        await collector.Add(CreateContext("live"));

        // act
        retired.Cancel();
        time.Advance(timeout);

        // assert
        Assert.True(await dispatched.WaitAsync(s_timeout));
        var batch = dispatched.Single();
        Assert.Equal(BatchCompletionMode.Time, batch.CompletionMode);
        Assert.Equal(["live"], batch.Select(message => message.Id));
        Assert.True(cancelled.Task.IsCanceled);
    }

    [Theory]
    [InlineData("success")]
    [InlineData("receives cancelled")]
    [InlineData("processor cancelled")]
    public async Task ProcessAsync_Should_RetryLiveEntriesInOrder_When_OneReceiveInterruptsHandler(string outcome)
    {
        // arrange
        using var firstReceive = new CancellationTokenSource();
        using var otherReceives = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retried = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string>();
        var handler = new CallbackBatchHandler(async (batch, token) =>
        {
            token.ThrowIfCancellationRequested();
            calls.Add($"{batch.CompletionMode}:{string.Join(",", batch.Select(message => message.Id))}");
            if (batch[0].Id == "old")
            {
                started.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            else if (batch[0].Id == "live-1")
            {
                retried.SetResult();
                if (outcome != "success")
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
            }
        });
        var services = new ServiceCollection();
        services.AddMessageBus().AddInMemory().AddBatchHandler<CallbackBatchHandler>(opts => opts.MaxBatchSize = 3);
        services.AddSingleton(handler);
        services.AddSingleton<TimeProvider>(new FakeTimeProvider());
        await using var provider = services.BuildServiceProvider();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        var consumer = runtime.Consumers.OfType<BatchConsumer<CallbackBatchHandler, TestEvent>>().Single();
        var endpoint = runtime.Router.GetInboundByConsumer(consumer).Single().Endpoint!;

        var testToken = TestContext.Current.CancellationToken;

        Task Receive(string id, CancellationToken token)
        {
            var context = new ReceiveContext
            {
                Endpoint = endpoint,
                Transport = endpoint.Transport,
                Runtime = runtime,
                CancellationToken = token
            };
            context.Features.Configure<MessageParsingFeature>(feature => feature.Message = new TestEvent { Id = id });
            return consumer.ProcessAsync(context).AsTask();
        }

        // act
        var old = Receive("old", firstReceive.Token);
        var live = new[] { Receive("live-1", otherReceives.Token), Receive("live-2", otherReceives.Token) };
        await started.Task.WaitAsync(s_timeout, testToken);
        var queued = new[] { Receive("next-1", testToken), Receive("next-2", testToken), Receive("next-3", testToken) };
        firstReceive.Cancel();

        // assert
        Assert.Same(retried.Task, await Task.WhenAny(retried.Task, live[0]).WaitAsync(s_timeout, testToken));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => old.WaitAsync(s_timeout, testToken));
        var expected = new List<string> { "Size:old,live-1,live-2", "Size:live-1,live-2" };
        if (outcome == "processor cancelled")
        {
            await runtime.DisposeAsync().AsTask().WaitAsync(s_timeout, testToken);
            live = [.. live, .. queued];
        }
        else
        {
            if (outcome == "receives cancelled")
            {
                otherReceives.Cancel();
            }

            await Task.WhenAll(queued).WaitAsync(s_timeout, testToken);
            expected.Add("Size:next-1,next-2,next-3");
        }

        if (outcome == "success")
        {
            await Task.WhenAll(live).WaitAsync(s_timeout, testToken);
        }
        else
        {
            await Task.WhenAll(live).WaitAsync(s_timeout, testToken)
                .ConfigureAwait(
                    ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            Assert.True(live.All(task => task.IsCanceled));
        }

        Assert.Equal(expected, calls);
    }

    [Fact]
    public async Task ProcessAsync_Should_RetryLiveEntries_When_HandlerObservesDerivedCancellationToken()
    {
        // arrange
        using var retired = new CancellationTokenSource();
        var testToken = TestContext.Current.CancellationToken;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string[]>();
        var handler = new CallbackBatchHandler(async (batch, token) =>
        {
            calls.Add(batch.Select(message => message.Id).ToArray());
            if (batch[0].Id == "old")
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, testToken);
                started.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, linked.Token);
            }
        });
        await using var provider = CreateBatchConsumerProvider(handler);
        var receive = CreateBatchReceiver(provider);

        // act
        var old = receive("old", retired.Token);
        var live = receive("live", testToken);
        await started.Task.WaitAsync(s_timeout, testToken);
        var next = Task.WhenAll(receive("next-1", testToken), receive("next-2", testToken));
        retired.Cancel();

        // assert
        await Task.WhenAll(live, next).WaitAsync(s_timeout, testToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => old.WaitAsync(s_timeout, testToken));
        Assert.Equal<string[]>([["old", "live"], ["live"], ["next-1", "next-2"]], calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessAsync_Should_PreserveSuccessfulReceives_When_BatchScopeDisposalThrows(bool cancel)
    {
        // arrange
        using var firstReceive = new CancellationTokenSource();
        var testToken = TestContext.Current.CancellationToken;
        var calls = new List<string[]>();
        var handler = new CallbackBatchHandler((batch, _) =>
        {
            calls.Add(batch.Select(message => message.Id).ToArray());
            return ValueTask.CompletedTask;
        });
        var disposals = 0;
        await using var provider = CreateBatchConsumerProvider(handler, builder =>
        {
            builder.Services.AddScoped<BatchScopeCleanup>();
            builder.UseConsume(new ConsumerMiddlewareConfiguration((_, next) => context =>
            {
                if (((IBatchConsumeContext<TestEvent>)context).Message[0].Id == "first")
                {
                    var token = context.CancellationToken;
                    context.Services.GetRequiredService<BatchScopeCleanup>().OnDispose = () =>
                    {
                        disposals++;
                        if (cancel)
                        {
                            firstReceive.Cancel();
                            token.ThrowIfCancellationRequested();
                        }

                        return ValueTask.FromException(new InvalidOperationException("Batch scope disposal failed."));
                    };
                }

                return next(context);
            }, "CaptureBatchScope"), before: "Retry");
        });
        var receive = CreateBatchReceiver(provider);

        // act
        var first = receive("first", firstReceive.Token);
        var second = receive("second", testToken);
        var next = Task.WhenAll(receive("next-1", testToken), receive("next-2", testToken));

        // assert
        await Task.WhenAll(first, second, next).WaitAsync(s_timeout, testToken);
        Assert.Equal(1, disposals);
        Assert.Equal(cancel, firstReceive.IsCancellationRequested);
        Assert.Equal<string[]>([["first", "second"], ["next-1", "next-2"]], calls);
    }

    private static ServiceProvider CreateBatchConsumerProvider(
        CallbackBatchHandler handler,
        Action<IMessageBusHostBuilder>? configure = null)
    {
        var services = new ServiceCollection();
        var builder = services.AddMessageBus().AddInMemory();
        builder.AddBatchHandler<CallbackBatchHandler>(opts => opts.MaxBatchSize = 2);
        services.AddSingleton(handler);
        services.AddSingleton<TimeProvider>(new FakeTimeProvider());
        configure?.Invoke(builder);
        return services.BuildServiceProvider();
    }

    private static Func<string, CancellationToken, Task> CreateBatchReceiver(ServiceProvider provider)
    {
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        var consumer = runtime.Consumers.OfType<BatchConsumer<CallbackBatchHandler, TestEvent>>().Single();
        var endpoint = runtime.Router.GetInboundByConsumer(consumer).Single().Endpoint!;
        return (id, token) =>
        {
            var context = new ReceiveContext
            {
                Endpoint = endpoint,
                Transport = endpoint.Transport,
                Runtime = runtime,
                CancellationToken = token
            };
            context.Features.Configure<MessageParsingFeature>(feature => feature.Message = new TestEvent { Id = id });
            return consumer.ProcessAsync(context).AsTask();
        };
    }

    private sealed class BatchScopeCleanup : IAsyncDisposable
    {
        public Func<ValueTask> OnDispose { get; set; } = null!;

        public ValueTask DisposeAsync() => OnDispose();
    }

    private sealed class CallbackBatchHandler(Func<IMessageBatch<TestEvent>, CancellationToken, ValueTask> callback)
        : IBatchEventHandler<TestEvent>
    {
        public ValueTask HandleAsync(IMessageBatch<TestEvent> batch, CancellationToken cancellationToken)
            => callback(batch, cancellationToken);
    }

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

        return new BatchCollector<TestEvent>(options, onBatch, timeProvider ?? TimeProvider.System);
    }

    private static async Task AddEntries(BatchCollector<TestEvent> collector, int count)
    {
        for (var i = 0; i < count; i++)
        {
            await collector.Add(CreateContext($"msg-{i}"));
        }
    }

    private static StubConsumeContext CreateContext(string id) => new(new TestEvent { Id = id }, id);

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

    /// <summary>
    /// Thread-safe recorder for batch dispatches.
    /// </summary>
    private sealed class BatchRecorder<TEvent>
    {
        private readonly SemaphoreSlim _semaphore = new(0);
#if NET9_0_OR_GREATER
        private readonly Lock _sync = new();
#else
        private readonly object _sync = new();
#endif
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
