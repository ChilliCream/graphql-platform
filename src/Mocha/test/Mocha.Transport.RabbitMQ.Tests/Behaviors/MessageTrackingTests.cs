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
}
