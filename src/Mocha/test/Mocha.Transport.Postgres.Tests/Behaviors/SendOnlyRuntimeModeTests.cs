using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.Postgres.Tests.Helpers;

namespace Mocha.Transport.Postgres.Tests.Behaviors;

[Collection("Postgres")]
public class SendOnlyRuntimeModeTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);
    private readonly PostgresFixture _fixture;

    public SendOnlyRuntimeModeTests(PostgresFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task RequestAsync_Should_ReturnResponse_When_RequesterIsSendOnly()
    {
        // arrange
        var sendOnlyRecorder = new MessageRecorder();
        var serviceRecorder = new MessageRecorder();
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var service = await CreateBusAsync(db, serviceRecorder, MessagingRuntimeMode.SendAndReceive);
        await using var sendOnly = await CreateBusAsync(db, sendOnlyRecorder, MessagingRuntimeMode.SendOnly);

        using var scope = sendOnly.Provider.CreateScope();
        var messageBus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var response = await messageBus.RequestAsync(new GetOrderStatus { OrderId = "ORD-1" }, CancellationToken.None);

        // assert
        Assert.Equal("ORD-1", response.OrderId);
        Assert.Equal("Shipped", response.Status);
        Assert.IsType<GetOrderStatus>(Assert.Single(serviceRecorder.Messages));
        Assert.Equal([ReceiveEndpointKind.Reply], sendOnly.GetStartedEndpointKinds());
    }

    [Fact]
    public async Task SendAsync_Should_LeaveMessageInQueue_When_OnlySendOnlyHostDeclaresQueue()
    {
        // arrange
        var sendOnlyRecorder = new MessageRecorder();
        var serviceRecorder = new MessageRecorder();
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var sendOnly = await CreateBusAsync(db, sendOnlyRecorder, MessagingRuntimeMode.SendOnly);

        using var scope = sendOnly.Provider.CreateScope();
        var messageBus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await messageBus.SendAsync(new ProcessPayment { OrderId = "ORD-1", Amount = 99.99m }, CancellationToken.None);
        await using var service = await CreateBusAsync(db, serviceRecorder, MessagingRuntimeMode.SendAndReceive);
        var handledByService = await serviceRecorder.WaitAsync(s_timeout);

        // assert
        Assert.True(handledByService);
        var payment = Assert.IsType<ProcessPayment>(Assert.Single(serviceRecorder.Messages));
        Assert.Equal("ORD-1", payment.OrderId);
        Assert.Equal([ReceiveEndpointKind.Reply], sendOnly.GetStartedEndpointKinds());
    }

    [Fact]
    public async Task PublishAsync_Should_DeliverToOtherService_When_PublisherIsSendOnly()
    {
        // arrange
        var sendOnlyRecorder = new MessageRecorder();
        var serviceRecorder = new MessageRecorder();
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var service = await CreateBusAsync(db, serviceRecorder, MessagingRuntimeMode.SendAndReceive);
        await using var sendOnly = await CreateBusAsync(db, sendOnlyRecorder, MessagingRuntimeMode.SendOnly);

        using var scope = sendOnly.Provider.CreateScope();
        var messageBus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await messageBus.PublishAsync(new OrderCreated { OrderId = "ORD-1" }, CancellationToken.None);
        var handledByService = await serviceRecorder.WaitAsync(s_timeout);

        // assert
        Assert.True(handledByService);
        var order = Assert.IsType<OrderCreated>(Assert.Single(serviceRecorder.Messages));
        Assert.Equal("ORD-1", order.OrderId);
        Assert.Equal([ReceiveEndpointKind.Reply], sendOnly.GetStartedEndpointKinds());
    }

    [Fact]
    public async Task StopAsync_Should_KeepSharedAutoDeleteQueue_When_SendOnlyHostStops()
    {
        // arrange
        var serviceRecorder = new MessageRecorder();
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var service = await CreateSharedQueueBusAsync(
            db,
            serviceRecorder,
            MessagingRuntimeMode.SendAndReceive);
        var sendOnly = await CreateSharedQueueBusAsync(db, new MessageRecorder(), MessagingRuntimeMode.SendOnly);
        await sendOnly.DisposeAsync();

        using var scope = service.Provider.CreateScope();
        var messageBus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await messageBus.PublishAsync(new OrderCreated { OrderId = "ORD-1" }, CancellationToken.None);
        var handledByService = await serviceRecorder.WaitAsync(s_timeout);

        // assert
        Assert.True(handledByService);
        var order = Assert.IsType<OrderCreated>(Assert.Single(serviceRecorder.Messages));
        Assert.Equal("ORD-1", order.OrderId);
    }

    private static Task<TestBus> CreateSharedQueueBusAsync(
        DatabaseContext db,
        MessageRecorder recorder,
        MessagingRuntimeMode mode)
        => new ServiceCollection()
            .AddSingleton(recorder)
            .AddMessageBus()
            .AddEventHandler<OrderCreatedHandler>()
            .AddPostgres(t =>
            {
                t.ConnectionString(db.ConnectionString);
                t.Endpoint("shared-orders").Handler<OrderCreatedHandler>().Temporary();
            })
            .RuntimeMode(mode)
            .BuildTestBusAsync();

    private static Task<TestBus> CreateBusAsync(
        DatabaseContext db,
        MessageRecorder recorder,
        MessagingRuntimeMode mode)
        => new ServiceCollection()
            .AddSingleton(recorder)
            .AddMessageBus()
            .AddRequestHandler<GetOrderStatusHandler>()
            .AddRequestHandler<ProcessPaymentHandler>()
            .AddEventHandler<OrderCreatedHandler>()
            .AddPostgres(t => t.ConnectionString(db.ConnectionString))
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
