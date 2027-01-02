using Microsoft.Extensions.DependencyInjection;
using Mocha.Testing;
using Mocha.Transport.RabbitMQ.Tests.Helpers;

namespace Mocha.Transport.RabbitMQ.Tests.Behaviors;

[Collection(RabbitMQCollections.Messaging)]
public sealed class RabbitMQHarnessRefusalTests(RabbitMQFixture fixture)
{
    [Fact]
    public async Task WaitUntilIdleAsync_Should_Throw_When_TransportDoesNotReportDeliveries()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var vhost = await fixture.CreateVhostAsync();
        var services = new ServiceCollection()
            .AddSingleton(vhost.ConnectionFactory)
            .AddMessageBusTestHarness();
        // Mocha cannot tell the queues of an exchange with an alternate exchange.
        services.AddMessageBus().AddRabbitMQ(t =>
        {
            t.DeclareExchange("unrouted");
            t.DeclareExchange("orders").AlternateExchange("unrouted");
        });
        await using var provider = services.BuildServiceProvider();
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await harness.StartAsync(ct);

        // act
        var error = await Assert.ThrowsAsync<MessageBusTestHarnessException>(
            () => harness.WaitUntilIdleAsync(ct));

        // assert
        Assert.Equal(
            "harness.WaitUntilIdleAsync is not supported on rabbitmq: the transport does not "
            + "report its queue deliveries.\nRun this test on a transport that does (in-memory, "
            + "PostgreSQL).",
            error.Message);
    }

    [Fact]
    public async Task ResetAsync_Should_Throw_When_TransportCannotEmptyItsQueues()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var vhost = await fixture.CreateVhostAsync();
        var services = new ServiceCollection()
            .AddSingleton(vhost.ConnectionFactory)
            .AddMessageBusTestHarness();
        services.AddMessageBus().AddRabbitMQ();
        await using var provider = services.BuildServiceProvider();
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await harness.StartAsync(ct);
        await using (var scope = provider.CreateAsyncScope())
        {
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            await bus.PublishAsync(new OrderCreated { OrderId = "o1" }, ct);
        }

        var recorded = harness.ToString();

        // act
        var error = await Assert.ThrowsAsync<MessageBusTestHarnessException>(
            () => harness.ResetAsync(ct));
        var again = await Assert.ThrowsAsync<MessageBusTestHarnessException>(
            () => harness.ResetAsync(ct));

        // assert
        const string expected =
            "harness.ResetAsync is not supported on rabbitmq: the transport cannot empty its "
            + "queues.\nRun this test on a transport that does (in-memory, PostgreSQL).";
        Assert.Equal(expected, error.Message);
        Assert.Equal(expected, again.Message);
        Assert.Equal("OrderCreated  published\n  {\"OrderId\":\"o1\"}", recorded);
        Assert.Equal(recorded, harness.ToString());
    }
}
