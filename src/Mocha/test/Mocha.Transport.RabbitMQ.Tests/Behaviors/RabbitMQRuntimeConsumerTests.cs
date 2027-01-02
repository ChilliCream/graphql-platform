using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.RabbitMQ.Tests.Helpers;

namespace Mocha.Transport.RabbitMQ.Tests.Behaviors;

[Collection(RabbitMQCollections.Messaging)]
public sealed class RabbitMQRuntimeConsumerTests(RabbitMQFixture fixture)
{
    [Fact]
    public async Task AddConsumerAsync_Should_LeaveTheBusUnchanged_When_TransportCannotAddIt()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var vhost = await fixture.CreateVhostAsync();
        var builder = new ServiceCollection()
            .AddSingleton(vhost.ConnectionFactory)
            .AddSingleton(new MessageRecorder())
            .AddMessageBus()
            .AddEventHandler<OrderCreatedHandler>()
            .AddRabbitMQ();
        await using var bus = await builder.BuildTestBusAsync();
        var runtime = (MessagingRuntime)bus.Provider.GetRequiredService<IMessagingRuntime>();
        var before = Snapshot(runtime, bus.Transport);

        // act
        var exception = await Record.ExceptionAsync(
            async () => await runtime.AddConsumerAsync(new SpyConsumer(), null, ct));

        // assert
        Assert.IsType<NotSupportedException>(exception);
        Assert.Equal(
            "The transport 'rabbitmq' cannot add a receive endpoint to a running bus.",
            exception.Message);
        Assert.Equal(before, Snapshot(runtime, bus.Transport));
    }

    private static string Snapshot(
        MessagingRuntime runtime,
        RabbitMQMessagingTransport transport)
        => JsonSerializer.Serialize(
            new
            {
                Inbound = runtime.Router.InboundRoutes.Select(route => route.Describe()),
                Outbound = runtime.Router.OutboundRoutes.Select(route => route.Describe()),
                Transport = transport.Describe(),
                Router = runtime.Endpoints.Endpoints
                    .Select(endpoint => endpoint.Address.ToString())
                    .Order()
            });

    private sealed class SpyConsumer : Consumer
    {
        protected override void Configure(IConsumerDescriptor descriptor)
        {
            descriptor.Name("Spy");
            descriptor.AddRoute(
                route => route
                    .MessageType(typeof(OrderCreated))
                    .Kind(InboundRouteKind.Subscribe));
        }

        protected override ValueTask ConsumeAsync(IConsumeContext context)
            => ValueTask.CompletedTask;
    }
}
