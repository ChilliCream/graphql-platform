#pragma warning disable CS0618 // Type or member is obsolete
using System.Net;
using System.Text;
using System.Threading.Channels;
using Amazon.Runtime;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using Amazon.SQS;
using HotChocolate.Language;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace HotChocolate.Fusion.Subscriptions.AmazonSqs;

public sealed class AmazonSqsEventStreamBrokerTests(AmazonSqsFixture fixture)
    : IClassFixture<AmazonSqsFixture>
{
    [Fact]
    public async Task Subscribe_Should_DeliverPublishedEvent_When_SqsBrokerPublishes()
    {
        // arrange
        var topic = CreateTopic();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var topicArn = await fixture.CreateTopicAsync(topic, cts.Token);
        var queues = Channel.CreateUnbounded<string>();
        var services = CreateServices(
            queues,
            new Dictionary<string, string> { [topic] = topicArn },
            throwOnChannel: true);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("sqs");

        await using var enumerator = broker
            .SubscribeAsync(
                EmptySubscriptionFieldContext.Instance,
                [topic],
                cursor: null,
                cts.Token)
            .GetAsyncEnumerator(cts.Token);
        var next = enumerator.MoveNextAsync().AsTask();
        await queues.Reader.ReadAsync(cts.Token);

        // act
        await fixture.PublishToTopicAsync(topicArn, """{"id":1}""", cts.Token);

        // assert
        Assert.True(await next);
        using var message = enumerator.Current;
        Assert.Equal("""{"id":1}""", Encoding.UTF8.GetString(message.Body));
        Assert.Equal(0, message.Cursor.Length);
    }

    [Fact]
    public async Task Subscribe_Should_MergeAllQueuesIntoOneStream_When_MultipleTopicsSubscribed()
    {
        // arrange
        var topicA = CreateTopic();
        var topicB = CreateTopic();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var topicArnA = await fixture.CreateTopicAsync(topicA, cts.Token);
        var topicArnB = await fixture.CreateTopicAsync(topicB, cts.Token);
        var queues = Channel.CreateUnbounded<string>();
        var services = CreateServices(
            queues,
            new Dictionary<string, string>
            {
                [topicA] = topicArnA,
                [topicB] = topicArnB
            });
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("sqs");

        await using var enumerator = broker
            .SubscribeAsync(
                EmptySubscriptionFieldContext.Instance,
                [topicA, topicB],
                cursor: null,
                cts.Token)
            .GetAsyncEnumerator(cts.Token);
        var events = ReadBodiesAsync(enumerator, count: 2);
        await ReadQueueUrlsAsync(queues.Reader, count: 2, cts.Token);

        // act
        await fixture.PublishToTopicAsync(topicArnA, """{"id":1}""", cts.Token);
        await fixture.PublishToTopicAsync(topicArnB, """{"id":2}""", cts.Token);

        // assert
        Assert.Equal(["""{"id":1}""", """{"id":2}"""], (await events).Order());
    }

    [Fact]
    public async Task Subscribe_Should_DeliverEveryEventToEachSubscriber_When_TwoConcurrentSubscribers()
    {
        // arrange
        var topic = CreateTopic();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var topicArn = await fixture.CreateTopicAsync(topic, cts.Token);
        var queues = Channel.CreateUnbounded<string>();
        var services = CreateServices(queues, new Dictionary<string, string> { [topic] = topicArn });
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var brokerA = factory.Create("sqs");
        await using var brokerB = factory.Create("sqs");

        await using var enumeratorA = brokerA
            .SubscribeAsync(
                EmptySubscriptionFieldContext.Instance,
                [topic],
                cursor: null,
                cts.Token)
            .GetAsyncEnumerator(cts.Token);
        await using var enumeratorB = brokerB
            .SubscribeAsync(
                EmptySubscriptionFieldContext.Instance,
                [topic],
                cursor: null,
                cts.Token)
            .GetAsyncEnumerator(cts.Token);
        var nextA = enumeratorA.MoveNextAsync().AsTask();
        var nextB = enumeratorB.MoveNextAsync().AsTask();
        await ReadQueueUrlsAsync(queues.Reader, count: 2, cts.Token);

        // act
        await fixture.PublishToTopicAsync(topicArn, """{"id":1}""", cts.Token);

        // assert
        Assert.True(await nextA);
        using var messageA = enumeratorA.Current;
        Assert.True(await nextB);
        using var messageB = enumeratorB.Current;
        Assert.Equal("""{"id":1}""", Encoding.UTF8.GetString(messageA.Body));
        Assert.Equal("""{"id":1}""", Encoding.UTF8.GetString(messageB.Body));
    }

    [Fact]
    public async Task Subscribe_Should_ThrowInvalidCursor_When_CursorSupplied()
    {
        // arrange
        var topic = CreateTopic();
        var services = CreateServices(Channel.CreateUnbounded<string>());
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("sqs");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));

        // act
        var exception = Assert.Throws<InvalidEventMessageCursorException>(() =>
            broker.SubscribeAsync(
                EmptySubscriptionFieldContext.Instance,
                [topic],
                cursor: "anything",
                cts.Token));

        // assert
        Assert.Equal(InvalidEventMessageCursorException.DefaultMessage, exception.Message);
    }

    [Fact]
    public async Task Subscribe_Should_CloseConsumerCleanly_When_CancellationRequested()
    {
        // arrange
        var topic = CreateTopic();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var queues = Channel.CreateUnbounded<string>();
        var services = CreateServices(queues);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("sqs");

        await using var enumerator = broker
            .SubscribeAsync(
                EmptySubscriptionFieldContext.Instance,
                [topic],
                cursor: null,
                cts.Token)
            .GetAsyncEnumerator(cts.Token);
        var pending = enumerator.MoveNextAsync().AsTask();
        var queueUrl = await queues.Reader.ReadAsync(cts.Token);

        // act
        await cts.CancelAsync();
        await broker.DisposeAsync();

        // assert
        Assert.False(await pending);
        Assert.Throws<ObjectDisposedException>(() =>
            broker.SubscribeAsync(
                EmptySubscriptionFieldContext.Instance,
                [topic],
                cursor: null,
                CancellationToken.None));

        using var cleanupCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await fixture.WaitForQueueDeletedAsync(queueUrl, cleanupCts.Token);
        Assert.False(await fixture.QueueExistsAsync(queueUrl, cleanupCts.Token));
    }

    [Fact]
    public async Task DisposeAsync_Should_CompleteAfterTheCall_When_SubscriptionCallIsInFlight()
    {
        // arrange
        var topic = CreateTopic();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var queues = Channel.CreateUnbounded<string>();
        using var handler = new HoldingHandler();
        // a withheld response is released when the test runs out of time
        await using var releaseOnTimeout = cts.Token.Register(handler.Release);
        using var httpClient = new HttpClient(handler);
        var services = new ServiceCollection();
        services.AddAmazonSqsEventStreamBroker(
            "sqs",
            o =>
            {
                o.Credentials = fixture.CreateCredentials();
                o.WaitTimeSeconds = 1;
                o.OnQueueReady = queueUrl => queues.Writer.TryWrite(queueUrl);
                o.ConfigureClient = () => new AmazonSQSConfig
                {
                    ServiceURL = fixture.ServiceUrl,
                    AuthenticationRegion = fixture.Region,
                    HttpClientFactory = new SingleHttpClientFactory(httpClient)
                };
            });
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("sqs");

        await using var enumerator = broker
            .SubscribeAsync(
                EmptySubscriptionFieldContext.Instance,
                [topic],
                cursor: null,
                cts.Token)
            .GetAsyncEnumerator(cts.Token);
        var pending = enumerator.MoveNextAsync().AsTask();
        await queues.Reader.ReadAsync(cts.Token);
        // the response of the subscription's receive call is withheld, so the call stays in flight
        handler.HoldNextResponse();
        await handler.Held.WaitAsync(cts.Token);

        // act
        var disposal = broker.DisposeAsync().AsTask();
        var completedFirst = await Task.WhenAny(
            disposal,
            Task.Delay(TimeSpan.FromMilliseconds(500), cts.Token));
        handler.Release();
        await disposal.WaitAsync(cts.Token);
        var hasEvent = await pending.WaitAsync(cts.Token);

        // assert
        Assert.NotSame(disposal, completedFirst);
        Assert.False(hasEvent);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_Throw_When_SnsTopicIsMissing()
    {
        // arrange
        var topic = CreateTopic();
        var prefix = CreateQueuePrefix();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices(
            Channel.CreateUnbounded<string>(),
            new Dictionary<string, string> { [topic] = CreateMissingTopicArn() },
            queueNamePrefix: prefix);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("sqs");

        // act
        var start = broker
            .StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [topic],
                cursor: null,
                cts.Token)
            .AsTask();

        // assert
        await Assert.ThrowsAsync<NotFoundException>(() => start);
        Assert.Empty(await fixture.ListQueueUrlsAsync(prefix, cts.Token));
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_DeleteCreatedResources_When_SecondSnsTopicIsMissing()
    {
        // arrange
        var topicA = CreateTopic();
        var topicB = CreateTopic();
        var prefix = CreateQueuePrefix();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var topicArnA = await fixture.CreateTopicAsync(topicA, cts.Token);
        var services = CreateServices(
            Channel.CreateUnbounded<string>(),
            new Dictionary<string, string>
            {
                [topicA] = topicArnA,
                [topicB] = CreateMissingTopicArn()
            },
            queueNamePrefix: prefix);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("sqs");

        // act
        var start = broker
            .StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [topicA, topicB],
                cursor: null,
                cts.Token)
            .AsTask();

        // assert
        await Assert.ThrowsAsync<NotFoundException>(() => start);
        Assert.Empty(await fixture.ListQueueUrlsAsync(prefix, cts.Token));
        Assert.Empty(await fixture.ListSubscriptionArnsAsync(topicArnA, cts.Token));
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_DeliverPublishedMessage_When_Started()
    {
        // arrange
        var topic = CreateTopic();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var topicArn = await fixture.CreateTopicAsync(topic, cts.Token);
        var services = CreateServices(
            Channel.CreateUnbounded<string>(),
            new Dictionary<string, string> { [topic] = topicArn },
            throwOnChannel: true);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("sqs");
        await using var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [topic],
            cursor: null,
            cts.Token);
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        // act
        await fixture.PublishToTopicAsync(topicArn, """{"id":1}""", cts.Token);

        // assert
        var hasMessage = await enumerator
            .MoveNextAsync()
            .AsTask()
            .WaitAsync(TimeSpan.FromSeconds(30), cts.Token);
        Assert.True(hasMessage);
        using var message = enumerator.Current;
        Assert.Equal("""{"id":1}""", Encoding.UTF8.GetString(message.Body));
        Assert.Equal(0, message.Cursor.Length);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_DeliverMessagesFromEveryTopic_When_MultipleTopicsStarted()
    {
        // arrange
        var topicA = CreateTopic();
        var topicB = CreateTopic();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var topicArnA = await fixture.CreateTopicAsync(topicA, cts.Token);
        var topicArnB = await fixture.CreateTopicAsync(topicB, cts.Token);
        var services = CreateServices(
            Channel.CreateUnbounded<string>(),
            new Dictionary<string, string>
            {
                [topicA] = topicArnA,
                [topicB] = topicArnB
            });
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("sqs");
        await using var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [topicA, topicB],
            cursor: null,
            cts.Token);
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        // act
        await fixture.PublishToTopicAsync(topicArnA, """{"id":1}""", cts.Token);
        await fixture.PublishToTopicAsync(topicArnB, """{"id":2}""", cts.Token);

        // assert
        var bodies = await ReadBodiesAsync(enumerator, count: 2)
            .WaitAsync(TimeSpan.FromSeconds(30), cts.Token);
        Assert.Equal(["""{"id":1}""", """{"id":2}"""], bodies.Order());
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_Throw_When_TokenIsCancelled()
    {
        // arrange
        var topic = CreateTopic();
        var prefix = CreateQueuePrefix();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var topicArn = await fixture.CreateTopicAsync(topic, cts.Token);
        var services = CreateServices(
            Channel.CreateUnbounded<string>(),
            new Dictionary<string, string> { [topic] = topicArn },
            queueNamePrefix: prefix);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("sqs");
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        // act
        var start = broker
            .StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [topic],
                cursor: null,
                cancelled.Token)
            .AsTask();

        // assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.Empty(await fixture.ListQueueUrlsAsync(prefix, cts.Token));
        Assert.Empty(await fixture.ListSubscriptionArnsAsync(topicArn, cts.Token));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task DisposeAsync_Should_DeleteQueuesAndSubscriptions_When_StartedSubscriptionIsNeverRead(
        int topicCount)
    {
        // arrange
        var topics = Enumerable.Range(0, topicCount).Select(_ => CreateTopic()).ToArray();
        var prefix = CreateQueuePrefix();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var topicArns = new Dictionary<string, string>();

        foreach (var topic in topics)
        {
            topicArns[topic] = await fixture.CreateTopicAsync(topic, cts.Token);
        }

        var services = CreateServices(
            Channel.CreateUnbounded<string>(),
            topicArns,
            queueNamePrefix: prefix);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("sqs");
        var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            topics,
            cursor: null,
            cts.Token);
        var startedQueues = await fixture.ListQueueUrlsAsync(prefix, cts.Token);

        // act
        await subscription.DisposeAsync();

        // assert
        Assert.Equal(topicCount, startedQueues.Length);
        Assert.Empty(await fixture.ListQueueUrlsAsync(prefix, cts.Token));

        foreach (var topicArn in topicArns.Values)
        {
            Assert.Empty(await fixture.ListSubscriptionArnsAsync(topicArn, cts.Token));
        }
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_DeleteQueue_When_SetQueuePolicyFails()
    {
        // arrange
        var topic = CreateTopic();
        var prefix = CreateQueuePrefix();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var topicArn = await fixture.CreateTopicAsync(topic, cts.Token);
        using var handler = new FaultingHandler { FailedOperation = "SetQueueAttributes" };
        using var httpClient = new HttpClient(handler);
        await using var provider = CreateFaultingServices(
                topicArn,
                prefix,
                httpClient,
                notificationHttpClient: null,
                timeProvider: null)
            .BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("sqs");

        // act
        var start = broker
            .StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [topic],
                cursor: null,
                cts.Token)
            .AsTask();

        // assert
        var exception = await Assert.ThrowsAsync<AmazonSQSException>(() => start);
        Assert.Equal("rejected", exception.Message);
        Assert.Empty(await fixture.ListQueueUrlsAsync(prefix, cts.Token));
    }

    [Theory]
    [InlineData(null, 9, 2)]
    [InlineData(2, 1, 2)]
    public async Task StartSubscriptionAsync_Should_ThrowStartFailureAfterTeardownTimeout_When_QueueDeletionDoesNotAnswer(
        int? teardownTimeoutSeconds,
        int pendingSeconds,
        int remainingSeconds)
    {
        // arrange
        var topic = CreateTopic();
        var prefix = CreateQueuePrefix();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var topicArn = await fixture.CreateTopicAsync(topic, cts.Token);
        var timeProvider = new FakeTimeProvider();
        using var handler = new FaultingHandler
        {
            FailedOperation = "SetQueueAttributes",
            HungOperation = "DeleteQueue"
        };
        using var httpClient = new HttpClient(handler);
        var services = CreateFaultingServices(
            topicArn,
            prefix,
            httpClient,
            notificationHttpClient: null,
            timeProvider);

        if (teardownTimeoutSeconds is { } seconds)
        {
            services.Configure<AmazonSqsEventStreamOptions>(
                "sqs",
                o => o.TeardownTimeout = TimeSpan.FromSeconds(seconds));
        }

        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("sqs");
        var start = broker
            .StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [topic],
                cursor: null,
                cts.Token)
            .AsTask();
        await handler.Reached.WaitAsync(cts.Token);

        // act
        timeProvider.Advance(TimeSpan.FromSeconds(pendingSeconds));
        var completedEarly = start.IsCompleted || handler.HungCallCancelled.IsCompleted;
        timeProvider.Advance(TimeSpan.FromSeconds(remainingSeconds));

        // assert
        Assert.False(completedEarly);
        var exception = await Assert.ThrowsAsync<AmazonSQSException>(
            () => start.WaitAsync(TimeSpan.FromSeconds(5), cts.Token));
        Assert.Equal("rejected", exception.Message);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_WaitForQueueDeletion_When_TeardownTimeoutIsInfinite()
    {
        // arrange
        var topic = CreateTopic();
        var prefix = CreateQueuePrefix();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var topicArn = await fixture.CreateTopicAsync(topic, cts.Token);
        var timeProvider = new FakeTimeProvider();
        using var handler = new FaultingHandler
        {
            FailedOperation = "SetQueueAttributes",
            HungOperation = "DeleteQueue"
        };
        using var httpClient = new HttpClient(handler);
        var services = CreateFaultingServices(
            topicArn,
            prefix,
            httpClient,
            notificationHttpClient: null,
            timeProvider);
        services.Configure<AmazonSqsEventStreamOptions>(
            "sqs",
            o => o.TeardownTimeout = Timeout.InfiniteTimeSpan);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("sqs");
        var start = broker
            .StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [topic],
                cursor: null,
                cts.Token)
            .AsTask();
        await handler.Reached.WaitAsync(cts.Token);

        // act
        timeProvider.Advance(TimeSpan.FromHours(5));
        var completedEarly = start.IsCompleted || handler.HungCallCancelled.IsCompleted;
        handler.Release();

        // assert
        Assert.False(completedEarly);
        var exception = await Assert.ThrowsAsync<AmazonSQSException>(
            () => start.WaitAsync(cts.Token));
        Assert.Equal("rejected", exception.Message);
        Assert.Empty(await fixture.ListQueueUrlsAsync(prefix, cts.Token));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1000)]
    public async Task Create_Should_Throw_When_TeardownTimeoutIsNotPositive(
        int teardownTimeoutMilliseconds)
    {
        // arrange
        var services = CreateServices(Channel.CreateUnbounded<string>());
        services.Configure<AmazonSqsEventStreamOptions>(
            "sqs",
            o => o.TeardownTimeout = TimeSpan.FromMilliseconds(teardownTimeoutMilliseconds));
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();

        // act
        var exception = Assert.Throws<InvalidOperationException>(() => factory.Create("sqs"));

        // assert
        var validation = Assert.IsType<InvalidOperationException>(exception.InnerException);
        Assert.Equal(
            "Amazon SQS teardown timeout must be greater than zero or infinite.",
            validation.Message);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_Throw_When_ServerDoesNotAnswer()
    {
        // arrange
        var topic = CreateTopic();
        var prefix = CreateQueuePrefix();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var handler = new FaultingHandler { HungOperation = "CreateQueue" };
        using var httpClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMilliseconds(500)
        };
        await using var provider = CreateFaultingServices(
                CreateMissingTopicArn(),
                prefix,
                httpClient,
                notificationHttpClient: null,
                timeProvider: null)
            .BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("sqs");

        // act
        var start = broker
            .StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [topic],
                cursor: null,
                cts.Token)
            .AsTask();

        // assert
        await Assert.ThrowsAsync<TimeoutException>(
            () => start.WaitAsync(TimeSpan.FromSeconds(30), cts.Token));
        Assert.Empty(await fixture.ListQueueUrlsAsync(prefix, cts.Token));
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_DeleteQueue_When_CancelledAfterQueueIsCreated()
    {
        // arrange
        var topic = CreateTopic();
        var prefix = CreateQueuePrefix();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var topicArn = await fixture.CreateTopicAsync(topic, cts.Token);
        using var handler = new FaultingHandler { HungOperation = "GetQueueAttributes" };
        using var httpClient = new HttpClient(handler);
        await using var provider = CreateFaultingServices(
                topicArn,
                prefix,
                httpClient,
                notificationHttpClient: null,
                timeProvider: null)
            .BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("sqs");
        using var startCts = new CancellationTokenSource();
        var start = broker
            .StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [topic],
                cursor: null,
                startCts.Token)
            .AsTask();
        await handler.Reached.WaitAsync(cts.Token);

        // act
        await startCts.CancelAsync();

        // assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.Empty(await fixture.ListQueueUrlsAsync(prefix, cts.Token));
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_DeleteQueue_When_CreateQueueIsAbandoned()
    {
        // arrange
        var topic = CreateTopic();
        var prefix = CreateQueuePrefix();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var topicArn = await fixture.CreateTopicAsync(topic, cts.Token);
        using var handler = new FaultingHandler { AbandonedOperation = "CreateQueue" };
        using var httpClient = new HttpClient(handler);
        await using var provider = CreateFaultingServices(
                topicArn,
                prefix,
                httpClient,
                notificationHttpClient: null,
                timeProvider: null)
            .BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("sqs");
        using var startCts = new CancellationTokenSource();
        var start = broker
            .StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [topic],
                cursor: null,
                startCts.Token)
            .AsTask();
        await handler.Reached.WaitAsync(cts.Token);

        // act
        await startCts.CancelAsync();

        // assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.Empty(await fixture.ListQueueUrlsAsync(prefix, cts.Token));
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_DeleteSubscription_When_SnsSubscribeIsAbandoned()
    {
        // arrange
        var topic = CreateTopic();
        var prefix = CreateQueuePrefix();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var topicArn = await fixture.CreateTopicAsync(topic, cts.Token);
        using var handler = new FaultingHandler { AbandonedOperation = "Subscribe" };
        using var httpClient = new HttpClient(handler);
        await using var provider = CreateFaultingServices(
                topicArn,
                prefix,
                queueHttpClient: null,
                httpClient,
                timeProvider: null)
            .BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("sqs");
        using var startCts = new CancellationTokenSource();
        var start = broker
            .StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [topic],
                cursor: null,
                startCts.Token)
            .AsTask();
        await handler.Reached.WaitAsync(cts.Token);

        // act
        await startCts.CancelAsync();

        // assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.Empty(await fixture.ListQueueUrlsAsync(prefix, cts.Token));
        Assert.Empty(await fixture.ListSubscriptionArnsAsync(topicArn, cts.Token));
    }

    private ServiceCollection CreateServices(
        Channel<string> queueUrls,
        IReadOnlyDictionary<string, string>? topicArns = null,
        bool throwOnChannel = false,
        string? queueNamePrefix = null)
    {
        var services = new ServiceCollection();
        services.AddAmazonSqsEventStreamBroker(
            "sqs",
            o =>
            {
                o.ServiceUrl = fixture.ServiceUrl;
                o.Region = fixture.Region;
                o.Credentials = fixture.CreateCredentials();
                o.WaitTimeSeconds = 1;
                o.VisibilityTimeoutSeconds = 5;
                o.OnQueueReady = queueUrl => queueUrls.Writer.TryWrite(queueUrl);
                o.ResolveTopicArn = topicArns is null ? null : topic => topicArns[topic];

                if (queueNamePrefix is not null)
                {
                    o.QueueNamePrefix = queueNamePrefix;
                }

                if (throwOnChannel)
                {
                    o.CreateMessageChannel =
                        () => throw new InvalidOperationException(
                            "A channel should not be created for one topic.");
                }
            });
        return services;
    }

    private ServiceCollection CreateFaultingServices(
        string topicArn,
        string queueNamePrefix,
        HttpClient? queueHttpClient,
        HttpClient? notificationHttpClient,
        TimeProvider? timeProvider)
    {
        var services = new ServiceCollection();

        if (timeProvider is not null)
        {
            services.AddSingleton(timeProvider);
        }

        services.AddAmazonSqsEventStreamBroker(
            "sqs",
            o =>
            {
                o.Credentials = fixture.CreateCredentials();
                o.WaitTimeSeconds = 1;
                o.QueueNamePrefix = queueNamePrefix;
                o.ResolveTopicArn = _ => topicArn;
                o.ConfigureClient = () =>
                {
                    var config = new AmazonSQSConfig
                    {
                        ServiceURL = fixture.ServiceUrl,
                        AuthenticationRegion = fixture.Region,
                        MaxErrorRetry = 0
                    };

                    if (queueHttpClient is not null)
                    {
                        config.HttpClientFactory = new SingleHttpClientFactory(queueHttpClient);
                    }

                    return config;
                };
                o.ConfigureNotificationClient = () =>
                {
                    var config = new AmazonSimpleNotificationServiceConfig
                    {
                        ServiceURL = fixture.ServiceUrl,
                        AuthenticationRegion = fixture.Region,
                        MaxErrorRetry = 0
                    };

                    if (notificationHttpClient is not null)
                    {
                        config.HttpClientFactory =
                            new SingleHttpClientFactory(notificationHttpClient);
                    }

                    return config;
                };
            });
        return services;
    }

    private static async Task<string[]> ReadQueueUrlsAsync(
        ChannelReader<string> queueUrls,
        int count,
        CancellationToken cancellationToken)
    {
        var result = new string[count];

        for (var i = 0; i < count; i++)
        {
            result[i] = await queueUrls.ReadAsync(cancellationToken);
        }

        return result;
    }

    private static async Task<string[]> ReadBodiesAsync(IAsyncEnumerator<EventMessage> enumerator, int count)
    {
        var bodies = new List<string>();

        for (var i = 0; i < count; i++)
        {
            Assert.True(await enumerator.MoveNextAsync());
            using var message = enumerator.Current;
            bodies.Add(Encoding.UTF8.GetString(message.Body));
            Assert.Equal(0, message.Cursor.Length);
        }

        return [.. bodies];
    }

    private static string CreateTopic()
        => "fusion-" + Guid.NewGuid().ToString("N");

    private static string CreateQueuePrefix()
        => "q" + Guid.NewGuid().ToString("N")[..12];

    private static string CreateMissingTopicArn()
        => "arn:aws:sns:us-east-1:000000000000:missing-" + Guid.NewGuid().ToString("N");

    private sealed class EmptySubscriptionFieldContext : ISubscriptionFieldContext
    {
        public static readonly EmptySubscriptionFieldContext Instance = new();

        private EmptySubscriptionFieldContext()
        {
        }

        public IReadOnlyDictionary<string, IValueNode> Arguments { get; } =
            new Dictionary<string, IValueNode>();

        public bool RequiresCursor => true;
    }

    private sealed class HoldingHandler() : DelegatingHandler(new SocketsHttpHandler())
    {
        private readonly TaskCompletionSource _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _holdNextResponse;

        public Task Held => _held.Task;

        public void HoldNextResponse() => Volatile.Write(ref _holdNextResponse, 1);

        public void Release() => _released.TrySetResult();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);

            if (Interlocked.Exchange(ref _holdNextResponse, 0) == 1)
            {
                _held.TrySetResult();
                await _released.Task;
            }

            return response;
        }
    }

    private sealed class FaultingHandler() : DelegatingHandler(new SocketsHttpHandler())
    {
        private readonly TaskCompletionSource _hungCallCancelled =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource _reached =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource _released =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string? AbandonedOperation { get; init; }

        public string? FailedOperation { get; init; }

        public string? HungOperation { get; init; }

        public Task HungCallCancelled => _hungCallCancelled.Task;

        public Task Reached => _reached.Task;

        public void Release() => _released.TrySetResult();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var operation = await GetOperationAsync(request, cancellationToken);

            if (operation == HungOperation)
            {
                _reached.TrySetResult();

                try
                {
                    await _released.Task.WaitAsync(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    _hungCallCancelled.TrySetResult();
                    throw;
                }
            }

            if (operation == FailedOperation)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent(
                        """{"__type":"InvalidParameterValue","message":"rejected"}""",
                        Encoding.UTF8,
                        "application/x-amz-json-1.0")
                };
            }

            var response = await base.SendAsync(request, cancellationToken);

            if (operation == AbandonedOperation)
            {
                response.Dispose();
                _reached.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            return response;
        }

        private static async Task<string> GetOperationAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Headers.TryGetValues("X-Amz-Target", out var targets))
            {
                var target = targets.Single();
                return target[(target.LastIndexOf('.') + 1)..];
            }

            const string actionPrefix = "Action=";
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);

            return body
                .Split('&')
                .Single(p => p.StartsWith(actionPrefix, StringComparison.Ordinal))
                [actionPrefix.Length..];
        }
    }

    private sealed class SingleHttpClientFactory(HttpClient httpClient) : HttpClientFactory
    {
        public override HttpClient CreateHttpClient(IClientConfig clientConfig) => httpClient;

        public override bool UseSDKHttpClientCaching(IClientConfig clientConfig) => false;

        public override bool DisposeHttpClientsAfterUse(IClientConfig clientConfig) => false;
    }
}
