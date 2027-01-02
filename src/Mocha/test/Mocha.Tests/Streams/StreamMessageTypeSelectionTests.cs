using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;

namespace Mocha.Tests.Streams;

public sealed class StreamMessageTypeSelectionTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ProcessAsync_Should_HandleTheNewEnvelope_When_AMiddlewareReplacesIt()
    {
        // arrange
        var handled = new Recorder();
        await using var app = await StartAsync(handled, ReplaceWithShipped);

        // act
        await app.Endpoint.RunAsync(app.CreateRecord(new OrderPlaced("a")), TestToken);

        // assert
        Assert.Equal(["shipped:b"], handled.Values);
    }

    [Fact]
    public async Task ProcessAsync_Should_HandleAnOrdinaryMessage_When_AMiddlewareReplacesATombstone()
    {
        // arrange
        var handled = new Recorder();
        await using var app = await StartAsync(handled, ReplaceWithShipped);
        var record = app.CreateTombstoneRecord<OrderPlaced>("a"u8.ToArray());

        // act
        await app.Endpoint.RunAsync(record, TestToken);

        // assert
        Assert.Equal(["shipped:b"], handled.Values);
    }

    [Fact]
    public async Task ProcessAsync_Should_KeepTheMessageType_When_AMiddlewareSetsIt()
    {
        // arrange
        var handled = new Recorder();
        await using var app = await StartAsync(
            handled,
            context => context.MessageType =
                context.Runtime.GetMessageType(typeof(OrderShipped)));

        // act
        await app.Endpoint.RunAsync(app.CreateRecord(new OrderPlaced("a")), TestToken);

        // assert
        Assert.Equal(["shipped:a"], handled.Values);
    }

    [Theory]
    [InlineData("application/json")]
    [InlineData(null)]
    public async Task ProcessAsync_Should_NotDeleteTheBody_When_AMiddlewareSetsOnlyTheEnvelope(
        string? contentType)
    {
        // arrange
        var handled = new Recorder();
        await using var app = await StartAsync(
            handled,
            context => context.Envelope = new MessageEnvelope(context.Envelope!)
            {
                ContentType = contentType,
                Body = JsonSerializer.SerializeToUtf8Bytes(new OrderPlaced("b"))
            });
        var record = app.CreateTombstoneRecord<OrderPlaced>("a"u8.ToArray());

        // act
        var error = await Assert.ThrowsAsync<UnreadableMessageException>(
            async () => await app.Endpoint.RunAsync(record, TestToken));

        // assert
        var identity = app.Runtime.GetMessageType(typeof(OrderPlaced)).Identity;
        Assert.Equal(
            $"No serializer was found for message type '{identity}' and content type "
            + "'application/x-mocha-tombstone'",
            error.InnerException!.Message);
        Assert.Empty(handled.Values);
    }

    private static void ReplaceWithShipped(IReceiveContext context)
        => context.SetEnvelope(
            new MessageEnvelope
            {
                MessageType = context.Runtime.GetMessageType(typeof(OrderShipped)).Identity,
                Body = JsonSerializer.SerializeToUtf8Bytes(new OrderShipped("b"))
            });

    private static Task<FakeStreamBus> StartAsync(Recorder handled, Action<IReceiveContext> change)
        => FakeStreamBus.StartAsync(
            t =>
            {
                t.Stream(
                    "orders",
                    "billing",
                    stream =>
                    {
                        stream.StartFrom = StreamPosition.Earliest;
                        stream.ConsumerIdentities.Add(typeof(OrderPlacedHandler));
                        stream.ConsumerIdentities.Add(typeof(OrderShippedHandler));
                        stream.ConsumerIdentities.Add(typeof(OrderPlacedDeletedHandler));
                    });
                t.UseReceive(
                    new ReceiveMiddlewareConfiguration(
                        (_, next) => context =>
                        {
                            change(context);
                            return next(context);
                        },
                        "Change"),
                    before: "MessageTypeSelection");
            },
            b =>
            {
                b.AddEventHandler<OrderPlacedHandler>();
                b.AddEventHandler<OrderShippedHandler>();
                b.AddEventHandler<OrderPlacedDeletedHandler>();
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

    public sealed class OrderPlacedDeletedHandler(Recorder recorder) : IEventHandler<Tombstone<OrderPlaced>>
    {
        public ValueTask HandleAsync(Tombstone<OrderPlaced> message, CancellationToken cancellationToken)
        {
            recorder.Handle("deleted:" + message.Key);
            return default;
        }
    }
}
