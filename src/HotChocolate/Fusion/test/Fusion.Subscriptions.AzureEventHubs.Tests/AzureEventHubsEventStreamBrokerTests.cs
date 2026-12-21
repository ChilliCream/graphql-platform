using System.Text;
using HotChocolate.Language;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion.Subscriptions.AzureEventHubs;

public sealed class AzureEventHubsEventStreamBrokerTests
    : IClassFixture<AzureEventHubsFixture>
{
    private const string MissingHub = "hub-missing";
    private const string PartitionId = "0";

    private readonly AzureEventHubsFixture _fixture;

    public AzureEventHubsEventStreamBrokerTests(AzureEventHubsFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task ReadEventsAsync_Should_DeliverPublishedEvent_When_AzureBrokerPublishes()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices(startFromEarliest: true);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("azure");
        await using var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [_fixture.SingleHub],
            cursor: null,
            cts.Token);
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        // act
        await _fixture.PublishAsync(_fixture.SingleHub, """{"id":1}""", cts.Token);

        // assert
        using var message = await ReadUntilAsync(enumerator, """{"id":1}""");
        Assert.NotNull(message);
        Assert.False(message.Cursor.IsEmpty);
        Assert.True(IsWellFormedBase64(message.Cursor));
    }

    [Fact]
    public async Task ReadEventsAsync_Should_MergeAllHubsIntoOneStream_When_MultipleTopicsSubscribed()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices(startFromEarliest: true);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("azure");
        await using var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [_fixture.FanInHubA, _fixture.FanInHubB],
            cursor: null,
            cts.Token);
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        // act
        await _fixture.PublishAsync(_fixture.FanInHubA, """{"id":1}""", cts.Token);
        await _fixture.PublishAsync(_fixture.FanInHubB, """{"id":2}""", cts.Token);

        // assert
        var bodies = await ReadBodiesAsync(enumerator, count: 2);
        Assert.Equal(["""{"id":1}""", """{"id":2}"""], bodies.Order());
    }

    [Fact]
    public async Task ReadEventsAsync_Should_DeliverEveryEventToEachSubscriber_When_TwoConcurrentSubscribers()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var servicesA = CreateServices(startFromEarliest: true);
        await using var providerA = servicesA.BuildServiceProvider();
        var factoryA = providerA.GetRequiredService<IEventStreamBrokerFactory>();
        await using var brokerA = factoryA.Create("azure");
        var servicesB = CreateServices(startFromEarliest: true);
        await using var providerB = servicesB.BuildServiceProvider();
        var factoryB = providerB.GetRequiredService<IEventStreamBrokerFactory>();
        await using var brokerB = factoryB.Create("azure");
        await using var subscriptionA = await brokerA.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [_fixture.FanOutHub],
            cursor: null,
            cts.Token);
        await using var subscriptionB = await brokerB.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [_fixture.FanOutHub],
            cursor: null,
            cts.Token);
        await using var enumeratorA = subscriptionA
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);
        await using var enumeratorB = subscriptionB
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        // act
        await _fixture.PublishAsync(_fixture.FanOutHub, """{"id":1}""", cts.Token);

        // assert
        Assert.True(await enumeratorA.MoveNextAsync());
        using var messageA = enumeratorA.Current;
        Assert.True(await enumeratorB.MoveNextAsync());
        using var messageB = enumeratorB.Current;
        Assert.Equal("""{"id":1}""", Encoding.UTF8.GetString(messageA.Body));
        Assert.Equal("""{"id":1}""", Encoding.UTF8.GetString(messageB.Body));
    }

    [Fact]
    public async Task ReadEventsAsync_Should_ResumeFromStoredPosition_When_SequenceNumberCursorProvided()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await _fixture.PublishToPartitionAsync(
            _fixture.ResumeHub,
            PartitionId,
            """{"id":1}""",
            cts.Token);
        await _fixture.PublishToPartitionAsync(
            _fixture.ResumeHub,
            PartitionId,
            """{"id":2}""",
            cts.Token);
        await _fixture.PublishToPartitionAsync(
            _fixture.ResumeHub,
            PartitionId,
            """{"id":3}""",
            cts.Token);
        var services = CreateServices(startFromEarliest: true);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        string cursor;

        await using (var broker = factory.Create("azure"))
        {
            await using var subscription = await broker.StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [_fixture.ResumeHub],
                cursor: null,
                cts.Token);
            await using var enumerator = subscription
                .ReadEventsAsync(cts.Token)
                .GetAsyncEnumerator(cts.Token);

            Assert.True(await enumerator.MoveNextAsync());
            using var message = enumerator.Current;
            Assert.Equal("""{"id":1}""", Encoding.UTF8.GetString(message.Body));
            cursor = Encoding.UTF8.GetString(message.Cursor);
        }

        // act
        string[] bodies;

        await using (var broker = factory.Create("azure"))
        {
            await using var subscription = await broker.StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [_fixture.ResumeHub],
                cursor,
                cts.Token);
            await using var enumerator = subscription
                .ReadEventsAsync(cts.Token)
                .GetAsyncEnumerator(cts.Token);
            bodies = await ReadBodiesAsync(enumerator, count: 2);
        }

        // assert
        Assert.Equal(["""{"id":2}""", """{"id":3}"""], bodies);
    }

    [Fact]
    public async Task ReadEventsAsync_Should_CloseConsumerCleanly_When_CancellationRequested()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices(startFromEarliest: true);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("azure");
        await using var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [_fixture.SingleHub],
            cursor: null,
            cts.Token);
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);
        var pending = enumerator.MoveNextAsync().AsTask();

        // act
        await cts.CancelAsync();
        await broker.DisposeAsync();

        // assert
        Assert.False(await pending);
        await Assert.ThrowsAsync<ObjectDisposedException>(
            async () => await broker.StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [_fixture.SingleHub],
                cursor: null,
                CancellationToken.None));
    }

    [Fact]
    public async Task ReadEventsAsync_Should_ResumeMultiHubComposite_When_CursorCapturedAcrossHubs()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        await _fixture.PublishToPartitionAsync(
            _fixture.MultiHubResumeHubA,
            PartitionId,
            """{"id":"a1"}""",
            cts.Token);
        await _fixture.PublishToPartitionAsync(
            _fixture.MultiHubResumeHubB,
            PartitionId,
            """{"id":"b1"}""",
            cts.Token);
        var services = CreateServices(startFromEarliest: true);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        string cursor;

        await using (var broker = factory.Create("azure"))
        {
            await using var subscription = await broker.StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [_fixture.MultiHubResumeHubA, _fixture.MultiHubResumeHubB],
                cursor: null,
                cts.Token);
            await using var enumerator = subscription
                .ReadEventsAsync(cts.Token)
                .GetAsyncEnumerator(cts.Token);

            Assert.True(await enumerator.MoveNextAsync());
            enumerator.Current.Dispose();
            Assert.True(await enumerator.MoveNextAsync());
            using var second = enumerator.Current;
            cursor = Encoding.UTF8.GetString(second.Cursor);
        }

        await _fixture.PublishToPartitionAsync(
            _fixture.MultiHubResumeHubA,
            PartitionId,
            """{"id":"a2"}""",
            cts.Token);
        await _fixture.PublishToPartitionAsync(
            _fixture.MultiHubResumeHubB,
            PartitionId,
            """{"id":"b2"}""",
            cts.Token);

        // act
        string[] bodies;

        await using (var broker = factory.Create("azure"))
        {
            await using var subscription = await broker.StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [_fixture.MultiHubResumeHubA, _fixture.MultiHubResumeHubB],
                cursor,
                cts.Token);
            await using var enumerator = subscription
                .ReadEventsAsync(cts.Token)
                .GetAsyncEnumerator(cts.Token);
            bodies = await ReadBodiesAsync(enumerator, count: 2);
        }

        // assert
        Assert.Equal(["""{"id":"a2"}""", """{"id":"b2"}"""], bodies.Order());
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_ThrowInvalidCursor_When_CursorIsMalformedOnMultiHubPath()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices(startFromEarliest: true);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("azure");

        // act
        var exception = await Assert.ThrowsAsync<InvalidEventMessageCursorException>(
            async () => await broker.StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [_fixture.FanInHubA, _fixture.FanInHubB],
                cursor: "not-base64",
                cts.Token));

        // assert
        Assert.Equal(InvalidEventMessageCursorException.DefaultMessage, exception.Message);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_ThrowInvalidCursor_When_CursorIsMalformed()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices(startFromEarliest: true);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("azure");

        // act
        var exception = await Assert.ThrowsAsync<InvalidEventMessageCursorException>(
            async () => await broker.StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [_fixture.SingleHub],
                cursor: "not-base64",
                cts.Token));

        // assert
        Assert.Equal(InvalidEventMessageCursorException.DefaultMessage, exception.Message);
    }

    [Fact]
    public async Task ReadEventsAsync_Should_ResumeSilentPartitionsLosslessly_When_MultiPartitionCursorSeeded()
    {
        // arrange
        // The partitions start empty so their fresh-seed baseline is the next arriving
        // event. Partitions "1" and "2" stay silent through the live phase, so the
        // captured cursor must still resume their later gap events losslessly.
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices(startFromEarliest: true);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        string cursor;

        await using (var broker = factory.Create("azure"))
        {
            await using var subscription = await broker.StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [_fixture.MultiPartitionResumeHub],
                cursor: null,
                cts.Token);
            await using var enumerator = subscription
                .ReadEventsAsync(cts.Token)
                .GetAsyncEnumerator(cts.Token);

            await _fixture.PublishToPartitionAsync(
                _fixture.MultiPartitionResumeHub,
                "0",
                """{"id":"p0-live"}""",
                cts.Token);

            Assert.True(await enumerator.MoveNextAsync());
            using var message = enumerator.Current;
            Assert.Equal("""{"id":"p0-live"}""", Encoding.UTF8.GetString(message.Body));
            cursor = Encoding.UTF8.GetString(message.Cursor);
        }

        await _fixture.PublishToPartitionAsync(
            _fixture.MultiPartitionResumeHub,
            "0",
            """{"id":"p0-gap"}""",
            cts.Token);
        await _fixture.PublishToPartitionAsync(
            _fixture.MultiPartitionResumeHub,
            "1",
            """{"id":"p1-gap"}""",
            cts.Token);
        await _fixture.PublishToPartitionAsync(
            _fixture.MultiPartitionResumeHub,
            "2",
            """{"id":"p2-gap"}""",
            cts.Token);

        // act
        string[] bodies;

        await using (var broker = factory.Create("azure"))
        {
            await using var subscription = await broker.StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [_fixture.MultiPartitionResumeHub],
                cursor,
                cts.Token);
            await using var enumerator = subscription
                .ReadEventsAsync(cts.Token)
                .GetAsyncEnumerator(cts.Token);
            bodies = await ReadBodiesAsync(enumerator, count: 3);
        }

        // assert
        Assert.Equal(
            ["""{"id":"p0-gap"}""", """{"id":"p1-gap"}""", """{"id":"p2-gap"}"""],
            bodies.Order());
    }

    [Fact]
    public async Task ReadEventsAsync_Should_GateCursor_When_ContextDoesNotRequireCursorFresh()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices(startFromEarliest: true);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("azure");
        await using var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.WithoutCursor,
            [_fixture.GatewayHub],
            cursor: null,
            cts.Token);
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        // act
        await _fixture.PublishAsync(_fixture.GatewayHub, """{"id":1}""", cts.Token);

        // assert
        Assert.True(await enumerator.MoveNextAsync());
        using var message = enumerator.Current;
        Assert.Equal("""{"id":1}""", Encoding.UTF8.GetString(message.Body));
        Assert.True(message.Cursor.IsEmpty);
    }

    [Fact]
    public async Task ReadEventsAsync_Should_HonorResumeButSuppressCursor_When_ContextDoesNotRequireCursor()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices(startFromEarliest: true);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        string cursor;

        await using (var broker = factory.Create("azure"))
        {
            await using var subscription = await broker.StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [_fixture.SinglePartitionHub],
                cursor: null,
                cts.Token);
            await using var enumerator = subscription
                .ReadEventsAsync(cts.Token)
                .GetAsyncEnumerator(cts.Token);

            await _fixture.PublishToPartitionAsync(
                _fixture.SinglePartitionHub,
                PartitionId,
                """{"id":1}""",
                cts.Token);

            Assert.True(await enumerator.MoveNextAsync());
            using var message = enumerator.Current;
            cursor = Encoding.UTF8.GetString(message.Cursor);
        }

        await _fixture.PublishToPartitionAsync(
            _fixture.SinglePartitionHub,
            PartitionId,
            """{"id":2}""",
            cts.Token);

        // act
        await using var resumeBroker = factory.Create("azure");
        await using var resumeSubscription = await resumeBroker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.WithoutCursor,
            [_fixture.SinglePartitionHub],
            cursor,
            cts.Token);
        await using var resumeEnumerator = resumeSubscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        Assert.True(await resumeEnumerator.MoveNextAsync());
        using var resumed = resumeEnumerator.Current;

        // assert
        Assert.Equal("""{"id":2}""", Encoding.UTF8.GetString(resumed.Body));
        Assert.True(resumed.Cursor.IsEmpty);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_Throw_When_HubIsMissing()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices(
            startFromEarliest: false,
            o => o.SeedingQueryTimeout = TimeSpan.FromSeconds(1));
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("azure");

        // act
        var start = broker
            .StartSubscriptionAsync(
                EmptySubscriptionFieldContext.WithoutCursor,
                [MissingHub],
                cursor: null,
                cts.Token)
            .AsTask();

        // assert
        var exception = await Assert.ThrowsAsync<TimeoutException>(() => start);
        Assert.Equal(
            "The Azure Event Hubs subscription could not list the partitions of hub "
            + $"'{MissingHub}' within the seeding query timeout.",
            exception.Message);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_Throw_When_SeedingFails()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices(
            startFromEarliest: false,
            o =>
            {
                o.SeedingQueryTimeout = TimeSpan.FromSeconds(1);
                o.SeedingDeadline = TimeSpan.FromSeconds(1);
            });
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("azure");

        // act
        var start = broker
            .StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [MissingHub],
                cursor: null,
                cts.Token)
            .AsTask();

        // assert
        var exception = await Assert.ThrowsAsync<EventStreamSeedingException>(() => start);
        Assert.Equal(
            "The Azure Event Hubs subscription could not establish partition IDs for the "
            + $"following hubs within the seeding deadline: '{MissingHub}'.",
            exception.Message);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_Throw_When_CursorIsUnusable()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices(startFromEarliest: true);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("azure");
        var map = new Dictionary<HubPartition, long>
        {
            [new HubPartition(_fixture.SinglePartitionHub, "99")] = 0
        };
        var raw = new byte[AzureEventHubsCompositeCursorFormatter.GetFormattedLength(map)];
        AzureEventHubsCompositeCursorFormatter.Format(map, raw);
        var cursor = Convert.ToBase64String(raw);

        // act
        var start = broker
            .StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [_fixture.SinglePartitionHub],
                cursor,
                cts.Token)
            .AsTask();

        // assert
        var exception = await Assert.ThrowsAsync<InvalidEventMessageCursorException>(() => start);
        Assert.Equal(InvalidEventMessageCursorException.DefaultMessage, exception.Message);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_DeliverPublishedMessage_When_Started()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices(startFromEarliest: false);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("azure");
        await using var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [_fixture.SingleHub],
            cursor: null,
            cts.Token);
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        // act
        await _fixture.PublishToPartitionAsync(
            _fixture.SingleHub,
            PartitionId,
            """{"id":1}""",
            cts.Token);
        await _fixture.PublishToPartitionAsync(
            _fixture.SingleHub,
            "1",
            """{"id":1}""",
            cts.Token);

        // assert
        var hasMessage = await enumerator
            .MoveNextAsync()
            .AsTask()
            .WaitAsync(TimeSpan.FromSeconds(30), cts.Token);
        Assert.True(hasMessage);
        using var message = enumerator.Current;
        Assert.Equal("""{"id":1}""", Encoding.UTF8.GetString(message.Body));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public async Task StartSubscriptionAsync_Should_Throw_When_TokenIsCancelled(
        bool requiresCursor,
        int hubCount)
    {
        // arrange
        var services = CreateServices(startFromEarliest: true);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("azure");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        // act
        var start = broker
            .StartSubscriptionAsync(
                GetContext(requiresCursor),
                GetHubs(hubCount),
                cursor: null,
                cts.Token)
            .AsTask();

        // assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_Throw_When_TokenIsCancelledDuringStart()
    {
        // arrange
        var services = CreateServices(startFromEarliest: true);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("azure");
        using var cts = new CancellationTokenSource();

        // act
        var start = broker
            .StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [MissingHub],
                cursor: null,
                cts.Token)
            .AsTask();
        var pendingWhenCancelled = !start.IsCompleted;
        await cts.CancelAsync();

        // assert
        Assert.True(pendingWhenCancelled);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public async Task ReadEventsAsync_Should_Throw_When_StartedSubscriptionIsDisposed(
        bool requiresCursor,
        int hubCount)
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices(startFromEarliest: true);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("azure");
        var subscription = await broker.StartSubscriptionAsync(
            GetContext(requiresCursor),
            GetHubs(hubCount),
            cursor: null,
            cts.Token);

        // act
        await subscription.DisposeAsync();

        // assert
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);
        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => enumerator.MoveNextAsync().AsTask());
    }

    [Fact]
    public async Task ReadEventsAsync_Should_EndStream_When_SubscriptionIsDisposedDuringRead()
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices(startFromEarliest: true);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("azure");
        var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.WithoutCursor,
            [_fixture.GatewayHub],
            cursor: null,
            cts.Token);
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);
        var pending = enumerator.MoveNextAsync().AsTask();

        // act
        await subscription.DisposeAsync();

        // assert
        Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(30), cts.Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadEventsAsync_Should_Throw_When_BrokerOfStartedSubscriptionIsDisposed(
        bool requiresCursor)
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices(startFromEarliest: true);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        var broker = factory.Create("azure");
        var subscription = await broker.StartSubscriptionAsync(
            GetContext(requiresCursor),
            [_fixture.SingleHub],
            cursor: null,
            cts.Token);

        // act
        await broker.DisposeAsync();

        // assert
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);
        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => enumerator.MoveNextAsync().AsTask());
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public async Task ReadEventsAsync_Should_DeliverPublishedEvent_When_StartTokenIsCancelledAfterStart(
        bool requiresCursor,
        int hubCount)
    {
        // arrange
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var startCts = new CancellationTokenSource();
        string[] hubs = hubCount == 1
            ? [_fixture.SingleHub]
            : [_fixture.SingleHub, _fixture.FanOutHub];
        var services = CreateServices(startFromEarliest: true);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("azure");
        await using var subscription = await broker.StartSubscriptionAsync(
            GetContext(requiresCursor),
            hubs,
            cursor: null,
            startCts.Token);
        await startCts.CancelAsync();
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        var body = $$"""{"id":"{{Guid.NewGuid():N}}"}""";

        // act
        await _fixture.PublishAsync(_fixture.SingleHub, body, cts.Token);

        // assert
        using var message = await ReadUntilAsync(enumerator, body)
            .WaitAsync(TimeSpan.FromSeconds(30), cts.Token);
        Assert.NotNull(message);
        Assert.Equal(body, Encoding.UTF8.GetString(message.Body));
    }

    private ServiceCollection CreateServices(bool startFromEarliest)
        => CreateServices(startFromEarliest, configure: null);

    private ServiceCollection CreateServices(
        bool startFromEarliest,
        Action<AzureEventHubsEventStreamOptions>? configure)
    {
        var services = new ServiceCollection();
        services.AddAzureEventHubsEventStreamBroker(
            "azure",
            o =>
            {
                o.ConnectionString = _fixture.ConnectionString;
                o.ConsumerGroup = _fixture.ConsumerGroup;
                o.StartFromEarliest = startFromEarliest;
                o.MaximumWaitTime = TimeSpan.FromSeconds(1);
                o.ConfigureClientOptions = options =>
                {
                    options.RetryOptions.MaximumRetries = 2;
                    options.RetryOptions.TryTimeout = TimeSpan.FromSeconds(10);
                    return options;
                };
                configure?.Invoke(o);
            });
        return services;
    }

    private static EmptySubscriptionFieldContext GetContext(bool requiresCursor)
        => requiresCursor
            ? EmptySubscriptionFieldContext.Instance
            : EmptySubscriptionFieldContext.WithoutCursor;

    private string[] GetHubs(int hubCount)
        => hubCount == 1
            ? [_fixture.FanInHubA]
            : [_fixture.FanInHubA, _fixture.FanInHubB];

    private static async Task<string[]> ReadBodiesAsync(IAsyncEnumerator<EventMessage> enumerator, int count)
    {
        var bodies = new List<string>();

        for (var i = 0; i < count; i++)
        {
            if (!await enumerator.MoveNextAsync())
            {
                throw new InvalidOperationException(
                    "The event stream ended before enough messages were read.");
            }

            using var message = enumerator.Current;
            bodies.Add(Encoding.UTF8.GetString(message.Body));
        }

        return [.. bodies];
    }

    private static async Task<EventMessage?> ReadUntilAsync(
        IAsyncEnumerator<EventMessage> enumerator,
        string body)
    {
        while (await enumerator.MoveNextAsync())
        {
            var message = enumerator.Current;

            if (Encoding.UTF8.GetString(message.Body) == body)
            {
                return message;
            }

            message.Dispose();
        }

        return null;
    }

    private static bool IsWellFormedBase64(ReadOnlySpan<byte> cursor)
        => Convert.TryFromBase64String(
            Encoding.UTF8.GetString(cursor),
            new byte[cursor.Length],
            out _);

    private sealed class EmptySubscriptionFieldContext : ISubscriptionFieldContext
    {
        public static readonly EmptySubscriptionFieldContext Instance = new(requiresCursor: true);

        public static readonly EmptySubscriptionFieldContext WithoutCursor = new(requiresCursor: false);

        private EmptySubscriptionFieldContext(bool requiresCursor)
        {
            RequiresCursor = requiresCursor;
        }

        public IReadOnlyDictionary<string, IValueNode> Arguments { get; } =
            new Dictionary<string, IValueNode>();

        public bool RequiresCursor { get; }
    }
}
