using Microsoft.Extensions.DependencyInjection;
using Mocha.Testing;
using Mocha.Transport.RabbitMQ.Tests.Helpers;

namespace Mocha.Transport.RabbitMQ.Tests.Behaviors;

[Collection(RabbitMQCollections.Messaging)]
public sealed class MessageTrackingTests(RabbitMQFixture fixture)
{
    [Fact]
    public async Task PublishAsync_Should_LinkDispatchToConsumption_When_HostsShareATracker()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var vhost = await fixture.CreateVhostAsync();
        var tracker = new MessageTracker();
        var recorder = new MessageRecorder();
        await using var receiver = await new ServiceCollection()
            .AddSingleton(vhost.ConnectionFactory)
            .AddSingleton(recorder)
            .AddMessageBus()
            .AddMessageTracking(tracker, "fulfillment")
            .AddEventHandler<OrderCreatedHandler>()
            .AddRabbitMQ()
            .BuildTestBusAsync();
        await using var sender = await new ServiceCollection()
            .AddSingleton(vhost.ConnectionFactory)
            .AddMessageBus()
            .AddMessageTracking(tracker, "orders")
            .AddMessage<OrderCreated>()
            .AddRabbitMQ()
            .BuildTestBusAsync();
        await using var scope = sender.Provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var order = new OrderCreated { OrderId = "ORD-17" };
        await using var session = tracker.BeginSession(TestTimeouts.Signal);

        // act
        await bus.PublishAsync(order, ct);
        var delivered = await session.WaitForConsumedAsync<OrderCreated, OrderCreatedHandler>(
            message => message.OrderId == order.OrderId,
            host: "fulfillment",
            cancellationToken: ct);

        var publicationId = session.Snapshot().Published<OrderCreated>().Single().MessageId;
        await session.WaitForDeliveryAsync(
            MessageDeliveryKind.Acknowledged,
            m => m.Host == "fulfillment" && m.MessageId == publicationId,
            ct);

        // assert
        var result = session.Snapshot();
        var publication = result.Published<OrderCreated>().Single();
        var conversation = result.ForConversation(publication.ConversationId!);
        var consumption = conversation.Consumed<OrderCreated>().Single();
        Assert.Equal("orders", publication.Host);
        Assert.Equal("fulfillment", consumption.Host);
        Assert.Equal(publication.MessageId, consumption.MessageId);
        Assert.Same(delivered, recorder.Messages.Single());
        Assert.Empty(conversation.Failed);
    }

    [Fact]
    public async Task WaitForConsumedAsync_Should_ReturnTheMessage_When_OtherHostConsumesIt()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var vhost = await fixture.CreateVhostAsync();
        var tracker = new MessageTracker();
        var recorder = new MessageRecorder();
        await using var receiver = await CreateReceiverAsync(vhost, tracker, recorder);
        await using var sender = await CreateSenderAsync(vhost, tracker);
        await using var scope = sender.Provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await using var session = tracker.BeginSession(TestTimeouts.Signal);

        // act
        await bus.PublishAsync(new OrderCreated { OrderId = "ORD-18" }, ct);
        var consumed = await session.WaitForConsumedAsync<OrderCreated>(
            host: "fulfillment",
            cancellationToken: ct);

        // assert
        Assert.Equal("ORD-18", consumed.OrderId);
        Assert.Same(consumed, recorder.Messages.Single());
        Assert.Empty(session.Snapshot().Failed);
    }

    [Fact]
    public async Task RunAsync_Should_FailPointingToSessions_When_TransportDoesNotReportQueueDeliveries()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var vhost = await fixture.CreateVhostAsync();
        var tracker = new MessageTracker();
        await using var receiver = await CreateReceiverAsync(vhost, tracker, new MessageRecorder());
        await using var sender = await CreateSenderAsync(vhost, tracker);
        await using var scope = sender.Provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var error = await Assert.ThrowsAsync<MessageTrackingException>(
            () => tracker.RunAsync(
                () => bus.PublishAsync(new OrderCreated { OrderId = "ORD-19" }, ct),
                ct));

        // assert
        Assert.Equal(
            "The run sent OrderCreated from host 'orders' over a transport that does not report "
                + "queue deliveries, so the run cannot tell when its queues are empty. Open a "
                + "session with MessageTracker.BeginSession before the action and wait for the "
                + "expected outcome with one of its WaitFor methods, for example "
                + "WaitForConsumedAsync.",
            error.Message.Split(Environment.NewLine)[0]);
    }

    private static Task<TestBus> CreateReceiverAsync(
        VhostContext vhost,
        MessageTracker tracker,
        MessageRecorder recorder)
        => new ServiceCollection()
            .AddSingleton(vhost.ConnectionFactory)
            .AddSingleton(recorder)
            .AddMessageBus()
            .AddMessageTracking(tracker, "fulfillment")
            .AddEventHandler<OrderCreatedHandler>()
            .AddRabbitMQ()
            .BuildTestBusAsync();

    private static Task<TestBus> CreateSenderAsync(VhostContext vhost, MessageTracker tracker)
        => new ServiceCollection()
            .AddSingleton(vhost.ConnectionFactory)
            .AddMessageBus()
            .AddMessageTracking(tracker, "orders")
            .AddMessage<OrderCreated>()
            .AddRabbitMQ()
            .BuildTestBusAsync();
}
