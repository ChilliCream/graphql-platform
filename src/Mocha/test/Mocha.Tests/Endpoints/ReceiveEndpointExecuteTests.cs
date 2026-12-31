using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;
using Mocha.Transport.InMemory;

namespace Mocha.Tests;

public sealed class ReceiveEndpointExecuteTests
{
    private const string Failure = "receive failed";

    [Fact]
    public async Task ExecuteAsync_Should_Throw_When_ReceiveMiddlewareOutsideFaultThrows()
    {
        // arrange
        var middleware = new ReceiveMiddlewareConfiguration(
            static (_, _) => static _ => throw new InvalidOperationException(Failure),
            "Throwing");
        await using var provider = CreateProvider(
            b => b.ConfigureMessageBus(bus => bus.UseReceive(middleware, before: ReceiveMiddlewares.DeadLetter.Key)));
        var endpoint = await StartEndpointAsync(provider);

        // act
        var execute = () => endpoint
            .ExecuteAsync(
                static (context, envelope) => context.SetEnvelope(envelope),
                new MessageEnvelope(),
                TestContext.Current.CancellationToken)
            .AsTask();

        // assert
        var error = await Assert.ThrowsAsync<InvalidOperationException>(execute);
        Assert.Equal(Failure, error.Message);
    }

    [Fact]
    public async Task ExecuteAsync_Should_Throw_When_ConfigureThrows()
    {
        // arrange
        await using var provider = CreateProvider(_ => { });
        var endpoint = await StartEndpointAsync(provider);

        // act
        var execute = () => endpoint
            .ExecuteAsync<object?>(
                static (_, _) => throw new InvalidOperationException(Failure),
                null,
                TestContext.Current.CancellationToken)
            .AsTask();

        // assert
        var error = await Assert.ThrowsAsync<InvalidOperationException>(execute);
        Assert.Equal(Failure, error.Message);
    }

    [Fact]
    public async Task RedeliverAsync_Should_ThrowNotSupported_When_EndpointDoesNotSupportIt()
    {
        // arrange
        await using var provider = CreateProvider(_ => { });
        var supported = await StartEndpointAsync(provider);
        var endpoint = new UnsupportedEndpoint(supported.Transport);
        var consumer = provider.GetMessagingRuntime().Consumers.First();

        // act
        var redeliver = () => endpoint
            .RedeliverAsync(
                new MessageEnvelope(),
                consumer,
                "again",
                TestContext.Current.CancellationToken)
            .AsTask();

        // assert
        var error = await Assert.ThrowsAsync<NotSupportedException>(redeliver);
        Assert.Equal(
            "The transport 'memory' cannot deliver a message to one handler again.",
            error.Message);
    }

    private static ServiceProvider CreateProvider(Action<IMessageBusHostBuilder> configure)
    {
        var builder = new ServiceCollection().AddMessageBus().AddEventHandler<TicketHandler>();
        configure(builder);
        builder.AddInMemory();
        return builder.Services.BuildServiceProvider();
    }

    private static async Task<ReceiveEndpoint> StartEndpointAsync(ServiceProvider provider)
    {
        var runtime = provider.GetMessagingRuntime();
        await runtime.StartAsync(TestContext.Current.CancellationToken);
        return runtime.Transports.Single().ReceiveEndpoints.Single(e => e.Kind == ReceiveEndpointKind.Default);
    }

    private sealed class UnsupportedEndpoint(MessagingTransport transport)
        : ReceiveEndpoint(transport)
    {
        protected override void OnInitialize(
            IMessagingConfigurationContext context,
            ReceiveEndpointConfiguration configuration)
        { }

        protected override ValueTask OnStartAsync(
            IMessagingRuntimeContext context,
            CancellationToken cancellationToken)
            => default;

        protected override ValueTask OnStopAsync(
            IMessagingRuntimeContext context,
            CancellationToken cancellationToken)
            => default;
    }

    public sealed record Ticket(int Id);

    public sealed class TicketHandler : IEventHandler<Ticket>
    {
        public ValueTask HandleAsync(Ticket message, CancellationToken cancellationToken) => default;
    }
}
