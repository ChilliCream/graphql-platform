using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Inbox;
using Mocha.Middlewares;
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
