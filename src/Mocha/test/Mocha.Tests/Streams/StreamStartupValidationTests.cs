using CookieCrumble;
using Mocha.Sagas;
using Mocha.Transport.InMemory;

namespace Mocha.Tests.Streams;

public sealed class StreamStartupValidationTests
{
    [Fact]
    public async Task StartAsync_Should_Fail_When_StartPositionIsMissing()
    {
        // act
        var error = await StartAsync(
            t => t.Stream("orders", "billing", s => s.ConsumerIdentities.Add(typeof(PlacedHandler))),
            b => b.AddEventHandler<PlacedHandler>());

        // assert
        Assert.Equal(
            "The stream 'orders' of the group 'billing' has no start position. Call 'StartFrom'.",
            error);
    }

    [Fact]
    public async Task StartAsync_Should_Fail_When_StreamHasNoHandler()
    {
        // act
        var error = await StartAsync(t => t.Stream("orders", "billing", Bind()));

        // assert
        Assert.Equal(
            "The stream 'orders' of the group 'billing' has no handler. Call 'Handler<T>()' or 'Consumer<T>()'.",
            error);
    }

    [Fact]
    public async Task StartAsync_Should_Fail_When_HandlerIsABatchHandler()
    {
        // act
        var error = await StartAsync(
            t => t.Stream("orders", "billing", Bind(typeof(PlacedBatchHandler))),
            b => b.AddBatchHandler<PlacedBatchHandler>());

        // assert
        Assert.Equal(
            "The batch handler 'PlacedBatchHandler' cannot consume the stream 'orders' for the group "
            + "'billing'.",
            error);
    }

    [Fact]
    public async Task StartAsync_Should_Fail_When_HandlerAnswersARequest()
    {
        // act
        var error = await StartAsync(
            t => t.Stream("orders", "billing", Bind(typeof(PriceHandler))),
            b => b.AddRequestHandler<PriceHandler>());

        // assert
        Assert.Equal(
            "The request handler 'PriceHandler' cannot consume the stream 'orders' for the group "
            + "'billing'.",
            error);
    }

    [Fact]
    public async Task StartAsync_Should_Fail_When_HandlerTakesACommand()
    {
        // act
        var error = await StartAsync(
            t => t.Stream("orders", "billing", Bind(typeof(ShipHandler))),
            b => b.AddRequestHandler<ShipHandler>());

        // assert
        Assert.Equal(
            "The request handler 'ShipHandler' cannot consume the stream 'orders' for the group 'billing'.",
            error);
    }

    [Theory]
    [InlineData(typeof(PriceHandler))]
    [InlineData(typeof(ShipHandler))]
    public async Task StartAsync_Should_Fail_When_ARequestHandlerHasNoQueueTransport(Type handler)
    {
        // act
        var error = await StartAsync(
            t => t.Stream("orders", "billing", Bind(typeof(PlacedHandler))),
            b =>
            {
                b.AddEventHandler<PlacedHandler>();

                if (handler == typeof(PriceHandler))
                {
                    b.AddRequestHandler<PriceHandler>();
                }
                else
                {
                    b.AddRequestHandler<ShipHandler>();
                }
            });

        // assert
        Assert.Equal(
            $"The request handler '{handler.Name}' cannot consume a stream. A request handler needs a "
            + "transport with queues.",
            error);
    }

    [Fact]
    public async Task StartAsync_Should_ReportTheUnboundRoute_When_AQueueTransportCanTakeTheRequestHandler()
    {
        // act
        var error = await StartAsync(
            t => t.Stream("orders", "billing", Bind(typeof(PlacedHandler))),
            b =>
            {
                b.AddEventHandler<PlacedHandler>();
                b.AddRequestHandler<PriceHandler>();
                b.AddInMemory(t => t.BindExplicitly());
            });

        // assert
        error.MatchSnapshot();
    }

    [Fact]
    public async Task StartAsync_Should_Fail_When_ASagaHasNoQueueTransport()
    {
        // act
        var error = await StartAsync(
            t => t.Stream("orders", "billing", Bind(typeof(PlacedHandler))),
            b =>
            {
                b.AddEventHandler<PlacedHandler>();
                b.AddSaga<OrderSaga>();
            });

        // assert
        Assert.Equal(
            "The saga 'order-saga' cannot consume a stream. A saga needs a transport with queues.",
            error);
    }

    [Fact]
    public async Task StartAsync_Should_Fail_When_TwoHandlersTakeTheSameMessage()
    {
        // act
        var error = await StartAsync(
            t => t.Stream("orders", "billing", Bind(typeof(PlacedHandler), typeof(OtherPlacedHandler))),
            b =>
            {
                b.AddEventHandler<PlacedHandler>();
                b.AddEventHandler<OtherPlacedHandler>();
            });

        // assert
        Assert.Equal(
            "The handlers 'OtherPlacedHandler' and 'PlacedHandler' both take the message "
            + $"'{typeof(Placed).FullName}' from the stream 'orders' of the group 'billing'.",
            error);
    }

    [Theory]
    [InlineData(typeof(BaseHandler))]
    [InlineData(typeof(InterfaceHandler))]
    public async Task StartAsync_Should_Fail_When_HandlersOverlapThroughAnEnclosedType(Type other)
    {
        // act
        var error = await StartAsync(
            t => t.Stream("orders", "billing", Bind(typeof(PlacedHandler), other)),
            b =>
            {
                // A message type encloses the base types that are known when it is registered.
                if (other == typeof(BaseHandler))
                {
                    b.AddEventHandler<BaseHandler>();
                }
                else
                {
                    b.AddEventHandler<InterfaceHandler>();
                }

                b.AddEventHandler<PlacedHandler>();
            });

        // assert
        Assert.Equal(
            $"The handlers '{other.Name}' and 'PlacedHandler' both take the message "
            + $"'{typeof(Placed).FullName}' from the stream 'orders' of the group 'billing'.",
            error);
    }

    [Fact]
    public async Task StartAsync_Should_Fail_When_StreamAndGroupAreConfiguredTwice()
    {
        // act
        var error = await StartAsync(
            t => t
                .Stream("orders", "billing", Bind(typeof(PlacedHandler)))
                .Stream("orders", "billing", Bind(typeof(PlacedHandler))),
            b => b.AddEventHandler<PlacedHandler>());

        // assert
        Assert.Equal("The stream 'orders' is configured twice for the group 'billing'.", error);
    }

    [Fact]
    public async Task StartAsync_Should_Fail_When_AHandlerIsNotBoundToAStream()
    {
        // act
        var error = await StartAsync(
            t => t.Stream("orders", "billing", Bind(typeof(PlacedHandler))),
            b =>
            {
                b.AddEventHandler<PlacedHandler>();
                b.AddEventHandler<ShippedHandler>();
            });

        // assert
        Assert.Equal(
            "The handler 'ShippedHandler' is not bound to a stream. Bind it with "
            + "'Stream(name, group).Handler<T>()'.",
            error);
    }

    private static Action<StreamEndpointConfiguration> Bind(params Type[] handlers)
        => stream =>
        {
            stream.StartFrom = StreamPosition.Earliest;

            foreach (var handler in handlers)
            {
                stream.ConsumerIdentities.Add(handler);
            }
        };

    private static async Task<string> StartAsync(
        Action<FakeStreamTransportDescriptor> configureTransport,
        Action<IMessageBusHostBuilder>? configureBus = null)
    {
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(
            () => FakeStreamBus.StartAsync(configureTransport, configureBus));

        return error.Message;
    }

    public interface IPlaced;

    public record PlacedBase;

    public sealed record Placed : PlacedBase, IPlaced;

    public sealed record Shipped;

    public sealed record Ship;

    public sealed record Price : IEventRequest<PriceResult>;

    public sealed record PriceResult;

    public sealed class PlacedHandler : IEventHandler<Placed>
    {
        public ValueTask HandleAsync(Placed message, CancellationToken cancellationToken) => default;
    }

    public sealed class OtherPlacedHandler : IEventHandler<Placed>
    {
        public ValueTask HandleAsync(Placed message, CancellationToken cancellationToken) => default;
    }

    public sealed class BaseHandler : IEventHandler<PlacedBase>
    {
        public ValueTask HandleAsync(PlacedBase message, CancellationToken cancellationToken) => default;
    }

    public sealed class InterfaceHandler : IEventHandler<IPlaced>
    {
        public ValueTask HandleAsync(IPlaced message, CancellationToken cancellationToken) => default;
    }

    public sealed class ShippedHandler : IEventHandler<Shipped>
    {
        public ValueTask HandleAsync(Shipped message, CancellationToken cancellationToken) => default;
    }

    public sealed class PlacedBatchHandler : IBatchEventHandler<Placed>
    {
        public ValueTask HandleAsync(IMessageBatch<Placed> batch, CancellationToken cancellationToken)
            => default;
    }

    public sealed class PriceHandler : IEventRequestHandler<Price, PriceResult>
    {
        public ValueTask<PriceResult> HandleAsync(Price request, CancellationToken cancellationToken)
            => new(new PriceResult());
    }

    public sealed class ShipHandler : IEventRequestHandler<Ship>
    {
        public ValueTask HandleAsync(Ship request, CancellationToken cancellationToken) => default;
    }

    public sealed class OrderSagaState : SagaStateBase;

    public sealed class OrderSaga : Saga<OrderSagaState>
    {
        protected override void Configure(ISagaDescriptor<OrderSagaState> descriptor)
        {
            descriptor.Initially().OnEvent<Shipped>().StateFactory(_ => new OrderSagaState()).TransitionTo("Done");
            descriptor.Finally("Done");
        }
    }
}
