using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using CookieCrumble.Resources;
using HotChocolate.Language;
using Microsoft.Extensions.DependencyInjection;
using NATS.Client.Core;
using NATS.Client.JetStream;

namespace HotChocolate.Fusion.Subscriptions.NATS;

public sealed class NatsEventStreamBrokerTests
{
    private readonly NatsResource _natsResource;

    public NatsEventStreamBrokerTests(NatsResource natsResource)
    {
        _natsResource = natsResource;
    }

    [Fact]
    public async Task ReadEventsAsync_Should_DeliverPublishedMessage_When_SingleSubjectRoundTrips()
    {
        // arrange
        var subject = CreateSubject();
        var services = new ServiceCollection();
        services.AddNatsEventStreamBroker(configure: o =>
        {
            o.Url = _natsResource.NatsConnectionString;
            o.CreateMessageChannel =
                () => throw new InvalidOperationException(
                    "A channel should not be created for one subject.");
        });
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create(null);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await using var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [subject],
            cursor: null,
            cts.Token);
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        // act
        await using var pubConn = new NatsConnection(
            new NatsOpts { Url = _natsResource.NatsConnectionString });
        await pubConn.PublishAsync(subject, """{"id":1}"""u8.ToArray(), cancellationToken: cts.Token);

        // assert
        Assert.True(await enumerator.MoveNextAsync());
        using var message = enumerator.Current;
        Assert.Equal("""{"id":1}""", Encoding.UTF8.GetString(message.Body));
        Assert.Equal(0, message.Cursor.Length);
    }

    [Fact]
    public async Task ReadEventsAsync_Should_FanInPublishedMessages_When_MultipleSubjectsRoundTrip()
    {
        // arrange
        var subjectA = CreateSubject();
        var subjectB = CreateSubject();
        var channelCreated = false;
        var services = new ServiceCollection();
        services.AddNatsEventStreamBroker(configure: o =>
        {
            o.Url = _natsResource.NatsConnectionString;
            o.CreateMessageChannel = () =>
            {
                channelCreated = true;
                return NatsEventStreamOptions.CreateBoundedMessageChannel(
                    capacity: 1,
                    BoundedChannelFullMode.Wait);
            };
        });
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create(null);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await using var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [subjectA, subjectB],
            cursor: null,
            cts.Token);
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        // act
        await using var pubConn = new NatsConnection(
            new NatsOpts { Url = _natsResource.NatsConnectionString });
        await pubConn.PublishAsync(subjectA, """{"id":1}"""u8.ToArray(), cancellationToken: cts.Token);
        await pubConn.PublishAsync(subjectB, """{"id":2}"""u8.ToArray(), cancellationToken: cts.Token);

        // assert
        var bodies = new List<string>();

        Assert.True(await enumerator.MoveNextAsync());
        using (var firstMessage = enumerator.Current)
        {
            bodies.Add(Encoding.UTF8.GetString(firstMessage.Body));
        }

        Assert.True(await enumerator.MoveNextAsync());
        using (var secondMessage = enumerator.Current)
        {
            bodies.Add(Encoding.UTF8.GetString(secondMessage.Body));
        }

        Assert.Equal(["""{"id":1}""", """{"id":2}"""], bodies.Order());
        Assert.True(channelCreated);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_Throw_When_CoreNatsReceivesCursor()
    {
        // arrange
        var subject = CreateSubject();
        var services = new ServiceCollection();
        services.AddNatsEventStreamBroker(configure: o =>
            o.Url = _natsResource.NatsConnectionString);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create(null);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        // act
        var exception = await Assert.ThrowsAsync<InvalidEventMessageCursorException>(
            async () => await broker.StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [subject],
                cursor: "MQ==",
                cts.Token));

        // assert
        Assert.Equal(InvalidEventMessageCursorException.DefaultMessage, exception.Message);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_Throw_When_CoreNatsSubjectContainsSpace()
    {
        // arrange
        var subject = CreateSubject() + " x";
        var services = new ServiceCollection();
        services.AddNatsEventStreamBroker(configure: o =>
            o.Url = _natsResource.NatsConnectionString);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create(null);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        // act
        var exception = await Assert.ThrowsAsync<NatsException>(
            async () => await broker.StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [subject],
                cursor: null,
                cts.Token));

        // assert
        Assert.Equal("Subject is invalid.", exception.Message);
    }

    [Fact]
    public async Task
        ConfigureConnection_Should_ReceiveOptionsWithSubjectValidation_When_BrokerIsCreated()
    {
        // arrange
        bool? skipSubjectValidation = null;
        var services = new ServiceCollection();
        services.AddNatsEventStreamBroker(configure: o =>
            o.ConfigureConnection = opts =>
            {
                skipSubjectValidation = opts.SkipSubjectValidation;
                return opts;
            });
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();

        // act
        await using var broker = factory.Create(null);

        // assert
        Assert.False(skipSubjectValidation);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_ThrowFixedCursorError_When_JetStreamCursorIsInvalid()
    {
        // arrange
        var subject = CreateSubject();
        var stream = "S" + Guid.NewGuid().ToString("N");
        var services = new ServiceCollection();
        services.AddNatsEventStreamBroker(configure: o =>
        {
            o.Url = _natsResource.NatsConnectionString;
            o.JetStream = new NatsJetStreamOptions
            {
                Stream = stream
            };
        });
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create(null);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        // act
        var exception = await Assert.ThrowsAsync<InvalidEventMessageCursorException>(
            async () => await broker.StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [subject],
                cursor: "not-base64",
                cts.Token));

        // assert
        Assert.Equal(InvalidEventMessageCursorException.DefaultMessage, exception.Message);
    }

    [Fact]
    public async Task ReadEventsAsync_Should_ResumeFromCursor_When_JetStreamCursorProvided()
    {
        // arrange
        var subjectA = CreateSubject();
        var subjectB = CreateSubject();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await using var stream = await _natsResource.CreateStreamAsync(
            [subjectA, subjectB],
            cts.Token);
        var services = new ServiceCollection();
        services.AddNatsEventStreamBroker(configure: o =>
        {
            o.Url = _natsResource.NatsConnectionString;
            o.JetStream = new NatsJetStreamOptions
            {
                Stream = stream.Name
            };
        });
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();

        string capturedCursor;

        // act
        // phase 1: subscribe fresh, read the first event and capture its cursor.
        await using (var broker = factory.Create(null))
        {
            await using var subscription = await broker.StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [subjectA, subjectB],
                cursor: null,
                cts.Token);
            await using var enumerator = subscription
                .ReadEventsAsync(cts.Token)
                .GetAsyncEnumerator(cts.Token);
            await PublishJetStreamAsync(
                _natsResource.NatsConnectionString,
                subjectA,
                """{"id":1}"""u8.ToArray(),
                cts.Token);

            Assert.True(await enumerator.MoveNextAsync());
            using var firstMessage = enumerator.Current;
            Assert.Equal("""{"id":1}""", Encoding.UTF8.GetString(firstMessage.Body));
            capturedCursor = Encoding.UTF8.GetString(firstMessage.Cursor);
        }

        // publish a gap event while no subscriber is connected.
        await PublishJetStreamAsync(
            _natsResource.NatsConnectionString,
            subjectB,
            """{"id":2}"""u8.ToArray(),
            cts.Token);

        // phase 2: resume from the captured cursor and recover the missed gap event.
        await using (var broker = factory.Create(null))
        {
            await using var subscription = await broker.StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [subjectA, subjectB],
                cursor: capturedCursor,
                cts.Token);
            await using var enumerator = subscription
                .ReadEventsAsync(cts.Token)
                .GetAsyncEnumerator(cts.Token);

            // assert
            Assert.True(await enumerator.MoveNextAsync());
            using var resumed = enumerator.Current;
            Assert.Equal("""{"id":2}""", Encoding.UTF8.GetString(resumed.Body));
        }
    }

    [Fact]
    public async Task ReadEventsAsync_Should_OnlyDeliverNewEvents_When_FreshJetStreamSubscribe()
    {
        // arrange
        var subject = CreateSubject();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await using var stream = await _natsResource.CreateStreamAsync([subject], cts.Token);

        // a historic event is retained before the subscription is established.
        await PublishJetStreamAsync(
            _natsResource.NatsConnectionString,
            subject,
            """{"id":1}"""u8.ToArray(),
            cts.Token);

        var services = new ServiceCollection();
        services.AddNatsEventStreamBroker(configure: o =>
        {
            o.Url = _natsResource.NatsConnectionString;
            o.JetStream = new NatsJetStreamOptions
            {
                Stream = stream.Name
            };
        });
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create(null);

        // act
        await using var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [subject],
            cursor: null,
            cts.Token);
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);
        await PublishJetStreamAsync(
            _natsResource.NatsConnectionString,
            subject,
            """{"id":2}"""u8.ToArray(),
            cts.Token);

        // assert
        // the fresh subscription skips the retained history and only sees the new event.
        Assert.True(await enumerator.MoveNextAsync());
        using var message = enumerator.Current;
        Assert.Equal("""{"id":2}""", Encoding.UTF8.GetString(message.Body));
    }

    [Fact]
    public async Task ReadEventsAsync_Should_FanOutToAllSubscribers_When_MultipleConcurrentJetStreamSubscriptions()
    {
        // arrange
        var subject = CreateSubject();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await using var stream = await _natsResource.CreateStreamAsync([subject], cts.Token);
        var services = new ServiceCollection();
        services.AddNatsEventStreamBroker(configure: o =>
        {
            o.Url = _natsResource.NatsConnectionString;
            o.JetStream = new NatsJetStreamOptions
            {
                Stream = stream.Name
            };
        });
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var brokerA = factory.Create(null);
        await using var brokerB = factory.Create(null);

        await using var subscriptionA = await brokerA.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [subject],
            cursor: null,
            cts.Token);
        await using var subscriptionB = await brokerB.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [subject],
            cursor: null,
            cts.Token);
        await using var enumeratorA = subscriptionA
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);
        await using var enumeratorB = subscriptionB
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        // act
        await PublishJetStreamAsync(
            _natsResource.NatsConnectionString,
            subject,
            """{"id":1}"""u8.ToArray(),
            cts.Token);
        await PublishJetStreamAsync(
            _natsResource.NatsConnectionString,
            subject,
            """{"id":2}"""u8.ToArray(),
            cts.Token);

        // assert
        // both concurrent subscriptions receive the full event stream, not a load-balanced share.
        var bodiesA = await ReadTwoBodiesAsync(enumeratorA);
        var bodiesB = await ReadTwoBodiesAsync(enumeratorB);

        Assert.Equal(["""{"id":1}""", """{"id":2}"""], bodiesA);
        Assert.Equal(["""{"id":1}""", """{"id":2}"""], bodiesB);
    }

    private static async Task<List<string>> ReadTwoBodiesAsync(
        IAsyncEnumerator<EventMessage> enumerator)
    {
        var bodies = new List<string>();

        Assert.True(await enumerator.MoveNextAsync());
        using (var firstMessage = enumerator.Current)
        {
            bodies.Add(Encoding.UTF8.GetString(firstMessage.Body));
        }

        Assert.True(await enumerator.MoveNextAsync());
        using (var secondMessage = enumerator.Current)
        {
            bodies.Add(Encoding.UTF8.GetString(secondMessage.Body));
        }

        return bodies;
    }

    [Fact]
    public async Task DisposeAsync_Should_DisposeBrokerConnection_When_BrokerIsDisposed()
    {
        // arrange
        var subject = CreateSubject();
        var services = new ServiceCollection();
        services.AddNatsEventStreamBroker(configure: o =>
            o.Url = _natsResource.NatsConnectionString);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await using (var broker = factory.Create(null))
        {
            await using var subscription = await broker.StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [subject],
                cursor: null,
                cts.Token);
            await using var enumerator = subscription
                .ReadEventsAsync(cts.Token)
                .GetAsyncEnumerator(cts.Token);
            var pending = enumerator.MoveNextAsync().AsTask();

            await broker.DisposeAsync();

            // Disposing the broker cancels its active subscriptions. The short
            // timeout attributes the cancellation to the broker disposal rather
            // than the test-wide token, and fails fast if it does not happen.
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => pending.WaitAsync(TimeSpan.FromSeconds(5), cts.Token));
        }

        await using (var broker = factory.Create(null))
        {
            await using var subscription = await broker.StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [subject],
                cursor: null,
                cts.Token);
            await using var enumerator = subscription
                .ReadEventsAsync(cts.Token)
                .GetAsyncEnumerator(cts.Token);

            await using var pubConn = new NatsConnection(
                new NatsOpts { Url = _natsResource.NatsConnectionString });
            await pubConn.PublishAsync(subject, """{"id":4}"""u8.ToArray(), cancellationToken: cts.Token);

            Assert.True(await enumerator.MoveNextAsync());
            using var message = enumerator.Current;
            Assert.Equal("""{"id":4}""", Encoding.UTF8.GetString(message.Body));
        }
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_Throw_When_JetStreamStreamIsMissing()
    {
        // arrange
        var subject = CreateSubject();
        var stream = "S" + Guid.NewGuid().ToString("N");
        var services = new ServiceCollection();
        services.AddNatsEventStreamBroker(configure: o =>
        {
            o.Url = _natsResource.NatsConnectionString;
            o.JetStream = new NatsJetStreamOptions
            {
                Stream = stream
            };
        });
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create(broker: null);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        // act
        var start = broker
            .StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [subject],
                cursor: null,
                cts.Token)
            .AsTask();

        // assert
        var exception = await Assert.ThrowsAsync<NatsJSApiException>(() => start);
        Assert.Equal(404, exception.Error.Code);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_DeliverPublishedMessage_When_Started()
    {
        // arrange
        var subject = CreateSubject();
        var services = new ServiceCollection();
        services.AddNatsEventStreamBroker(configure: o =>
            o.Url = _natsResource.NatsConnectionString);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create(broker: null);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [subject],
            cursor: null,
            cts.Token);
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        // act
        await using var pubConn = new NatsConnection(
            new NatsOpts { Url = _natsResource.NatsConnectionString });
        await pubConn.PublishAsync(
            subject,
            """{"id":1}"""u8.ToArray(),
            cancellationToken: cts.Token);

        // assert
        var hasMessage = await enumerator
            .MoveNextAsync()
            .AsTask()
            .WaitAsync(TimeSpan.FromSeconds(30), cts.Token);
        Assert.True(hasMessage);
        using var message = enumerator.Current;
        Assert.Equal("""{"id":1}""", Encoding.UTF8.GetString(message.Body));
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_Throw_When_ServerIsUnreachable()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddNatsEventStreamBroker(configure: o => o.Url = CreateUnreachableUrl());
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create(broker: null);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        // act
        var start = broker
            .StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [CreateSubject()],
                cursor: null,
                cts.Token)
            .AsTask();

        // assert
        await Assert.ThrowsAsync<NatsException>(() => start);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_Throw_When_ServerDoesNotAnswerPing()
    {
        // arrange
        using var server = new UnresponsiveNatsServer();
        var services = new ServiceCollection();
        services.AddNatsEventStreamBroker(configure: o =>
        {
            o.Url = server.Url;
            o.ConfigureConnection = opts => opts with
            {
                ConnectTimeout = TimeSpan.FromMilliseconds(500),
                RequestTimeout = TimeSpan.FromMilliseconds(500)
            };
        });
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create(broker: null);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        // act
        var start = broker
            .StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [CreateSubject()],
                cursor: null,
                cts.Token)
            .AsTask();

        // assert
        var exception = await Assert.ThrowsAsync<TimeoutException>(() => start);
        Assert.Equal("The NATS subscription could not be established in time.", exception.Message);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_DeliverPublishedMessage_When_TimeoutsAreInfinite()
    {
        // arrange
        var subject = CreateSubject();
        var services = new ServiceCollection();
        services.AddNatsEventStreamBroker(configure: o =>
        {
            o.Url = _natsResource.NatsConnectionString;
            o.ConfigureConnection = opts => opts with
            {
                ConnectTimeout = Timeout.InfiniteTimeSpan,
                RequestTimeout = Timeout.InfiniteTimeSpan
            };
        });
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create(broker: null);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [subject],
            cursor: null,
            cts.Token);
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        // act
        await using var pubConn = new NatsConnection(
            new NatsOpts { Url = _natsResource.NatsConnectionString });
        await pubConn.PublishAsync(
            subject,
            """{"id":1}"""u8.ToArray(),
            cancellationToken: cts.Token);

        // assert
        var hasMessage = await enumerator
            .MoveNextAsync()
            .AsTask()
            .WaitAsync(TimeSpan.FromSeconds(30), cts.Token);
        Assert.True(hasMessage);
        using var message = enumerator.Current;
        Assert.Equal("""{"id":1}""", Encoding.UTF8.GetString(message.Body));
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_Throw_When_SecondSubjectIsInvalid()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddNatsEventStreamBroker(configure: o =>
            o.Url = _natsResource.NatsConnectionString);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create(broker: null);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        // act
        var start = broker
            .StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [CreateSubject(), CreateSubject() + " x"],
                cursor: null,
                cts.Token)
            .AsTask();

        // assert
        var exception = await Assert.ThrowsAsync<NatsException>(() => start);
        Assert.Equal("Subject is invalid.", exception.Message);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_Throw_When_TokenIsCancelled()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddNatsEventStreamBroker(configure: o =>
            o.Url = _natsResource.NatsConnectionString);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create(broker: null);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        // act
        var start = broker
            .StartSubscriptionAsync(
                EmptySubscriptionFieldContext.Instance,
                [CreateSubject(), CreateSubject()],
                cursor: null,
                cts.Token)
            .AsTask();

        // assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ReadEventsAsync_Should_Throw_When_StartedSubscriptionIsDisposed(
        int subjectCount)
    {
        // arrange
        var subjects = Enumerable.Range(0, subjectCount).Select(_ => CreateSubject()).ToArray();
        var services = new ServiceCollection();
        services.AddNatsEventStreamBroker(configure: o =>
            o.Url = _natsResource.NatsConnectionString);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create(broker: null);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            subjects,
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

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ReadEventsAsync_Should_DeliverPublishedMessage_When_StartTokenIsCancelledAfterStart(
        int subjectCount)
    {
        // arrange
        var subjects = Enumerable.Range(0, subjectCount).Select(_ => CreateSubject()).ToArray();
        var services = new ServiceCollection();
        services.AddNatsEventStreamBroker(configure: o =>
            o.Url = _natsResource.NatsConnectionString);
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create(broker: null);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var startCts = new CancellationTokenSource();
        await using var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            subjects,
            cursor: null,
            startCts.Token);
        await startCts.CancelAsync();
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        // act
        await using var pubConn = new NatsConnection(
            new NatsOpts { Url = _natsResource.NatsConnectionString });
        await pubConn.PublishAsync(
            subjects[0],
            """{"id":1}"""u8.ToArray(),
            cancellationToken: cts.Token);

        // assert
        Assert.True(await enumerator.MoveNextAsync());
        using var message = enumerator.Current;
        Assert.Equal("""{"id":1}""", Encoding.UTF8.GetString(message.Body));
    }

    [Fact]
    public async Task ReadEventsAsync_Should_DeliverPublishedMessage_When_StartTokenIsCancelledAfterJetStreamStart()
    {
        // arrange
        var subject = CreateSubject();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var startCts = new CancellationTokenSource();
        await using var stream = await _natsResource.CreateStreamAsync([subject], cts.Token);
        var services = new ServiceCollection();
        services.AddNatsEventStreamBroker(configure: o =>
        {
            o.Url = _natsResource.NatsConnectionString;
            o.JetStream = new NatsJetStreamOptions
            {
                Stream = stream.Name
            };
        });
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IEventStreamBrokerFactory>();
        await using var broker = factory.Create(broker: null);
        await using var subscription = await broker.StartSubscriptionAsync(
            EmptySubscriptionFieldContext.Instance,
            [subject],
            cursor: null,
            startCts.Token);
        await startCts.CancelAsync();
        await using var enumerator = subscription
            .ReadEventsAsync(cts.Token)
            .GetAsyncEnumerator(cts.Token);

        // act
        await PublishJetStreamAsync(
            _natsResource.NatsConnectionString,
            subject,
            """{"id":1}"""u8.ToArray(),
            cts.Token);

        // assert
        Assert.True(await enumerator.MoveNextAsync());
        using var message = enumerator.Current;
        Assert.Equal("""{"id":1}""", Encoding.UTF8.GetString(message.Body));
    }

    private static async Task PublishJetStreamAsync(
        string url,
        string subject,
        byte[] body,
        CancellationToken cancellationToken)
    {
        await using var connection = new NatsConnection(new NatsOpts { Url = url });
        var js = new NatsJSContext(connection);
        await js.PublishAsync(subject, body, cancellationToken: cancellationToken);
    }

    private static string CreateSubject()
        => "fusion." + Guid.NewGuid().ToString("N");

    private static string CreateUnreachableUrl()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        return $"nats://127.0.0.1:{port}";
    }

    private sealed class UnresponsiveNatsServer : IDisposable
    {
        private const string Info =
            """
            INFO {"server_id":"test","version":"2.10.0","proto":1,"max_payload":1048576}
            """;

        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();

        public UnresponsiveNatsServer()
        {
            _listener.Start();
            Url = $"nats://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
            _ = AcceptAsync(_cts.Token);
        }

        public string Url { get; }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
        }

        // Completes the connection handshake, then ignores every later command.
        private async Task AcceptAsync(CancellationToken cancellationToken)
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync(cancellationToken);
                var stream = client.GetStream();
                await stream.WriteAsync(
                    Encoding.ASCII.GetBytes(Info + "\r\n"),
                    cancellationToken);

                var buffer = new byte[4096];
                var handshakeCompleted = false;

                while (await stream.ReadAsync(buffer, cancellationToken) is var read and > 0)
                {
                    if (!handshakeCompleted
                        && Encoding.ASCII.GetString(buffer, 0, read).Contains("PING"))
                    {
                        handshakeCompleted = true;
                        await stream.WriteAsync("PONG\r\n"u8.ToArray(), cancellationToken);
                    }
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException
                or IOException or SocketException)
            {
            }
        }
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
