using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.RabbitMQ.Tests.Helpers;

namespace Mocha.Transport.RabbitMQ.Tests.Behaviors;

[Collection(RabbitMQCollections.Messaging)]
public sealed class CrossHostDeliveryTests(RabbitMQFixture fixture)
{
    [Fact]
    public async Task PublishAsync_Should_DeliverWithTheSameMessageId_When_AnotherHostConsumes()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var vhost = await fixture.CreateVhostAsync();
        var recorder = new MessageRecorder();
        var sent = new DeliveryRecorder();
        var received = new DeliveryRecorder();
        await using var receiver = await CreateReceiverAsync(vhost, received, recorder);
        await using var sender = await CreateSenderAsync(vhost, sent);
        await using var scope = sender.Provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new OrderCreated { OrderId = "ORD-17" }, ct);
        await sent.WaitAsync(MessageDeliveryKind.TransportSent, 1, ct);
        await received.WaitAsync(MessageDeliveryKind.Acknowledged, 1, ct);

        // assert
        var publication = Assert.Single(sent.Of(MessageDeliveryKind.TransportSent));
        var acknowledgement = Assert.Single(received.Of(MessageDeliveryKind.Acknowledged));
        Assert.Equal(publication.MessageId, acknowledgement.MessageId);
        Assert.Equal(["ORD-17"], recorder.Messages.Cast<OrderCreated>().Select(o => o.OrderId));
        Assert.Empty(received.Of(MessageDeliveryKind.HandlerFailed));
    }

    private static Task<TestBus> CreateReceiverAsync(
        VhostContext vhost,
        DeliveryRecorder deliveries,
        MessageRecorder recorder)
        => new ServiceCollection()
            .AddSingleton(vhost.ConnectionFactory)
            .AddSingleton(recorder)
            .AddMessageBus()
            .AddDiagnosticEventListener(deliveries)
            .AddEventHandler<OrderCreatedHandler>()
            .AddRabbitMQ()
            .BuildTestBusAsync();

    private static Task<TestBus> CreateSenderAsync(VhostContext vhost, DeliveryRecorder deliveries)
        => new ServiceCollection()
            .AddSingleton(vhost.ConnectionFactory)
            .AddMessageBus()
            .AddDiagnosticEventListener(deliveries)
            .AddMessage<OrderCreated>()
            .AddRabbitMQ()
            .BuildTestBusAsync();
}
