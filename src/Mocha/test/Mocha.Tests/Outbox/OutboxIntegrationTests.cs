using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;
using Mocha.Outbox;
using Mocha.Transport.InMemory;

namespace Mocha.Tests.Outbox;

public sealed class OutboxIntegrationTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(10);

    // ──────────────────────────────────────────────────────────────────────
    // Test 1: Outbox captures a published message
    // ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Outbox_Should_CaptureMessage_When_EventPublished()
    {
        // arrange
        var outbox = new InMemoryMessageOutbox();
        await using var provider = await CreateBusWithOutboxAsync(outbox, _ => { });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new OutboxTestEvent { Payload = "capture-me" }, CancellationToken.None);

        // assert - message captured by outbox, not delivered to transport
        await WaitUntilAsync(() => !outbox.Envelopes.IsEmpty, s_timeout);
        Assert.Single(outbox.Envelopes);
    }

    // ──────────────────────────────────────────────────────────────────────
    // Test 2: Outbox captures multiple published messages
    // ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Outbox_Should_CaptureMultipleMessages_When_MultipleEventsPublished()
    {
        // arrange
        var outbox = new InMemoryMessageOutbox();
        await using var provider = await CreateBusWithOutboxAsync(outbox, _ => { });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new OutboxTestEvent { Payload = "first" }, CancellationToken.None);
        await bus.PublishAsync(new OutboxTestEvent { Payload = "second" }, CancellationToken.None);
        await bus.PublishAsync(new OutboxTestEvent { Payload = "third" }, CancellationToken.None);

        // assert - all three captured
        await WaitUntilAsync(() => outbox.Envelopes.Count >= 3, s_timeout);
        Assert.Equal(3, outbox.Envelopes.Count);
    }

    // ──────────────────────────────────────────────────────────────────────
    // Test 3: Outbox yields when a dispatch target is already set
    // ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Outbox_Should_YieldToExistingTarget_When_TargetSetBeforeOutbox()
    {
        // arrange
        var outbox = new InMemoryMessageOutbox();
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusWithOutboxAsync(
            outbox,
            b =>
            {
                b.Services.AddSingleton(recorder);
                b.AddEventHandler<OutboxTestEventHandler>();
            });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act - publish with a header that makes a middleware before the outbox send directly to the transport
        await bus.PublishAsync(
            new OutboxTestEvent { Payload = "skip-me" },
            new PublishOptions { Headers = new Dictionary<string, object?> { ["x-send-direct"] = "true" } },
            CancellationToken.None);

        // Also publish a normal one that should go to outbox
        await bus.PublishAsync(new OutboxTestEvent { Payload = "capture-me" }, CancellationToken.None);

        // assert - only one message captured (the one without the header), the other one
        // was delivered to handler
        Assert.True(await recorder.WaitAsync(s_timeout), "Directly sent message should have been delivered to handler");
        await WaitUntilAsync(() => !outbox.Envelopes.IsEmpty, s_timeout);

        Assert.Single(outbox.Envelopes);
        Assert.Single(recorder.Messages);
    }

    // ──────────────────────────────────────────────────────────────────────
    // Test 4: Outbox signal is invoked when message persisted
    // ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Outbox_Should_SignalWorker_When_MessagePersisted()
    {
        // arrange
        var signal = new TestOutboxSignal();
        var outbox = new InMemoryMessageOutbox(signal);
        await using var provider = await CreateBusWithOutboxAsync(
            outbox,
            b =>
            {
                // Replace the default signal with our test signal
                b.Services.AddSingleton<IOutboxSignal>(signal);
            });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new OutboxTestEvent { Payload = "signal-test" }, CancellationToken.None);

        // assert - signal was set after persist
        await WaitUntilAsync(() => signal.SignalCount > 0, s_timeout);
        Assert.True(signal.SignalCount >= 1, "Signal should have been set at least once");
    }

    [Fact]
    public async Task Outbox_Should_UseBatchIdAsCausation_When_PublishedFromBatchHandler()
    {
        // arrange
        var outbox = new InMemoryMessageOutbox();
        var recorder = new BatchOutboxRecorder();
        await using var provider = await CreateBusWithOutboxAsync(
            outbox,
            b =>
            {
                b.Services.AddSingleton(recorder);
                b.AddBatchHandler<OutboxBatchPublishingHandler>(opts =>
                {
                    opts.MaxBatchSize = 2;
                    opts.BatchTimeout = TimeSpan.FromSeconds(5);
                });
            },
            t => t.Endpoint("batch-ep").Handler<OutboxBatchPublishingHandler>().MaxConcurrency(2));

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var inputOptions = new PublishOptions
        {
            Headers = new Dictionary<string, object?> { ["x-send-direct"] = "true" }
        };

        // act
        await bus.PublishAsync(new OutboxBatchInputEvent { Payload = "batch-1" }, inputOptions, CancellationToken.None);
        await bus.PublishAsync(new OutboxBatchInputEvent { Payload = "batch-2" }, inputOptions, CancellationToken.None);

        // assert
        Assert.True(await recorder.WaitAsync(s_timeout), "Batch handler did not publish from the batch");
        await WaitUntilAsync(() => !outbox.Envelopes.IsEmpty, s_timeout);

        var envelope = Assert.Single(outbox.Envelopes);
        Assert.NotNull(recorder.BatchId);
        Assert.Equal(2, recorder.BatchCount);
        Assert.Equal(recorder.BatchId, envelope.CausationId);
    }

    // ══════════════════════════════════════════════════════════════════════
    // Helpers
    // ══════════════════════════════════════════════════════════════════════

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        while (!condition())
        {
            await Task.Delay(50, cts.Token);
        }
    }

    [Fact]
    public async Task PublishAsync_Should_PersistToCarriedOutbox_When_DispatchCarriesOutbox()
    {
        // arrange
        var registered = new InMemoryMessageOutbox();
        var carried = new InMemoryMessageOutbox();
        await using var provider = await CreateBusWithOutboxAsync(registered, _ => { });
        using var scope = provider.CreateScope();
        var bus = (DefaultMessageBus)scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(
            new OutboxTestEvent { Payload = "carried" },
            carried,
            static (context, outbox) => context.Features.Set<IMessageOutbox>(outbox),
            CancellationToken.None);

        // assert
        Assert.Single(carried.Envelopes);
        Assert.Empty(registered.Envelopes);
    }

    [Fact]
    public async Task PublishAsync_Should_PersistToRegisteredOutbox_When_PreviousDispatchCarriedOutbox()
    {
        // arrange
        var registered = new InMemoryMessageOutbox();
        var carried = new InMemoryMessageOutbox();
        await using var provider = await CreateBusWithOutboxAsync(registered, _ => { });
        using var scope = provider.CreateScope();
        var bus = (DefaultMessageBus)scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(
            new OutboxTestEvent { Payload = "carried" },
            carried,
            static (context, outbox) => context.Features.Set<IMessageOutbox>(outbox),
            CancellationToken.None);

        // act
        await bus.PublishAsync(new OutboxTestEvent { Payload = "ordinary" }, CancellationToken.None);

        // assert
        Assert.Single(carried.Envelopes);
        Assert.Single(registered.Envelopes);
    }

    [Fact]
    public async Task PublishAsync_Should_SetOrderingKeyHeader_When_KeyIsConfiguredOrPassed()
    {
        // arrange
        var outbox = new InMemoryMessageOutbox();
        await using var provider = await CreateBusWithOutboxAsync(
            outbox,
            static builder => builder.AddMessage<OutboxTestEvent>(m => m
                .UseOutboxOrderingKey<OutboxTestEvent>(e => e.Payload == "none" ? null : $"type:{e.Payload}")));
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var options = new PublishOptions { Headers = new() { ["x-ordering-key"] = "header" } };

        // act
        await bus.PublishAsync(new OutboxTestEvent { Payload = "1" }, CancellationToken.None);
        await bus.PublishAsync(new OutboxTestEvent { Payload = "2" }, options, CancellationToken.None);
        await bus.PublishAsync(new OutboxTestEvent { Payload = "none" }, CancellationToken.None);
        await bus.PublishAsync(new OutboxBatchInputEvent { Payload = "3" }, options, CancellationToken.None);

        // assert
        Assert.Equal(
            ["type:1", "type:2", null, "header"],
            outbox.Headers.Select(h => h.Get(MessageHeaders.OrderingKey)));
    }

    [Fact]
    public async Task PublishAsync_Should_StoreNothing_When_ATombstoneGoesToAQueueTransport()
    {
        // arrange
        var outbox = new InMemoryMessageOutbox();
        await using var provider = await CreateBusWithOutboxAsync(outbox, static _ => { });
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await Assert.ThrowsAsync<NotSupportedException>(
            async () => await bus.PublishAsync(new Tombstone<OutboxTestEvent>("a"), CancellationToken.None));

        // assert
        Assert.Empty(outbox.Envelopes);
    }

    [Theory]
    [InlineData("x-ordering-key")]
    [InlineData("partition-key")]
    public async Task Reply_Should_NotInheritKey_When_RequestHasKeyHeader(string keyHeader)
    {
        // arrange
        var outbox = new InMemoryMessageOutbox();
        await using var provider = await CreateBusWithOutboxAsync(
            outbox,
            static builder => builder.AddRequestHandler<OutboxTestRequestHandler>());
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var options = new SendOptions
        {
            Headers = new() { [keyHeader] = "request", ["x-tenant"] = "a" }
        };
        using var cancellation = new CancellationTokenSource();

        // act
        // The outbox keeps the reply, so the request does not complete.
        var request = bus.RequestAsync(new OutboxTestRequest(), options, cancellation.Token).AsTask();
        await WaitUntilAsync(() => !outbox.Headers.IsEmpty, s_timeout);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);

        // assert
        var reply = Assert.Single(outbox.Headers);
        Assert.Equal("a", reply.GetValue("x-tenant"));
        Assert.False(reply.ContainsKey(keyHeader));
    }

    private static ValueTask SendToTransportAsync(IDispatchContext context)
        => context.Endpoint.DispatchInternalAsync(context);

    private static async Task<ServiceProvider> CreateBusWithOutboxAsync(
        InMemoryMessageOutbox outbox,
        Action<IMessageBusHostBuilder> configure)
        => await CreateBusWithOutboxAsync(outbox, configure, configureTransport: null);

    private static async Task<ServiceProvider> CreateBusWithOutboxAsync(
        InMemoryMessageOutbox outbox,
        Action<IMessageBusHostBuilder> configure,
        Action<IInMemoryMessagingTransportDescriptor>? configureTransport)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IMessageOutbox>(outbox);

        var builder = services.AddMessageBus();
        builder.UseOutboxCore();

        // Add a middleware before outbox that sends directly to the transport when the header is set
        builder.ConfigureMessageBus(h =>
            h.UseDispatch(
                new DispatchMiddlewareConfiguration(
                    static (_, next) =>
                        ctx =>
                        {
                            if (ctx.Headers.TryGetValue("x-send-direct", out var val) && val is "true")
                            {
                                ctx.Features.GetOrSet<DispatchTargetFeature>().Target = SendToTransportAsync;
                            }
                            return next(ctx);
                        },
                    "SendDirectCheck"),
                before: "Outbox")
        );

        configure(builder);
        if (configureTransport is null)
        {
            builder.AddInMemory();
        }
        else
        {
            builder.AddInMemory(configureTransport);
        }

        var provider = services.BuildServiceProvider();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(CancellationToken.None);
        return provider;
    }

    // ══════════════════════════════════════════════════════════════════════
    // Test types
    // ══════════════════════════════════════════════════════════════════════

    public sealed class OutboxTestEvent
    {
        public required string Payload { get; init; }
    }

    public sealed class OutboxBatchInputEvent
    {
        public required string Payload { get; init; }
    }

    public sealed record OutboxTestRequest : IEventRequest<OutboxTestResponse>;

    public sealed record OutboxTestResponse;

    public sealed class OutboxTestRequestHandler : IEventRequestHandler<OutboxTestRequest, OutboxTestResponse>
    {
        public ValueTask<OutboxTestResponse> HandleAsync(
            OutboxTestRequest request,
            CancellationToken cancellationToken)
            => new(new OutboxTestResponse());
    }

    public sealed class OutboxTestEventHandler(MessageRecorder recorder) : IEventHandler<OutboxTestEvent>
    {
        public ValueTask HandleAsync(OutboxTestEvent message, CancellationToken cancellationToken)
        {
            recorder.Record(message);
            return default;
        }
    }

    public sealed class OutboxBatchPublishingHandler(
        IMessageBus bus,
        ConsumeContextAccessor accessor,
        BatchOutboxRecorder recorder)
        : IBatchEventHandler<OutboxBatchInputEvent>
    {
        public async ValueTask HandleAsync(IMessageBatch<OutboxBatchInputEvent> batch, CancellationToken cancellationToken)
        {
            if (accessor.Context is not IBatchConsumeContext batchContext)
            {
                throw new InvalidOperationException("Expected an ambient batch consume context.");
            }

            await bus.PublishAsync(new OutboxTestEvent { Payload = "from-batch" }, cancellationToken);
            recorder.Record(batchContext.BatchId, batch.Count);
        }
    }

    public sealed class BatchOutboxRecorder
    {
        private readonly SemaphoreSlim _semaphore = new(0);

        public string? BatchId { get; private set; }

        public int BatchCount { get; private set; }

        public void Record(string batchId, int batchCount)
        {
            BatchId = batchId;
            BatchCount = batchCount;
            _semaphore.Release();
        }

        public async Task<bool> WaitAsync(TimeSpan timeout)
        {
            return await _semaphore.WaitAsync(timeout);
        }
    }

    /// <summary>
    /// In-memory outbox that stores envelopes for test assertions.
    /// Optionally signals an <see cref="IOutboxSignal"/> on persist,
    /// mirroring what a production outbox implementation would do.
    /// </summary>
    public sealed class InMemoryMessageOutbox(IOutboxSignal? signal = null) : IMessageOutbox
    {
        public ConcurrentBag<MessageEnvelope> Envelopes { get; } = [];

        /// <summary>
        /// The headers of every envelope in the order they were persisted, copied before the dispatch ends.
        /// </summary>
        public ConcurrentQueue<IHeaders> Headers { get; } = new();

        public ValueTask PersistAsync(MessageEnvelope envelope, CancellationToken cancellationToken)
        {
            Headers.Enqueue(new Headers(envelope.Headers ?? Mocha.Headers.Empty()));
            Envelopes.Add(envelope);
            signal?.Set();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// Test signal that records how many times it was set.
    /// </summary>
    public sealed class TestOutboxSignal : IOutboxSignal
    {
        private int _signalCount;

        public int SignalCount => _signalCount;

        public void Set() => Interlocked.Increment(ref _signalCount);

        public Task WaitAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
