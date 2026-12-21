using System.Net;
using System.Net.Sockets;
using System.Text;
using HotChocolate.Language;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace HotChocolate.Fusion.Subscriptions.Redis;

public sealed class RedisEventStreamBrokerTests(RedisFixture fixture)
{
    [Fact]
    public async Task ReadEventsAsync_Should_MergeAllChannelsIntoOneStream_When_MultipleTopicsSubscribed()
    {
        // arrange
        fixture.SkipWhenUnavailable();
        var channelA = fixture.NextChannel();
        var channelB = fixture.NextChannel();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices();
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("redis");
        await using var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [channelA, channelB],
            cursor: null,
            cts.Token);
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        // act
        await fixture.PublishAsync(channelA, """{"id":1}""", cts.Token);
        await fixture.PublishAsync(channelB, """{"id":2}""", cts.Token);

        // assert
        var events = await ReadBodiesAsync(enumerator, count: 2)
            .WaitAsync(TimeSpan.FromSeconds(30), cts.Token);
        Assert.Equal(["""{"id":1}""", """{"id":2}"""], events.Order());
    }

    [Fact]
    public async Task ReadEventsAsync_Should_DeliverEveryEventToEachSubscriber_When_TwoConcurrentSubscribers()
    {
        // arrange
        fixture.SkipWhenUnavailable();
        var channel = fixture.NextChannel();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices();
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var brokerA = factory.Create("redis");
        await using var brokerB = factory.Create("redis");
        await using var subscriptionA = await brokerA.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [channel],
            cursor: null,
            cts.Token);
        await using var subscriptionB = await brokerB.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [channel],
            cursor: null,
            cts.Token);
        await using var enumeratorA = subscriptionA
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);
        await using var enumeratorB = subscriptionB
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        // act
        await fixture.PublishAsync(channel, """{"id":1}""", cts.Token);

        // assert
        var hasMessageA = await enumeratorA
            .MoveNextAsync()
            .AsTask()
            .WaitAsync(TimeSpan.FromSeconds(30), cts.Token);
        Assert.True(hasMessageA);
        using var messageA = enumeratorA.Current;
        var hasMessageB = await enumeratorB
            .MoveNextAsync()
            .AsTask()
            .WaitAsync(TimeSpan.FromSeconds(30), cts.Token);
        Assert.True(hasMessageB);
        using var messageB = enumeratorB.Current;
        Assert.Equal("""{"id":1}""", Encoding.UTF8.GetString(messageA.Body));
        Assert.Equal("""{"id":1}""", Encoding.UTF8.GetString(messageB.Body));
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_ThrowInvalidCursor_When_CursorSupplied()
    {
        // arrange
        fixture.SkipWhenUnavailable();
        var channel = fixture.NextChannel();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices();
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("redis");

        // act
        var exception = await Assert.ThrowsAsync<InvalidEventMessageCursorException>(
            async () => await broker.StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [channel],
                cursor: "anything",
                cts.Token));

        // assert
        Assert.Equal(InvalidEventMessageCursorException.DefaultMessage, exception.Message);
    }

    [Fact]
    public async Task ReadEventsAsync_Should_CloseConsumerCleanly_When_CancellationRequested()
    {
        // arrange
        fixture.SkipWhenUnavailable();
        var channel = fixture.NextChannel();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices();
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("redis");
        await using var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [channel],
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
                [channel],
                cursor: null,
                CancellationToken.None));
    }

    [Fact]
    public async Task DisposeAsync_Should_NotDisposeConnectionMultiplexer_When_CallerSupplied()
    {
        // arrange
        fixture.SkipWhenUnavailable();
        await using var multiplexer = await ConnectionMultiplexer.ConnectAsync(fixture.ConnectionString);
        var services = new ServiceCollection();
        services.AddRedisEventStreamBroker(
            "redis",
            o => o.ConnectionMultiplexer = multiplexer);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("redis");

        // act
        await broker.DisposeAsync();

        // assert
        Assert.True(multiplexer.IsConnected);
        await multiplexer.GetDatabase().PingAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartSubscriptionAsync_Should_Throw_When_ServerIsUnreachable(
        bool abortOnConnectFail)
    {
        // arrange
        var services = new ServiceCollection();
        services.AddRedisEventStreamBroker(
            "redis",
            o => o.ConfigurationOptions = CreateUnreachableOptions(abortOnConnectFail));
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("redis");

        // act
        var start = broker
            .StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                ["events"],
                cursor: null,
                CancellationToken.None)
            .AsTask();

        // assert
        await Assert.ThrowsAnyAsync<RedisConnectionException>(() => start);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_ThrowAndSubscribeNothing_When_TokenIsCancelled()
    {
        // arrange
        fixture.SkipWhenUnavailable();
        var channel = fixture.NextChannel();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var services = CreateServices();
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("redis");

        // act
        var start = broker
            .StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [channel],
                cursor: null,
                cts.Token)
            .AsTask();

        // assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.Equal(0, await fixture.GetSubscriberCountAsync(channel));
    }

    [Fact]
    public async Task DisposeAsync_Should_ReleaseServerSubscription_When_StartedSubscriptionIsNeverRead()
    {
        // arrange
        fixture.SkipWhenUnavailable();
        var channel = fixture.NextChannel();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices();
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("redis");
        var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [channel],
            cursor: null,
            cts.Token);
        Assert.Equal(1, await fixture.GetSubscriberCountAsync(channel));

        // act
        await subscription.DisposeAsync();

        // assert
        Assert.Equal(0, await fixture.GetSubscriberCountAsync(channel));
    }

    [Fact]
    public async Task DisposeAsync_Should_ReleaseServerSubscription_When_BrokerIsDisposedWithUnreadSubscription()
    {
        // arrange
        fixture.SkipWhenUnavailable();
        var channel = fixture.NextChannel();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var multiplexer = await ConnectionMultiplexer
            .ConnectAsync(fixture.ConnectionString);
        var services = new ServiceCollection();
        services.AddRedisEventStreamBroker(
            "redis",
            o => o.ConnectionMultiplexer = multiplexer);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        var broker = factory.Create("redis");
        _ = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [channel],
            cursor: null,
            cts.Token);
        Assert.Equal(1, await fixture.GetSubscriberCountAsync(channel));

        // act
        await broker.DisposeAsync();

        // assert
        Assert.Equal(0, await fixture.GetSubscriberCountAsync(channel));
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_DeliverPublishedMessage_When_Started()
    {
        // arrange
        fixture.SkipWhenUnavailable();
        var channel = fixture.NextChannel();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var services = CreateServices();
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("redis");
        await using var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [channel],
            cursor: null,
            cts.Token);
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        // act
        await fixture.PublishAsync(channel, """{"id":1}""", cts.Token);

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
    public async Task ReadEventsAsync_Should_DeliverPublishedMessage_When_StartTokenIsCancelledAfterStart()
    {
        // arrange
        fixture.SkipWhenUnavailable();
        var channel = fixture.NextChannel();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var startCts = new CancellationTokenSource();
        var services = CreateServices();
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create("redis");
        await using var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [channel],
            cursor: null,
            startCts.Token);
        await startCts.CancelAsync();
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        // act
        await fixture.PublishAsync(channel, """{"id":1}""", cts.Token);

        // assert
        var hasMessage = await enumerator
            .MoveNextAsync()
            .AsTask()
            .WaitAsync(TimeSpan.FromSeconds(30), cts.Token);
        Assert.True(hasMessage);
        using var message = enumerator.Current;
        Assert.Equal("""{"id":1}""", Encoding.UTF8.GetString(message.Body));
    }

    private ServiceCollection CreateServices()
    {
        var services = new ServiceCollection();
        services.AddRedisEventStreamBroker(
            "redis",
            o => o.Configuration = fixture.ConnectionString);
        return services;
    }

    private static ConfigurationOptions CreateUnreachableOptions(bool abortOnConnectFail)
    {
        var listener = new TcpListener(IPAddress.Loopback, port: 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        return new ConfigurationOptions
        {
            EndPoints = { { "127.0.0.1", port } },
            AbortOnConnectFail = abortOnConnectFail,
            ConnectTimeout = 2000,
            SyncTimeout = 2000,
            AsyncTimeout = 2000
        };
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
}
