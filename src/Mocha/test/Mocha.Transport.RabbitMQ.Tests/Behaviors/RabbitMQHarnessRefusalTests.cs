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
        services.AddMessageBus().AddRabbitMQ();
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
}
