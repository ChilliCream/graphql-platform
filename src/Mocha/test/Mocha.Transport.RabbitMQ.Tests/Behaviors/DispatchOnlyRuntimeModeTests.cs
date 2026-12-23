using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.RabbitMQ.Tests.Helpers;

namespace Mocha.Transport.RabbitMQ.Tests.Behaviors;

[Collection(RabbitMQCollections.Messaging)]
public sealed class DispatchOnlyRuntimeModeTests
{
    private readonly RabbitMQFixture _fixture;

    public DispatchOnlyRuntimeModeTests(RabbitMQFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task RequestAsync_Should_ReturnResponse_When_RequesterIsDispatchOnly()
    {
        // arrange
        var dispatchOnlyRecorder = new MessageRecorder();
        var serviceRecorder = new MessageRecorder();
        await using var vhost = await _fixture.CreateVhostAsync();
        await using var service = await CreateBusAsync(vhost, serviceRecorder, MessagingRuntimeMode.DispatchAndReceive);
        await using var dispatchOnly = await CreateBusAsync(vhost, dispatchOnlyRecorder, MessagingRuntimeMode.DispatchOnly);

        using var scope = dispatchOnly.Provider.CreateScope();
        var messageBus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var response = await messageBus.RequestAsync(new GetOrderStatus { OrderId = "ORD-1" }, CancellationToken.None);

        // assert
        Assert.Equal("ORD-1", response.OrderId);
        Assert.Equal("Shipped", response.Status);
        Assert.IsType<GetOrderStatus>(Assert.Single(serviceRecorder.Messages));
        Assert.Equal([ReceiveEndpointKind.Reply], dispatchOnly.GetStartedEndpointKinds());
    }

    [Fact]
    public async Task SendAsync_Should_LeaveMessageInQueue_When_OnlyDispatchOnlyHostDeclaresQueue()
    {
        // arrange
        var dispatchOnlyRecorder = new MessageRecorder();
        var serviceRecorder = new MessageRecorder();
        await using var vhost = await _fixture.CreateVhostAsync();
        await using var dispatchOnly = await CreateBusAsync(vhost, dispatchOnlyRecorder, MessagingRuntimeMode.DispatchOnly);

        using var scope = dispatchOnly.Provider.CreateScope();
        var messageBus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await messageBus.SendAsync(new ProcessPayment { OrderId = "ORD-1", Amount = 99.99m }, CancellationToken.None);
        await using var service = await CreateBusAsync(vhost, serviceRecorder, MessagingRuntimeMode.DispatchAndReceive);
        var handledByService = await serviceRecorder.WaitAsync(TestTimeouts.Signal);

        // assert
        Assert.True(handledByService);
        var payment = Assert.IsType<ProcessPayment>(Assert.Single(serviceRecorder.Messages));
        Assert.Equal("ORD-1", payment.OrderId);
        Assert.Equal([ReceiveEndpointKind.Reply], dispatchOnly.GetStartedEndpointKinds());
    }

    [Fact]
    public async Task PublishAsync_Should_DeliverToOtherService_When_PublisherIsDispatchOnly()
    {
        // arrange
        var dispatchOnlyRecorder = new MessageRecorder();
        var serviceRecorder = new MessageRecorder();
        await using var vhost = await _fixture.CreateVhostAsync();
        await using var service = await CreateBusAsync(vhost, serviceRecorder, MessagingRuntimeMode.DispatchAndReceive);
        await using var dispatchOnly = await CreateBusAsync(vhost, dispatchOnlyRecorder, MessagingRuntimeMode.DispatchOnly);

        using var scope = dispatchOnly.Provider.CreateScope();
        var messageBus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await messageBus.PublishAsync(new OrderCreated { OrderId = "ORD-1" }, CancellationToken.None);
        var handledByService = await serviceRecorder.WaitAsync(TestTimeouts.Signal);

        // assert
        Assert.True(handledByService);
        var order = Assert.IsType<OrderCreated>(Assert.Single(serviceRecorder.Messages));
        Assert.Equal("ORD-1", order.OrderId);
        Assert.Equal([ReceiveEndpointKind.Reply], dispatchOnly.GetStartedEndpointKinds());
    }

    [Fact]
    public async Task StartAsync_Should_ConsumeOnlyFromReplyQueue_When_ModeIsDispatchOnly()
    {
        // arrange
        await using var vhost = await _fixture.CreateVhostAsync();

        // act
        await using var dispatchOnly = await CreateBusAsync(vhost, new MessageRecorder(), MessagingRuntimeMode.DispatchOnly);
        var consumers = await vhost.Broker.GetConsumersAsync();

        // assert
        var replyEndpoint = Assert.IsType<RabbitMQReceiveEndpoint>(dispatchOnly.Transport.ReplyReceiveEndpoint);
        Assert.Equal([ReceiveEndpointKind.Reply], dispatchOnly.GetStartedEndpointKinds());
        Assert.Equal([replyEndpoint.Queue.Name], consumers.Select(consumer => consumer.Queue));
    }

    private static Task<TestBus> CreateBusAsync(
        VhostContext vhost,
        MessageRecorder recorder,
        MessagingRuntimeMode mode)
        => new ServiceCollection()
            .AddSingleton(vhost.ConnectionFactory)
            .AddSingleton(recorder)
            .AddMessageBus()
            .AddRequestHandler<GetOrderStatusHandler>()
            .AddRequestHandler<ProcessPaymentHandler>()
            .AddEventHandler<OrderCreatedHandler>()
            .AddRabbitMQ()
            .RuntimeMode(mode)
            .BuildTestBusAsync();

    public sealed class GetOrderStatusHandler(MessageRecorder recorder)
        : IEventRequestHandler<GetOrderStatus, OrderStatusResponse>
    {
        public ValueTask<OrderStatusResponse> HandleAsync(GetOrderStatus request, CancellationToken cancellationToken)
        {
            recorder.Record(request);
            return new(new OrderStatusResponse { OrderId = request.OrderId, Status = "Shipped" });
        }
    }

    public sealed class ProcessPaymentHandler(MessageRecorder recorder) : IEventRequestHandler<ProcessPayment>
    {
        public ValueTask HandleAsync(ProcessPayment request, CancellationToken cancellationToken)
        {
            recorder.Record(request);
            return default;
        }
    }
}
