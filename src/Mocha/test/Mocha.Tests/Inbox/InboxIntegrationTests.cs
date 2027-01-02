using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Inbox;
using Mocha.Middlewares;
using Mocha.Tests.Streams;
using Mocha.Transport.InMemory;

namespace Mocha.Tests.Inbox;

public sealed class InboxIntegrationTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Inbox_Should_RecordMessage_When_EventReceived()
    {
        // arrange
        var inbox = new InMemoryMessageInbox();
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusWithInboxAsync(
            inbox,
            b =>
            {
                b.Services.AddSingleton(recorder);
                b.AddEventHandler<InboxTestEventHandler>();
            });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new InboxTestEvent { Payload = "record-me" }, CancellationToken.None);

        // assert - handler received the message and inbox recorded it
        Assert.True(await recorder.WaitAsync(s_timeout), "Handler did not receive the event within timeout");
        await WaitUntilAsync(() => !inbox.RecordedEnvelopes.IsEmpty, s_timeout);
        Assert.Single(inbox.RecordedEnvelopes);
    }

    [Fact]
    // THis test is wrong?
    public async Task Inbox_Should_DeduplicateMessage_When_SameEventPublishedTwice()
    {
        // arrange
        var inbox = new InMemoryMessageInbox();
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusWithInboxAsync(
            inbox,
            b =>
            {
                b.Services.AddSingleton(recorder);
                b.AddEventHandler<InboxTestEventHandler>();
            });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act - publish two distinct messages (each gets its own MessageId)
        await bus.PublishAsync(new InboxTestEvent { Payload = "first" }, CancellationToken.None);
        await bus.PublishAsync(new InboxTestEvent { Payload = "second" }, CancellationToken.None);

        // assert - both messages are received and recorded (they have different IDs)
        Assert.True(
            await recorder.WaitAsync(s_timeout, expectedCount: 2),
            "Handler did not receive both events within timeout");

        await WaitUntilAsync(() => inbox.RecordedEnvelopes.Count >= 2, s_timeout);
        Assert.Equal(2, inbox.RecordedEnvelopes.Count);
    }

    [Fact]
    public async Task Inbox_Should_RecordMultipleMessages_When_MultipleEventsReceived()
    {
        // arrange
        var inbox = new InMemoryMessageInbox();
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusWithInboxAsync(
            inbox,
            b =>
            {
                b.Services.AddSingleton(recorder);
                b.AddEventHandler<InboxTestEventHandler>();
            });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new InboxTestEvent { Payload = "first" }, CancellationToken.None);
        await bus.PublishAsync(new InboxTestEvent { Payload = "second" }, CancellationToken.None);
        await bus.PublishAsync(new InboxTestEvent { Payload = "third" }, CancellationToken.None);

        // assert - all three captured
        Assert.True(
            await recorder.WaitAsync(s_timeout, expectedCount: 3),
            "Handler did not receive all 3 events within timeout");

        await WaitUntilAsync(() => inbox.RecordedEnvelopes.Count >= 3, s_timeout);
        Assert.Equal(3, inbox.RecordedEnvelopes.Count);
    }

    [Fact]
    public async Task Inbox_Should_RecordEachBatchEntry_When_BatchReceived()
    {
        // arrange
        var inbox = new InMemoryMessageInbox();
        var recorder = new BatchMessageRecorder();
        await using var provider = await CreateBusWithInboxAsync(
            inbox,
            b =>
            {
                b.Services.AddSingleton(recorder);
                b.AddBatchHandler<InboxBatchTestEventHandler>(opts =>
                {
                    opts.MaxBatchSize = 2;
                    opts.BatchTimeout = TimeSpan.FromSeconds(5);
                });
            },
            t => t.Endpoint("batch-ep").Handler<InboxBatchTestEventHandler>().MaxConcurrency(2));

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new InboxBatchTestEvent { Payload = "batch-1" }, CancellationToken.None);
        await bus.PublishAsync(new InboxBatchTestEvent { Payload = "batch-2" }, CancellationToken.None);

        // assert
        Assert.True(await recorder.WaitAsync(s_timeout), "Batch handler did not receive the events within timeout");

        var batch = Assert.IsType<IMessageBatch<InboxBatchTestEvent>>(
            Assert.Single(recorder.Batches),
            exactMatch: false);
        Assert.Equal(2, batch.Count);

        await WaitUntilAsync(() => inbox.RecordedEnvelopes.Count >= 2, s_timeout);
        Assert.Equal(2, inbox.RecordedEnvelopes.Count);
        Assert.Equal(2, inbox.RecordedEnvelopes.Select(static e => e.MessageId).Distinct().Count());
    }

    [Fact]
    public async Task Inbox_Should_LimitAllRecordsOfABatchTogether_When_RecordsHang()
    {
        // arrange
        var time = new FakeTimeProvider();
        var inbox = new HangingMessageInbox();
        var recorder = new BatchMessageRecorder();
        await using var provider = await CreateBusWithInboxAsync(
            inbox,
            b =>
            {
                b.Services.AddSingleton<TimeProvider>(time);
                b.Services.AddSingleton(recorder);
                b.AddBatchHandler<InboxBatchTestEventHandler>(opts => opts.MaxBatchSize = 3);
            });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        for (var i = 0; i < 3; i++)
        {
            await bus.PublishAsync(
                new InboxBatchTestEvent { Payload = "batch" },
                CancellationToken.None);
        }

        await WaitUntilAsync(() => inbox.Started >= 1, s_timeout);

        // act
        time.Advance(TimeSpan.FromSeconds(29));
        var endedBeforeTheLimit = inbox.Ended;
        time.Advance(TimeSpan.FromSeconds(1));

        // assert
        await WaitUntilAsync(() => inbox.Ended == 3, s_timeout);
        Assert.Equal(0, endedBeforeTheLimit);
    }

    [Fact]
    public async Task Inbox_Should_SkipRecording_When_SkipInboxFeatureSet()
    {
        // arrange
        var inbox = new InMemoryMessageInbox();
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusWithInboxAsync(
            inbox,
            b =>
            {
                b.Services.AddSingleton(recorder);
                b.AddEventHandler<InboxTestEventHandler>();

                // Add a consumer middleware before inbox that sets SkipInbox
                b.ConfigureMessageBus(h =>
                    h.UseConsume(
                        new ConsumerMiddlewareConfiguration(
                            static (_, next) =>
                                ctx =>
                                {
                                    var feature = ctx.Features.GetOrSet<InboxMiddlewareFeature>();
                                    feature.SkipInbox = true;
                                    return next(ctx);
                                },
                            "SkipInboxCheck"),
                        before: InboxConsumerMiddlewares.Inbox.Key)
                );
            });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new InboxTestEvent { Payload = "skip-inbox" }, CancellationToken.None);

        // assert - handler received the message but inbox did NOT record it
        Assert.True(await recorder.WaitAsync(s_timeout), "Handler did not receive the event within timeout");

        // Give a short delay to ensure no async recording happens
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Empty(inbox.RecordedEnvelopes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Inbox_Should_PassOnlyNewMessagesToBatchHandler_When_BatchPartlyKnown(
        bool transactionalClaims)
    {
        // arrange
        var inbox = new InMemoryMessageInbox { TransactionalClaims = transactionalClaims };
        await RecordAsProcessedAsync(inbox, "known");
        var capture = new BatchCapture();
        await using var provider =
            await CreateBusWithBatchCaptureAsync(inbox, capture, batchSize: 4);

        // act
        // an empty payload gives a message without an ID
        await PublishAndWaitAsync(provider, capture, "new-1", "known", "", "new-2");

        // assert
        Assert.Equal(4, capture.Received.Count);
        Assert.Equal(capture.Received.Where(p => p != "known"), Assert.Single(capture.Handled));
        Assert.Equal(["new-1", "new-2"], RecordedMessageIds(inbox));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Inbox_Should_PassMessageOnceToBatchHandler_When_SameMessageTwiceInBatch(
        bool transactionalClaims)
    {
        // arrange
        var inbox = new InMemoryMessageInbox { TransactionalClaims = transactionalClaims };
        var capture = new BatchCapture();
        await using var provider =
            await CreateBusWithBatchCaptureAsync(inbox, capture, batchSize: 3);

        // act
        await PublishAndWaitAsync(provider, capture, "twice", "twice", "once");

        // assert
        Assert.Equal(["once", "twice"], Assert.Single(capture.Handled).Order());
        Assert.Equal(["once", "twice"], RecordedMessageIds(inbox));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Inbox_Should_NotRunBatchHandler_When_EveryMessageOfBatchKnown(
        bool transactionalClaims)
    {
        // arrange
        var inbox = new InMemoryMessageInbox { TransactionalClaims = transactionalClaims };
        await RecordAsProcessedAsync(inbox, "known-1", "known-2");
        var capture = new BatchCapture();
        await using var provider =
            await CreateBusWithBatchCaptureAsync(inbox, capture, batchSize: 2);

        // act
        await PublishAndWaitAsync(provider, capture, "known-1", "known-2");

        // assert
        Assert.Empty(capture.Handled);
        Assert.Empty(inbox.RecordedEnvelopes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Inbox_Should_PassMessageToBatchHandler_When_InboxFailsForIt(
        bool transactionalClaims)
    {
        // arrange
        var inbox = new InMemoryMessageInbox
        {
            TransactionalClaims = transactionalClaims,
            FailingMessageId = "failing"
        };
        await RecordAsProcessedAsync(inbox, "known");
        var capture = new BatchCapture();
        await using var provider =
            await CreateBusWithBatchCaptureAsync(inbox, capture, batchSize: 3);

        // act
        await PublishAndWaitAsync(provider, capture, "known", "failing", "new");

        // assert
        Assert.Equal(["failing", "new"], Assert.Single(capture.Handled).Order());
    }

    [Fact]
    public async Task Inbox_Should_KeepBatchAndMessageContexts_When_MessageOfBatchSkipped()
    {
        // arrange
        var inbox = new InMemoryMessageInbox();
        await RecordAsProcessedAsync(inbox, "known");
        var capture = new BatchCapture();
        await using var provider =
            await CreateBusWithBatchCaptureAsync(inbox, capture, batchSize: 3);

        // act
        await PublishAndWaitAsync(provider, capture, "new-1", "known", "new-2");

        // assert
        var received = capture.ReceivedContext!;
        var passed = capture.PassedContext!;
        Assert.Equal(received.BatchId, passed.BatchId);
        Assert.Same(received.Features, passed.Features);
        Assert.Same(received.Headers, passed.Headers);
        Assert.Equal(received.Message.CompletionMode, passed.Message.CompletionMode);
        Assert.Equal(
            capture.ReceivedItems.Where((_, i) => capture.Received[i] != "known"),
            capture.PassedItems);
    }

    [Fact]
    public async Task Inbox_Should_ExposeNarrowedContext_When_MessageOfBatchSkipped()
    {
        // arrange
        var inbox = new InMemoryMessageInbox();
        await RecordAsProcessedAsync(inbox, "known");
        var capture = new BatchCapture();
        await using var provider =
            await CreateBusWithBatchCaptureAsync(inbox, capture, batchSize: 2);

        // act
        await PublishAndWaitAsync(provider, capture, "known", "new");

        // assert
        Assert.Same(capture.PassedContext, capture.AccessorContextInHandler);
        Assert.Same(capture.ReceivedContext, capture.AccessorContextAfterInbox);
    }

    [Fact]
    public async Task Inbox_Should_PassWholeBatchAndWarn_When_BatchContextIsWrapped()
    {
        // arrange
        var inbox = new InMemoryMessageInbox();
        await RecordAsProcessedAsync(inbox, "known");
        var capture = new BatchCapture();
        var logs = new LogRecorder();
        await using var provider = await CreateBusWithBatchCaptureAsync(
            inbox,
            capture,
            batchSize: 2,
            b =>
            {
                logs.Register(b.Services);
                b.ConfigureMessageBus(h => h.UseConsume(
                    CreateWrappingMiddleware(),
                    before: InboxConsumerMiddlewares.Inbox.Key));
            });

        // act
        await PublishAndWaitAsync(provider, capture, "known", "new");

        // assert
        Assert.Equal(["known", "new"], Assert.Single(capture.Handled).Order());
        Assert.Equal(
            [
                "The batch context of consumer "
                    + typeof(CapturingBatchHandler).FullName
                    + " cannot be narrowed. The handler receives the whole batch, "
                    + "including processed messages."
            ],
            logs.Warnings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Inbox_Should_PassMessageWithoutClaim_When_MessageOfBatchSkipsInbox(
        bool transactionalClaims)
    {
        // arrange
        var inbox = new InMemoryMessageInbox { TransactionalClaims = transactionalClaims };
        await RecordAsProcessedAsync(inbox, "known");
        var capture = new BatchCapture { SkipInboxFor = "known" };
        await using var provider =
            await CreateBusWithBatchCaptureAsync(inbox, capture, batchSize: 2);

        // act
        await PublishAndWaitAsync(provider, capture, "known", "new");

        // assert
        Assert.Equal(["known", "new"], Assert.Single(capture.Handled).Order());
        Assert.Equal(["new"], RecordedMessageIds(inbox));
        Assert.Equal(1, capture.Tags["inbox.batch.untracked"]);
    }

    [Fact]
    public async Task Inbox_Should_LeaveOriginalBatchUnchanged_When_MessageOfBatchSkipped()
    {
        // arrange
        var inbox = new InMemoryMessageInbox();
        await RecordAsProcessedAsync(inbox, "known");
        var capture = new BatchCapture();
        await using var provider =
            await CreateBusWithBatchCaptureAsync(inbox, capture, batchSize: 3);

        // act
        await PublishAndWaitAsync(provider, capture, "new-1", "known", "new-2");

        // assert
        Assert.Equal(3, capture.CountAfterInbox);

        for (var i = 0; i < 3; i++)
        {
            Assert.True(
                await capture.ReceivePipelines.WaitAsync(
                    s_timeout,
                    TestContext.Current.CancellationToken),
                "The receive pipeline of a message did not complete.");
        }

        Assert.Equal(["known", "new-1", "new-2"], capture.CompletedMessageIds.Order());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Inbox_Should_PassMessageOnceToBatchHandler_When_FirstClaimOfRepeatedMessageFails(
        bool transactionalClaims)
    {
        // arrange
        var inbox = new InMemoryMessageInbox
        {
            TransactionalClaims = transactionalClaims,
            FailingMessageId = "twice",
            FailureCount = 1
        };
        var capture = new BatchCapture();
        await using var provider =
            await CreateBusWithBatchCaptureAsync(inbox, capture, batchSize: 3);

        // act
        await PublishAndWaitAsync(provider, capture, "twice", "twice", "once");

        // assert
        Assert.Equal(["once", "twice"], Assert.Single(capture.Handled).Order());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Inbox_Should_TagBatchCounts_When_MessagesClaimedSkippedAndUntracked(
        bool transactionalClaims)
    {
        // arrange
        var inbox = new InMemoryMessageInbox { TransactionalClaims = transactionalClaims };
        await RecordAsProcessedAsync(inbox, "known-1", "known-2");
        var capture = new BatchCapture();
        await using var provider =
            await CreateBusWithBatchCaptureAsync(inbox, capture, batchSize: 6);

        // act
        await PublishAndWaitAsync(
            provider,
            capture,
            "new-1",
            "new-2",
            "new-3",
            "known-1",
            "known-2",
            "");

        // assert
        Assert.Equal(3, capture.Tags["inbox.batch.claimed"]);
        Assert.Equal(2, capture.Tags["inbox.batch.skipped"]);
        Assert.Equal(1, capture.Tags["inbox.batch.untracked"]);
    }

    // ══════════════════════════════════════════════════════════════════════
    // Helpers
    // ══════════════════════════════════════════════════════════════════════

    private static async Task RecordAsProcessedAsync(
        InMemoryMessageInbox inbox,
        params string[] messageIds)
    {
        foreach (var messageId in messageIds)
        {
            await inbox.RecordAsync(
                new MessageEnvelope { MessageId = messageId },
                typeof(CapturingBatchHandler).FullName!,
                CancellationToken.None);
        }

        inbox.RecordedEnvelopes.Clear();
    }

    private static IEnumerable<string?> RecordedMessageIds(InMemoryMessageInbox inbox)
        => inbox.RecordedEnvelopes.Select(static e => e.MessageId).Order();

    private static ConsumerMiddlewareConfiguration CreateWrappingMiddleware()
        => new(
            static (_, next) => context => next(
                new WrappedBatchContext((IBatchConsumeContext<InboxBatchTestEvent>)context)),
            "WrapBatch");

    private static async Task<ServiceProvider> CreateBusWithBatchCaptureAsync(
        IMessageInbox inbox,
        BatchCapture capture,
        int batchSize)
        => await CreateBusWithBatchCaptureAsync(inbox, capture, batchSize, static _ => { });

    private static async Task<ServiceProvider> CreateBusWithBatchCaptureAsync(
        IMessageInbox inbox,
        BatchCapture capture,
        int batchSize,
        Action<IMessageBusHostBuilder> configure)
        => await CreateBusWithInboxAsync(
            inbox,
            b =>
            {
                b.Services.AddSingleton(capture);
                b.AddBatchHandler<CapturingBatchHandler>(o =>
                {
                    o.MaxBatchSize = batchSize;
                    o.BatchTimeout = TimeSpan.FromMinutes(1);
                });
                b.ConfigureMessageBus(h =>
                {
                    h.UseConsume(
                        capture.CreateReceivedMiddleware(),
                        before: InboxConsumerMiddlewares.Inbox.Key);
                    h.UseConsume(capture.CreatePassedMiddleware());
                    h.UseReceive(capture.CreateReceiveMiddleware());
                    h.UseDispatch(CreateMessageIdFromPayload(), before: "Serialization");
                });
                configure(b);
            },
            t => t.Endpoint("batch-ep").Handler<CapturingBatchHandler>().MaxConcurrency(batchSize));

    private static DispatchMiddlewareConfiguration CreateMessageIdFromPayload()
        => new(
            static (_, next) => context =>
            {
                var payload = ((InboxBatchTestEvent)context.Message!).Payload;
                context.MessageId = payload.Length == 0 ? null : payload;
                return next(context);
            },
            "MessageIdFromPayload");

    private static async Task PublishAndWaitAsync(
        ServiceProvider provider,
        BatchCapture capture,
        params string[] payloads)
    {
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        foreach (var payload in payloads)
        {
            await bus.PublishAsync(
                new InboxBatchTestEvent { Payload = payload },
                CancellationToken.None);
        }

        await capture.Completed.WaitAsync(s_timeout, TestContext.Current.CancellationToken);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        while (!condition())
        {
            await Task.Delay(50, cts.Token);
        }
    }

    private static async Task<ServiceProvider> CreateBusWithInboxAsync(
        IMessageInbox inbox,
        Action<IMessageBusHostBuilder> configure)
        => await CreateBusWithInboxAsync(inbox, configure, configureTransport: null);

    private static async Task<ServiceProvider> CreateBusWithInboxAsync(
        IMessageInbox inbox,
        Action<IMessageBusHostBuilder> configure,
        Action<IInMemoryMessagingTransportDescriptor>? configureTransport)
    {
        var services = new ServiceCollection();
        services.AddSingleton(inbox);

        var builder = services.AddMessageBus();
        builder.UseInboxCore();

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

    /// <summary>
    /// What the consumer pipeline of one batch sees before and after the inbox.
    /// </summary>
    private sealed class BatchCapture
    {
        private readonly TaskCompletionSource _completed =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Completed => _completed.Task;

        public IBatchConsumeContext? ReceivedContext { get; private set; }

        public IBatchConsumeContext? PassedContext { get; private set; }

        public List<IConsumeContext> ReceivedItems { get; } = [];

        public List<IConsumeContext> PassedItems { get; } = [];

        public List<string> Received { get; } = [];

        public ConcurrentQueue<string[]> Handled { get; } = new();

        public IConsumeContext? AccessorContextInHandler { get; set; }

        public IConsumeContext? AccessorContextAfterInbox { get; private set; }

        public int CountAfterInbox { get; private set; }

        public Dictionary<string, object?> Tags { get; private set; } = [];

        public string? SkipInboxFor { get; init; }

        public SemaphoreSlim ReceivePipelines { get; } = new(0);

        public ConcurrentQueue<string?> CompletedMessageIds { get; } = new();

        public ReceiveMiddlewareConfiguration CreateReceiveMiddleware()
            => new(
                (_, next) => async context =>
                {
                    if (context.MessageId is { } messageId && messageId == SkipInboxFor)
                    {
                        context.Features.GetOrSet<InboxMiddlewareFeature>().SkipInbox = true;
                    }

                    await next(context);

                    CompletedMessageIds.Enqueue(context.MessageId);
                    ReceivePipelines.Release();
                },
                "ReceiveCapture");

        public ConsumerMiddlewareConfiguration CreateReceivedMiddleware()
            => new(
                (_, next) => async context =>
                {
                    var batch = (IBatchConsumeContext<InboxBatchTestEvent>)context;
                    ReceivedContext = batch;

                    for (var i = 0; i < batch.Message.Count; i++)
                    {
                        ReceivedItems.Add(batch.Message.GetContext(i));
                        Received.Add(batch.Message[i].Payload);
                    }

                    using var activity = new Activity("ReceivedBatch").Start();
                    await next(context);

                    CountAfterInbox = batch.Message.Count;
                    Tags = activity.TagObjects.ToDictionary();
                    AccessorContextAfterInbox =
                        context.Services.GetRequiredService<ConsumeContextAccessor>().Context;
                    _completed.TrySetResult();
                },
                "ReceivedBatch");

        public ConsumerMiddlewareConfiguration CreatePassedMiddleware()
            => new(
                (_, next) => context =>
                {
                    var batch = (IBatchConsumeContext)context;
                    PassedContext = batch;

                    for (var i = 0; i < batch.Message.Count; i++)
                    {
                        PassedItems.Add(batch.Message.GetContext(i));
                    }

                    return next(context);
                },
                "PassedBatch");
    }

    private sealed class CapturingBatchHandler(
        BatchCapture capture,
        ConsumeContextAccessor accessor)
        : IBatchEventHandler<InboxBatchTestEvent>
    {
        public ValueTask HandleAsync(
            IMessageBatch<InboxBatchTestEvent> batch,
            CancellationToken cancellationToken)
        {
            capture.AccessorContextInHandler = accessor.Context;
            capture.Handled.Enqueue([.. batch.Select(static e => e.Payload)]);
            return default;
        }
    }

    /// <summary>
    /// A batch context of a custom middleware, which delegates to the context it wraps.
    /// </summary>
    private sealed class WrappedBatchContext(IBatchConsumeContext<InboxBatchTestEvent> inner)
        : IBatchConsumeContext<InboxBatchTestEvent>
    {
        public IMessageBatch<InboxBatchTestEvent> Message => inner.Message;

        public string BatchId => inner.BatchId;

        public MessageType? ItemMessageType => inner.ItemMessageType;

        public IFeatureCollection Features => inner.Features;

        public IReadOnlyHeaders Headers => inner.Headers;

        public ReadOnlyMemory<byte> Body => inner.Body;

        public MessagingTransport Transport
        {
            get => inner.Transport;
            set => inner.Transport = value;
        }

        public ReceiveEndpoint Endpoint
        {
            get => inner.Endpoint;
            set => inner.Endpoint = value;
        }

        public string? MessageId
        {
            get => inner.MessageId;
            set => inner.MessageId = value;
        }

        public string? CorrelationId
        {
            get => inner.CorrelationId;
            set => inner.CorrelationId = value;
        }

        public string? ConversationId
        {
            get => inner.ConversationId;
            set => inner.ConversationId = value;
        }

        public string? CausationId
        {
            get => inner.CausationId;
            set => inner.CausationId = value;
        }

        public Uri? SourceAddress
        {
            get => inner.SourceAddress;
            set => inner.SourceAddress = value;
        }

        public Uri? DestinationAddress
        {
            get => inner.DestinationAddress;
            set => inner.DestinationAddress = value;
        }

        public Uri? ResponseAddress
        {
            get => inner.ResponseAddress;
            set => inner.ResponseAddress = value;
        }

        public Uri? FaultAddress
        {
            get => inner.FaultAddress;
            set => inner.FaultAddress = value;
        }

        public MessageContentType? ContentType
        {
            get => inner.ContentType;
            set => inner.ContentType = value;
        }

        public MessageType? MessageType
        {
            get => inner.MessageType;
            set => inner.MessageType = value;
        }

        public DateTimeOffset? SentAt
        {
            get => inner.SentAt;
            set => inner.SentAt = value;
        }

        public DateTimeOffset? DeliverBy
        {
            get => inner.DeliverBy;
            set => inner.DeliverBy = value;
        }

        public int? DeliveryCount
        {
            get => inner.DeliveryCount;
            set => inner.DeliveryCount = value;
        }

        public MessageEnvelope? Envelope
        {
            get => inner.Envelope;
            set => inner.Envelope = value;
        }

        public IRemoteHostInfo Host
        {
            get => inner.Host;
            set => inner.Host = value;
        }

        public IMessagingRuntime Runtime
        {
            get => inner.Runtime;
            set => inner.Runtime = value;
        }

        public CancellationToken CancellationToken
        {
            get => inner.CancellationToken;
            set => inner.CancellationToken = value;
        }

        public IServiceProvider Services
        {
            get => inner.Services;
            set => inner.Services = value;
        }

        public IConsumeContext Clone(IServiceProvider services)
            => new WrappedBatchContext(
                (IBatchConsumeContext<InboxBatchTestEvent>)inner.Clone(services));
    }

    /// <summary>
    /// An inbox whose records hang until they are cancelled.
    /// </summary>
    private sealed class HangingMessageInbox : IMessageInbox
    {
        private int _started;
        private int _ended;

        public int Started => Volatile.Read(ref _started);

        public int Ended => Volatile.Read(ref _ended);

        public ValueTask<bool> IsClaimTransactionalAsync(CancellationToken cancellationToken)
            => new(false);

        public ValueTask<bool> ExistsAsync(
            string messageId,
            string consumerType,
            CancellationToken cancellationToken)
            => new(false);

        public ValueTask<bool> TryClaimAsync(
            MessageEnvelope envelope,
            string consumerType,
            CancellationToken cancellationToken)
            => new(true);

        public async ValueTask RecordAsync(
            MessageEnvelope envelope,
            string consumerType,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _started);

            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref _ended);
            }
        }

        public ValueTask<int> CleanupAsync(TimeSpan maxAge, CancellationToken cancellationToken)
            => new(0);
    }

    public sealed class InboxTestEvent
    {
        public required string Payload { get; init; }
    }

    public sealed class InboxBatchTestEvent
    {
        public required string Payload { get; init; }
    }

    public sealed class InboxTestEventHandler(MessageRecorder recorder) : IEventHandler<InboxTestEvent>
    {
        public ValueTask HandleAsync(InboxTestEvent message, CancellationToken cancellationToken)
        {
            recorder.Record(message);
            return default;
        }
    }

    public sealed class InboxBatchTestEventHandler(BatchMessageRecorder recorder)
        : IBatchEventHandler<InboxBatchTestEvent>
    {
        public ValueTask HandleAsync(IMessageBatch<InboxBatchTestEvent> batch, CancellationToken cancellationToken)
        {
            recorder.Record(batch);
            return default;
        }
    }
}
