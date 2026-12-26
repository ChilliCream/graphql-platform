using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Tests.Streams;

public sealed class StreamRecordTypeTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ProcessAsync_Should_UseTheNamedType_When_ADefaultTypeIsSet()
    {
        // arrange
        var handled = new Recorder();
        await using var app = await StartAsync(handled, typeof(OrderPlaced));

        // act
        await app.Endpoint.RunAsync(app.CreateRecord(new OrderShipped("a")), TestToken);

        // assert
        Assert.Equal(["shipped:a"], handled.Values);
    }

    [Fact]
    public async Task ProcessAsync_Should_UseAnEnclosedType_When_TheNamedTypeIsUnknown()
    {
        // arrange
        var handled = new Recorder();
        await using var app = await StartAsync(handled, typeof(OrderPlaced));
        var record = app.CreateRecord(new OrderShipped("a"));

        // act
        await app.Endpoint.RunAsync(
            record with
            {
                MessageType = "urn:message:unknown",
                EnclosedMessageTypes = ["urn:message:unknown", record.MessageType!]
            },
            TestToken);

        // assert
        Assert.Equal(["shipped:a"], handled.Values);
    }

    [Theory]
    [InlineData("urn:message:unknown", null)]
    [InlineData(null, "urn:message:unknown")]
    public async Task ProcessAsync_Should_PassTheRecordOver_When_NoNamedTypeIsRegistered(
        string? messageType,
        string? enclosedMessageType)
    {
        // arrange
        var handled = new Recorder();
        await using var app = await StartAsync(handled, typeof(OrderPlaced));
        var record = app.CreateRecord(new OrderPlaced("a")) with
        {
            MessageType = messageType,
            EnclosedMessageTypes = enclosedMessageType is null ? null : [enclosedMessageType]
        };

        // act
        var isHandled = await app.Endpoint.RunAsync(record, TestToken);

        // assert
        Assert.False(isHandled);
        Assert.Empty(handled.Values);
        Assert.Equal(1, app.Endpoint.PassedOver);
    }

    [Fact]
    public async Task ProcessAsync_Should_UseTheDefaultType_When_TheRecordNamesNoType()
    {
        // arrange
        var handled = new Recorder();
        await using var app = await StartAsync(handled, typeof(OrderPlaced));
        var record = app.CreateRecord(new OrderPlaced("a")) with
        {
            MessageType = null,
            EnclosedMessageTypes = [],
            ContentType = null
        };

        // act
        var isHandled = await app.Endpoint.RunAsync(record, TestToken);

        // assert
        Assert.True(isHandled);
        Assert.Equal(["placed:a"], handled.Values);
    }

    [Theory]
    [InlineData("", new string[0])]
    [InlineData(null, new string?[] { null })]
    [InlineData("", new[] { "" })]
    public async Task ProcessAsync_Should_UseTheDefaultType_When_TheNamesAreEmpty(
        string? messageType,
        string?[] enclosedMessageTypes)
    {
        // arrange
        var handled = new Recorder();
        await using var app = await StartAsync(handled, typeof(OrderPlaced));
        var record = app.CreateRecord(new OrderPlaced("a")) with
        {
            MessageType = messageType,
            EnclosedMessageTypes = [.. enclosedMessageTypes!]
        };

        // act
        await app.Endpoint.RunAsync(record, TestToken);

        // assert
        Assert.Equal(["placed:a"], handled.Values);
    }

    [Fact]
    public async Task ProcessAsync_Should_PassTheRecordOver_When_ItNamesNoTypeAndNoDefaultIsSet()
    {
        // arrange
        var handled = new Recorder();
        await using var app = await StartAsync(handled, defaultType: null);
        var record = app.CreateRecord(new OrderPlaced("a")) with { MessageType = null };

        // act
        var isHandled = await app.Endpoint.RunAsync(record, TestToken);

        // assert
        Assert.False(isHandled);
        Assert.Empty(handled.Values);
        Assert.Equal(1, app.Endpoint.PassedOver);
    }

    [Theory]
    [InlineData("type")]
    [InlineData("transport")]
    [InlineData("bus")]
    public async Task ProcessAsync_Should_UseTheDefaultContentType_When_TheRecordHasNone(string source)
    {
        // arrange
        var handled = new Recorder();
        var other = MessageContentType.Xml;
        await using var app = await StartAsync(
            handled,
            defaultType: null,
            b =>
            {
                b.AddMessage<OrderPlaced>(m =>
                {
                    m.AddSerializer(new TextSerializer());

                    if (source == "type")
                    {
                        m.Extend().Configuration.DefaultContentType = TextSerializer.Text;
                    }
                });
                b.ModifyOptions(o => o.DefaultContentType = source == "bus" ? TextSerializer.Text : other);
            },
            t =>
            {
                if (source != "bus")
                {
                    var contentType = source == "transport" ? TextSerializer.Text : other;
                    t.ModifyOptions(o => o.DefaultContentType = contentType);
                }
            });
        var record = app.CreateRecord(new OrderPlaced("a")) with
        {
            Body = "text"u8.ToArray(),
            ContentType = null
        };

        // act
        await app.Endpoint.RunAsync(record, TestToken);

        // assert
        Assert.Equal(["placed:text"], handled.Values);
    }

    [Fact]
    public async Task ProcessAsync_Should_ReportAnUnreadableMessage_When_TheBodyDoesNotFitTheDefaultType()
    {
        // arrange
        var handled = new Recorder();
        await using var app = await StartAsync(handled, typeof(OrderPlaced));
        var record = new FakeRecord(0, 0, "[]"u8.ToArray()) { ContentType = null };

        // act
        var error = await Assert.ThrowsAsync<UnreadableMessageException>(
            async () => await app.Endpoint.RunAsync(record, TestToken));

        // assert
        Assert.IsType<JsonException>(error.InnerException);
    }

    private static Task<FakeStreamBus> StartAsync(
        Recorder handled,
        Type? defaultType,
        Action<IMessageBusHostBuilder>? configureBus = null,
        Action<FakeStreamTransportDescriptor>? configureTransport = null)
        => FakeStreamBus.StartAsync(
            t =>
            {
                t.Stream(
                    "orders",
                    "billing",
                    stream =>
                    {
                        stream.StartFrom = StreamPosition.Earliest;
                        stream.DefaultMessageType = defaultType;
                        stream.ConsumerIdentities.Add(typeof(OrderPlacedHandler));
                        stream.ConsumerIdentities.Add(typeof(OrderShippedHandler));
                    });
                configureTransport?.Invoke(t);
            },
            b =>
            {
                configureBus?.Invoke(b);
                b.AddEventHandler<OrderPlacedHandler>();
                b.AddEventHandler<OrderShippedHandler>();
            },
            services => services.AddSingleton(handled));

    public sealed record OrderPlaced(string OrderId);

    public sealed record OrderShipped(string OrderId);

    public sealed class Recorder
    {
        private readonly ConcurrentQueue<string> _values = new();

        public IEnumerable<string> Values => _values;

        public void Handle(string value) => _values.Enqueue(value);
    }

    public sealed class OrderPlacedHandler(Recorder recorder) : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            recorder.Handle("placed:" + message.OrderId);
            return default;
        }
    }

    public sealed class OrderShippedHandler(Recorder recorder) : IEventHandler<OrderShipped>
    {
        public ValueTask HandleAsync(OrderShipped message, CancellationToken cancellationToken)
        {
            recorder.Handle("shipped:" + message.OrderId);
            return default;
        }
    }

    // Reads the whole body as the ID of the order.
    private sealed class TextSerializer : IMessageSerializer
    {
        public static readonly MessageContentType Text = new("text/plain");

        public MessageContentType ContentType => Text;

        public object? Deserialize(ReadOnlyMemory<byte> body)
            => new OrderPlaced(Encoding.UTF8.GetString(body.Span));

        public T? Deserialize<T>(ReadOnlyMemory<byte> body)
            => Deserialize(body) is T result ? result : default;

        public void Serialize<T>(T message, IBufferWriter<byte> writer) => throw new NotSupportedException();

        public void Serialize(object message, IBufferWriter<byte> writer) => throw new NotSupportedException();
    }
}
