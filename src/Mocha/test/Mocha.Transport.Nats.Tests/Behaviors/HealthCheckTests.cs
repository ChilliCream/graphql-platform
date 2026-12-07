using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.Nats.Tests.Fixtures;
using Mocha.Transport.Nats.Tests.Helpers;

namespace Mocha.Transport.Nats.Tests.Behaviors;

[Collection(JetStreamCollection.Name)]
public sealed class HealthCheckTests(JetStreamFixture fixture)
{
    [Fact]
    public async Task HealthCheck_Should_ReportNoFailures_When_TransportIsStarted()
    {
        // arrange
        await using var scope = await fixture.CreateScopeAsync();
        await using var bus = await BuildBusAsync(scope);

        // act
        var context = await CheckAsync(bus);

        // assert
        Assert.Empty(context.Failures);
    }

    [Fact]
    public async Task HealthCheck_Should_ReportTheTransport_When_AReceiveEndpointIsStopped()
    {
        // arrange
        await using var scope = await fixture.CreateScopeAsync();
        await using var bus = await BuildBusAsync(scope);
        var transport = bus.Runtime.Transports.OfType<NatsMessagingTransport>().Single();
        await transport.ReceiveEndpoints.First().StopAsync(bus.Runtime, TestContext.Current.CancellationToken);

        // act
        var context = await CheckAsync(bus);

        // assert
        var failure = Assert.Single(context.Failures);
        Assert.Equal(transport.Name, failure.Name);
    }

    private async Task<TestBus> BuildBusAsync(JetStreamScope scope)
        => await new ServiceCollection()
            .AddSingleton(fixture.Connection)
            .AddMessageBus()
            .AddEventHandler<PingHandler>()
            .AddNats(nats => nats.StreamName(scope.StreamName))
            .BuildTestBusAsync();

    private static async Task<MessageBusHealthContext> CheckAsync(TestBus bus)
    {
        var context = new MessageBusHealthContext();

        foreach (var check in bus.Runtime.Services.GetServices<IMessageBusHealthCheck>())
        {
            await check.CheckAsync(context, TestContext.Current.CancellationToken);
        }

        return context;
    }

    public sealed record Ping;

    public sealed class PingHandler : IEventHandler<Ping>
    {
        public ValueTask HandleAsync(Ping message, CancellationToken cancellationToken) => default;
    }
}
