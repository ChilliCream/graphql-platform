using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mocha.Inbox;
using Mocha.Tests.Inbox;

namespace Mocha.Tests.Streams;

public sealed class StreamEndpointTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ProcessAsync_Should_HandTheExceptionBack_When_TheHandlerFails()
    {
        // arrange
        var handled = new Recorder { Failure = new InvalidOperationException("broken") };
        await using var app = await StartAsync(handled);

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await RunAsync(app, new OrderPlaced("a")));

        // assert
        Assert.Same(handled.Failure, error);
    }

    [Fact]
    public async Task ProcessAsync_Should_RetryInPlace_When_ThePolicySaysSo()
    {
        // arrange
        var handled = new Recorder { Failure = new InvalidOperationException(), FailureCount = 2 };
        await using var app = await StartAsync(
            handled,
            b => b.AddResilience(p => p.On<InvalidOperationException>().Retry(3, TimeSpan.Zero)));

        // act
        var isHandled = await RunAsync(app, new OrderPlaced("a"));

        // assert
        Assert.True(isHandled);
        Assert.Equal(["a", "a", "a"], handled.Values);
    }

    [Fact]
    public async Task ProcessAsync_Should_FinishTheRecord_When_ThePolicyDiscardsTheFailure()
    {
        // arrange
        var handled = new Recorder { Failure = new InvalidOperationException() };
        await using var app = await StartAsync(
            handled,
            b => b.AddResilience(p => p.On<InvalidOperationException>().Discard()));

        // act
        var isHandled = await RunAsync(app, new OrderPlaced("a"));

        // assert
        Assert.False(isHandled);
        Assert.Equal(["a"], handled.Values);
    }

    [Fact]
    public async Task ProcessAsync_Should_ReportTheRecordAsUnhandled_When_ItIsDiscardedAfterItsHandler()
    {
        // arrange
        var handled = new Recorder();
        await using var app = await StartAsync(
            handled,
            b =>
            {
                b.AddResilience(p => p.On<InvalidOperationException>().Discard());
                b.ConfigureMessageBus(
                    h => h.UseConsume(
                        new ConsumerMiddlewareConfiguration(
                            static (_, next) => async context =>
                            {
                                await next(context);
                                throw new InvalidOperationException();
                            },
                            "FailsAfterTheHandler"),
                        after: "Retry"));
            });

        // act
        var isHandled = await RunAsync(app, new OrderPlaced("a"));

        // assert
        Assert.False(isHandled);
        Assert.Equal(["a"], handled.Values);
    }

    [Fact]
    public async Task ProcessAsync_Should_NotFinishTheRecord_When_ThePolicyDeadLettersTheFailure()
    {
        // arrange
        var handled = new Recorder { Failure = new InvalidOperationException() };
        await using var app = await StartAsync(
            handled,
            b => b.AddResilience(p => p.On<InvalidOperationException>().DeadLetter()));

        // act & assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await RunAsync(app, new OrderPlaced("a")));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    public async Task ProcessAsync_Should_ReportAnUnreadableMessage_When_TheBodyCannotBeRead(string body)
    {
        // arrange
        var handled = new Recorder();
        await using var app = await StartAsync(handled);
        var record = app.CreateRecord(new OrderPlaced("a")) with { Body = Encoding.UTF8.GetBytes(body) };

        // act
        var error = await Assert.ThrowsAsync<UnreadableMessageException>(
            async () => await app.Endpoint.RunAsync(record, TestToken));

        // assert
        Assert.NotNull(error.InnerException);
        Assert.Empty(handled.Values);
    }

    [Fact]
    public async Task ProcessAsync_Should_FinishTheRecord_When_ThePolicyDiscardsAnUnreadableMessage()
    {
        // arrange
        var handled = new Recorder();
        await using var app = await StartAsync(
            handled,
            b => b.AddResilience(p => p.On<UnreadableMessageException>().Discard()));
        var record = app.CreateRecord(new OrderPlaced("a")) with { Body = "{"u8.ToArray() };

        // act
        var isHandled = await app.Endpoint.RunAsync(record, TestToken);

        // assert
        Assert.False(isHandled);
    }

    [Fact]
    public async Task ProcessAsync_Should_ReportTheRecordAsUnhandled_When_AMiddlewareSwallowsTheFailure()
    {
        // arrange
        var handled = new Recorder { Failure = new InvalidOperationException() };
        await using var app = await StartAsync(
            handled,
            b => b.ConfigureMessageBus(
                h => h.UseConsume(
                    new ConsumerMiddlewareConfiguration(
                        static (_, next) => async context =>
                        {
                            try
                            {
                                await next(context);
                            }
                            catch (InvalidOperationException)
                            {
                            }
                        },
                        "SwallowsTheFailure"),
                    after: "Retry")));

        // act
        var isHandled = await RunAsync(app, new OrderPlaced("a"));

        // assert
        Assert.False(isHandled);
    }

    [Fact]
    public async Task ProcessAsync_Should_ReportTheRecordAsUnhandled_When_ItIsDiscardedAfterThePipeline()
    {
        // arrange
        var handled = new Recorder();
        await using var app = await StartAsync(
            handled,
            b => b.AddResilience(p => p.On<InvalidOperationException>().Discard()),
            configureTransport: t => t.UseReceive(
                new ReceiveMiddlewareConfiguration(
                    static (_, next) => async context =>
                    {
                        await next(context);
                        throw new InvalidOperationException();
                    },
                    "FailsAfterThePipeline"),
                before: "DeadLetter"));

        // act
        var isHandled = await RunAsync(app, new OrderPlaced("a"));

        // assert
        Assert.False(isHandled);
        Assert.Equal(["a"], handled.Values);
    }

    [Fact]
    public async Task ProcessAsync_Should_FinishTheRecordUnhandled_When_ItHasExpired()
    {
        // arrange
        var handled = new Recorder();
        await using var app = await StartAsync(handled);
        var record = app.CreateRecord(new OrderPlaced("a")) with
        {
            DeliverBy = DateTimeOffset.UtcNow.AddMinutes(-1)
        };

        // act
        var isHandled = await app.Endpoint.RunAsync(record, TestToken);

        // assert
        Assert.False(isHandled);
        Assert.Empty(handled.Values);
    }

    [Fact]
    public async Task ProcessAsync_Should_CountTheRecord_When_NoHandlerTakesItsType()
    {
        // arrange
        var handled = new Recorder();
        await using var app = await StartAsync(handled);
        var record = new FakeRecord(0, 0, "{}"u8.ToArray()) { MessageType = "urn:message:unknown" };

        // act
        var isHandled = await app.Endpoint.RunAsync(record, TestToken);

        // assert
        Assert.False(isHandled);
        Assert.Equal(1, app.Endpoint.PassedOver);
        Assert.Empty(handled.Values);
    }

    [Fact]
    public async Task ProcessAsync_Should_TagTheReceiveSpan_When_ARecordIsRead()
    {
        // arrange
        using var capture = ActivityTestHelper.CaptureActivities(out var activities);
        const string group = "span-tags";
        await using var app = await FakeStreamBus.StartAsync(
            t => t.Stream("orders", group, Bind),
            b =>
            {
                b.AddEventHandler<OrderPlacedHandler>();
                b.AddInstrumentation();
            },
            services => services.AddSingleton(new Recorder()));

        // act
        await app.Endpoint.RunAsync(
            app.CreateRecord(new OrderPlaced("a"), offset: 42, partition: 3),
            TestToken);

        // assert
        var span = Assert.Single(
            activities.Settled,
            a => Equals(a.GetTagItem("messaging.consumer.group.name"), group)
                && a.GetTagItem("messaging.destination.partition.id") is not null);
        Assert.Equal(
            ("3", 42L),
            (span.GetTagItem("messaging.destination.partition.id"), span.GetTagItem("messaging.fake.offset")));
    }

    [Fact]
    public async Task ProcessAsync_Should_LogOneWarning_When_ThePolicyRedelivers()
    {
        // arrange
        var logs = FakeLogging.CreateProvider<StreamEndpoint>();
        var handled = new Recorder { Failure = new InvalidOperationException() };
        await using var app = await StartAsync(
            handled,
            b => b.AddResilience(p => p.On<InvalidOperationException>().Redeliver()),
            services => services.AddLogging(l => l.AddProvider(logs)));

        // act
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await RunAsync(app, new OrderPlaced("a")));

        // assert
        var warning = Assert.Single(logs.Collector.GetSnapshot(), r => r.Level == LogLevel.Warning);
        Assert.Equal(
            "The stream endpoint of 'orders' for the group 'billing' ignores delayed redelivery. A record "
            + "that fails after its retries blocks its partition.",
            warning.Message);
        Assert.Equal(["a"], handled.Values);
    }

    [Fact]
    public async Task ProcessAsync_Should_RunCustomMiddleware_When_ItIsPlacedNextToARemovedOne()
    {
        // arrange
        var handled = new Recorder();
        var calls = new ConcurrentQueue<string>();
        await using var app = await StartAsync(
            handled,
            configureTransport: t => t
                .UseReceive(CreateMiddleware(calls, "beforeLimiter"), before: "ConcurrencyLimiter")
                .UseReceive(CreateMiddleware(calls, "beforeDeadLetter"), before: "DeadLetter")
                .UseReceive(CreateMiddleware(calls, "afterFault"), after: "Fault"));

        // act
        await RunAsync(app, new OrderPlaced("a"));

        // assert
        Assert.Equal(["a"], handled.Values);
        Assert.Equal(
            ["afterFault", "beforeDeadLetter", "beforeLimiter"],
            calls.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ProcessAsync_Should_RunTheHandlerAgain_When_AnotherGroupReadsTheRecord()
    {
        // arrange
        var inbox = new InMemoryMessageInbox();
        var handled = new Recorder();
        await using var billing = await StartWithInboxAsync(handled, inbox, "billing");
        await using var shipping = await StartWithInboxAsync(handled, inbox, "shipping");

        // act
        await RunAsync(billing, new OrderPlaced("a"));
        await RunAsync(billing, new OrderPlaced("a"));
        await RunAsync(shipping, new OrderPlaced("a"));

        // assert
        Assert.Equal(["a", "a"], handled.Values);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(600)]
    public async Task GetInboxConsumerKey_Should_FitTheInbox_When_NamesAreLong(int groupLength)
    {
        // arrange
        var group = new string('g', groupLength);
        await using var app = await FakeStreamBus.StartAsync(
            t => t.Stream("orders", group, Bind),
            b => b.AddEventHandler<OrderPlacedHandler>(),
            services => services.AddSingleton(new Recorder()));

        // act
        var key = app.Endpoint.GetInboxConsumerKey("Shop.Handler");

        // assert
        Assert.StartsWith("Shop.Handler|fake|orders|ggg", key);
        Assert.Equal(Math.Min(512, "Shop.Handler|fake|orders|".Length + groupLength), key.Length);
    }

    [Fact]
    public async Task GetInboxConsumerKey_Should_Differ_When_LongGroupsDifferAtTheEnd()
    {
        // arrange
        await using var first = await StartWithInboxAsync(
            new Recorder(),
            new InMemoryMessageInbox(),
            new string('g', 600) + "1");
        await using var second = await StartWithInboxAsync(
            new Recorder(),
            new InMemoryMessageInbox(),
            new string('g', 600) + "2");

        // act
        var keys = new[]
        {
            first.Endpoint.GetInboxConsumerKey("Shop.Handler"),
            second.Endpoint.GetInboxConsumerKey("Shop.Handler")
        };

        // assert
        Assert.NotEqual(keys[0], keys[1]);
    }

    private static ValueTask<bool> RunAsync(FakeStreamBus app, OrderPlaced message)
        => app.Endpoint.RunAsync(app.CreateRecord(message), TestToken);

    private static void Bind(StreamEndpointConfiguration stream)
    {
        stream.StartFrom = StreamPosition.Earliest;
        stream.ConsumerIdentities.Add(typeof(OrderPlacedHandler));
    }

    private static Task<FakeStreamBus> StartAsync(
        Recorder handled,
        Action<IMessageBusHostBuilder>? configureBus = null,
        Action<IServiceCollection>? configureServices = null,
        Action<FakeStreamTransportDescriptor>? configureTransport = null)
        => FakeStreamBus.StartAsync(
            t =>
            {
                t.Stream("orders", "billing", Bind);
                configureTransport?.Invoke(t);
            },
            b =>
            {
                b.AddEventHandler<OrderPlacedHandler>();
                configureBus?.Invoke(b);
            },
            services =>
            {
                services.AddSingleton(handled);
                configureServices?.Invoke(services);
            });

    private static Task<FakeStreamBus> StartWithInboxAsync(
        Recorder handled,
        IMessageInbox inbox,
        string group)
        => FakeStreamBus.StartAsync(
            t => t.Stream("orders", group, Bind),
            b =>
            {
                b.AddEventHandler<OrderPlacedHandler>();
                b.UseInboxCore();
            },
            services =>
            {
                services.AddSingleton(handled);
                services.AddSingleton(inbox);
            });

    private static ReceiveMiddlewareConfiguration CreateMiddleware(
        ConcurrentQueue<string> calls,
        string name)
        => new(
            (_, next) => context =>
            {
                calls.Enqueue(name);
                return next(context);
            },
            name);

    public sealed record OrderPlaced(string OrderId);

    public sealed class Recorder
    {
        private readonly ConcurrentQueue<string> _values = new();

        public Exception? Failure { get; init; }

        /// <summary>
        /// The number of calls that fail. All fail by default.
        /// </summary>
        public int FailureCount { get; init; } = int.MaxValue;

        public IEnumerable<string> Values => _values;

        public void Handle(string value)
        {
            _values.Enqueue(value);

            if (Failure is { } failure && _values.Count <= FailureCount)
            {
                throw failure;
            }
        }
    }

    public sealed class OrderPlacedHandler(Recorder recorder) : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            recorder.Handle(message.OrderId);
            return default;
        }
    }
}
