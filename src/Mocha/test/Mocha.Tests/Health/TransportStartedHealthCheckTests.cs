using Microsoft.Extensions.DependencyInjection;
using Mocha.Tests.IntegrationTests;
using Mocha.Transport.InMemory;

namespace Mocha.Tests.Health;

public sealed class TransportStartedHealthCheckTests
{
    [Fact]
    public async Task CheckAsync_Should_ReportTransport_When_TransportIsNotStarted()
    {
        // arrange
        await using var provider = CreateBus();
        var runtime = provider.GetRequiredService<IMessagingRuntime>();
        var check = Assert.Single(runtime.Services.GetServices<IMessageBusHealthCheck>());
        var context = new MessageBusHealthContext();

        // act
        await check.CheckAsync(context, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal([new MessageBusHealthFailure("orders", "Transport 'orders' is not started.")], context.Failures);
    }

    [Fact]
    public async Task CheckAsync_Should_ReportNothing_When_TransportAndEndpointsAreStarted()
    {
        // arrange
        await using var provider = CreateBus();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(TestContext.Current.CancellationToken);
        var check = Assert.Single(runtime.Services.GetServices<IMessageBusHealthCheck>());
        var context = new MessageBusHealthContext();

        // act
        await check.CheckAsync(context, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal([], context.Failures);
    }

    [Fact]
    public async Task CheckAsync_Should_ReportEndpoint_When_ReceiveEndpointIsStopped()
    {
        // arrange
        await using var provider = CreateBus();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(TestContext.Current.CancellationToken);
        var endpoint = runtime.Transports.Single().ReceiveEndpoints.First();
        await endpoint.StopAsync(runtime, TestContext.Current.CancellationToken);
        var check = Assert.Single(runtime.Services.GetServices<IMessageBusHealthCheck>());
        var context = new MessageBusHealthContext();

        // act
        await check.CheckAsync(context, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(
            [
                new MessageBusHealthFailure(
                    "orders",
                    $"Receive endpoint '{endpoint.Name}' of transport 'orders' is not started.")
            ],
            context.Failures);
    }

    [Fact]
    public async Task CheckAsync_Should_ReportNothing_When_DispatchOnlyTransportRunsOnlyReplyEndpoints()
    {
        // arrange
        await using var provider = CreateBusWithHandler(MessagingRuntimeMode.DispatchOnly);
        var runtime = provider.GetMessagingRuntime();
        await runtime.StartAsync(TestContext.Current.CancellationToken);
        var check = Assert.Single(runtime.Services.GetServices<IMessageBusHealthCheck>());
        var context = new MessageBusHealthContext();

        // act
        await check.CheckAsync(context, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal([ReceiveEndpointKind.Reply], runtime.Transports.Single().ReceiveEndpoints.GetStartedEndpointKinds());
        Assert.Equal([], context.Failures);
    }

    [Fact]
    public async Task CheckAsync_Should_ReportEndpoint_When_DispatchOnlyReplyEndpointIsStopped()
    {
        // arrange
        await using var provider = CreateBusWithHandler(MessagingRuntimeMode.DispatchOnly);
        var runtime = provider.GetMessagingRuntime();
        await runtime.StartAsync(TestContext.Current.CancellationToken);
        var endpoint = runtime.Transports.Single().ReplyReceiveEndpoint!;
        await endpoint.StopAsync(runtime, TestContext.Current.CancellationToken);
        var check = Assert.Single(runtime.Services.GetServices<IMessageBusHealthCheck>());
        var context = new MessageBusHealthContext();

        // act
        await check.CheckAsync(context, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(
            [
                new MessageBusHealthFailure(
                    "orders",
                    $"Receive endpoint '{endpoint.Name}' of transport 'orders' is not started.")
            ],
            context.Failures);
    }

    [Fact]
    public async Task CheckAsync_Should_ReportEndpoint_When_DispatchAndReceiveEndpointIsStopped()
    {
        // arrange
        await using var provider = CreateBusWithHandler(MessagingRuntimeMode.DispatchAndReceive);
        var runtime = provider.GetMessagingRuntime();
        await runtime.StartAsync(TestContext.Current.CancellationToken);
        var endpoint = runtime.Transports.Single().ReceiveEndpoints.Single(e => e.Kind == ReceiveEndpointKind.Default);
        await endpoint.StopAsync(runtime, TestContext.Current.CancellationToken);
        var check = Assert.Single(runtime.Services.GetServices<IMessageBusHealthCheck>());
        var context = new MessageBusHealthContext();

        // act
        await check.CheckAsync(context, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(
            [
                new MessageBusHealthFailure(
                    "orders",
                    $"Receive endpoint '{endpoint.Name}' of transport 'orders' is not started.")
            ],
            context.Failures);
    }

    private static ServiceProvider CreateBusWithHandler(MessagingRuntimeMode mode)
    {
        var services = new ServiceCollection();
        services.AddSingleton(new MessageRecorder());
        services
            .AddMessageBus()
            .RuntimeMode(mode)
            .AddRequestHandler<ProcessPaymentHandler>()
            .AddInMemory(t => t.Name("orders"));
        return services.BuildServiceProvider();
    }

    private static ServiceProvider CreateBus()
    {
        var services = new ServiceCollection();
        services.AddMessageBus().AddInMemory(t => t.Name("orders"));
        return services.BuildServiceProvider();
    }
}
