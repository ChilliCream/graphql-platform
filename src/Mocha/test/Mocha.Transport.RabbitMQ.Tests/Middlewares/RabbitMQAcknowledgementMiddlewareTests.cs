using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Mocha.Middlewares;
using Mocha.Transport.RabbitMQ.Features;
using Mocha.Transport.RabbitMQ.Middlewares;
using Moq;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace Mocha.Transport.RabbitMQ.Tests.Middlewares;

public sealed class RabbitMQAcknowledgementMiddlewareTests
{
    private static readonly ShutdownEventArgs s_connectionForced = new(
        ShutdownInitiator.Peer,
        320,
        "CONNECTION_FORCED - test");

    private const string Broker = "rabbitmq://localhost:5672/%2F";

    private static readonly Uri s_queue = new("rabbitmq://localhost:5672/q/orders");

    [Fact]
    public async Task InvokeAsync_Should_Complete_When_ChannelClosesDuringAck()
    {
        // arrange
        // the channel reports open, and closes before the ack reaches it
        var channel = new Mock<IChannel>();
        channel.SetupGet(c => c.IsOpen).Returns(true);
        channel
            .Setup(c => c.BasicAckAsync(It.IsAny<ulong>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns(() => ValueTask.FromException(new AlreadyClosedException(s_connectionForced)));
        var context = CreateContext(channel.Object, redelivered: false);

        // act
        await CreateMiddleware().InvokeAsync(context, _ => default);

        // assert
        channel.Verify(c => c.BasicAckAsync(7, false, It.IsAny<CancellationToken>()), Times.Once());
    }

    [Fact]
    public async Task InvokeAsync_Should_RunHandler_When_MessageIsRedelivered()
    {
        // arrange
        var channel = CreateOpenChannel();
        var context = CreateContext(channel.Object, redelivered: true);
        var handled = false;

        // act
        await CreateMiddleware().InvokeAsync(
            context,
            _ =>
            {
                handled = true;
                return default;
            });

        // assert
        Assert.True(handled);
        channel.Verify(c => c.BasicAckAsync(7, false, It.IsAny<CancellationToken>()), Times.Once());
    }

    [Fact]
    public async Task InvokeAsync_Should_RunHandler_When_MessageIsNotRedelivered()
    {
        // arrange
        var channel = CreateOpenChannel();
        var context = CreateContext(channel.Object, redelivered: false);
        var handled = false;

        // act
        await CreateMiddleware().InvokeAsync(
            context,
            _ =>
            {
                handled = true;
                return default;
            });

        // assert
        Assert.True(handled);
        channel.Verify(c => c.BasicAckAsync(7, false, It.IsAny<CancellationToken>()), Times.Once());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvokeAsync_Should_RethrowHandlerException_When_ReturnFailsOnClosedChannel(
        bool hasDeliveryLimit)
    {
        // arrange
        var channel = new Mock<IChannel>();
        channel.SetupGet(c => c.IsOpen).Returns(true);
        channel
            .Setup(c =>
                c.BasicNackAsync(It.IsAny<ulong>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>())
            )
            .Returns(() => ValueTask.FromException(new AlreadyClosedException(s_connectionForced)));
        channel
            .Setup(c =>
                c.BasicRejectAsync(It.IsAny<ulong>(), It.IsAny<bool>(), It.IsAny<CancellationToken>())
            )
            .Returns(() => ValueTask.FromException(new AlreadyClosedException(s_connectionForced)));
        var recorder = new DeliveryRecorder();
        var context = CreateContext(channel.Object, redelivered: false, recorder);

        // act
        var expected = new InvalidOperationException("handler failed");
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await CreateMiddleware(hasDeliveryLimit).InvokeAsync(context, _ => throw expected)
        );

        // assert
        Assert.Same(expected, exception);
        Assert.Equal([(MessageDeliveryKind.Released, s_queue, Broker)], Reports(recorder));
    }

    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(true, false, 1)]
    [InlineData(true, true, 0)]
    public async Task InvokeAsync_Should_RejectOnlyUncancelledDeliveries_When_QueueHasDeliveryLimit(
        bool hasDeliveryLimit,
        bool cancelled,
        int rejects)
    {
        // arrange
        var channel = CreateOpenChannel();
        var context = CreateContext(channel.Object, redelivered: false);
        context.CancellationToken = new CancellationToken(cancelled);

        // act
        await SettleAsync(context, handlerFails: true, hasDeliveryLimit);

        // assert
        channel.Verify(
            c => c.BasicRejectAsync(7, true, It.IsAny<CancellationToken>()),
            Times.Exactly(rejects));
        channel.Verify(
            c => c.BasicNackAsync(7, false, true, It.IsAny<CancellationToken>()),
            Times.Exactly(1 - rejects));
    }

    [Theory]
    [InlineData(false, false, MessageDeliveryKind.Acknowledged)]
    [InlineData(true, false, MessageDeliveryKind.Released)]
    [InlineData(true, true, MessageDeliveryKind.Released)]
    public async Task InvokeAsync_Should_ReportTheSettlement_When_BrokerTakesIt(
        bool handlerFails,
        bool hasDeliveryLimit,
        MessageDeliveryKind kind)
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var channel = CreateOpenChannel();
        var context = CreateContext(channel.Object, redelivered: false, recorder);

        // act
        await SettleAsync(context, handlerFails, hasDeliveryLimit);

        // assert
        Assert.Equal([(kind, s_queue, Broker)], Reports(recorder));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task InvokeAsync_Should_ReportReleased_When_ChannelIsClosed(
        bool handlerFails,
        bool hasDeliveryLimit)
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var channel = new Mock<IChannel>();
        channel.SetupGet(c => c.IsOpen).Returns(false);
        var context = CreateContext(channel.Object, redelivered: false, recorder);

        // act
        await SettleAsync(context, handlerFails, hasDeliveryLimit);

        // assert
        Assert.Equal([(MessageDeliveryKind.Released, s_queue, Broker)], Reports(recorder));
    }

    [Fact]
    public async Task InvokeAsync_Should_ReportReleased_When_ChannelClosesDuringAck()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var channel = CreateOpenChannel();
        channel
            .Setup(c => c.BasicAckAsync(It.IsAny<ulong>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns(() => ValueTask.FromException(new AlreadyClosedException(s_connectionForced)));
        var context = CreateContext(channel.Object, redelivered: false, recorder);

        // act
        await SettleAsync(context, handlerFails: false);

        // assert
        Assert.Equal([(MessageDeliveryKind.Released, s_queue, Broker)], Reports(recorder));
    }

    [Fact]
    public async Task InvokeAsync_Should_ReportSettlementFailed_When_AckFails()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var channel = CreateOpenChannel();
        var failure = new IOException("The ack failed.");
        channel
            .Setup(c => c.BasicAckAsync(It.IsAny<ulong>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns(() => ValueTask.FromException(failure));
        var context = CreateContext(channel.Object, redelivered: false, recorder);

        // act
        var error = await Assert.ThrowsAsync<IOException>(
            () => SettleAsync(context, handlerFails: false));

        // assert
        Assert.Same(failure, error);
        Assert.Equal([(MessageDeliveryKind.SettlementFailed, s_queue, Broker)], Reports(recorder));
        Assert.Same(failure, Assert.Single(recorder.Facts).Exception);
    }

    private static async Task SettleAsync(
        ReceiveContext context,
        bool handlerFails,
        bool hasDeliveryLimit = false)
    {
        try
        {
            await CreateMiddleware(hasDeliveryLimit).InvokeAsync(
                context,
                _ => handlerFails
                    ? throw new InvalidOperationException("handler failed")
                    : default);
        }
        catch (InvalidOperationException) when (handlerFails)
        {
        }
    }

    private static IEnumerable<(MessageDeliveryKind, Uri?, string?)> Reports(DeliveryRecorder recorder)
        => recorder.Facts.Select(f => (f.Kind, f.Address, f.Broker));

    private static RabbitMQAcknowledgementMiddleware CreateMiddleware(bool hasDeliveryLimit = false)
        => new(
            new RabbitMQConsumerLogger(NullLogger.Instance, TimeProvider.System),
            "orders",
            s_queue,
            Broker,
            hasDeliveryLimit);

    private static Mock<IChannel> CreateOpenChannel()
    {
        var channel = new Mock<IChannel>();
        channel.SetupGet(c => c.IsOpen).Returns(true);
        channel
            .Setup(c => c.BasicAckAsync(It.IsAny<ulong>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask);
        return channel;
    }

    private static ReceiveContext CreateContext(
        IChannel channel,
        bool redelivered,
        DeliveryRecorder? recorder = null)
    {
        var observers = new MessageDeliveryObservers(
            recorder is null ? [] : [recorder],
            Mock.Of<IHostInfo>(),
            NullLogger<MessageDeliveryObservers>.Instance);
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(observers)
            .BuildServiceProvider();
        var context = new ReceiveContext
        {
            Services = services,
            Runtime = Mock.Of<IMessagingRuntime>(r => r.Services == services)
        };

        var feature = context.Features.GetOrSet<RabbitMQReceiveFeature>();
        feature.Channel = channel;
        feature.EventArgs = new BasicDeliverEventArgs(
            consumerTag: "consumer-1",
            deliveryTag: 7,
            redelivered: redelivered,
            exchange: "",
            routingKey: "orders",
            properties: new BasicProperties { MessageId = "message-1" },
            body: ReadOnlyMemory<byte>.Empty);

        return context;
    }
}
