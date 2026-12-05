using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Mocha.Transport.InMemory;

namespace Mocha.Tests;

public sealed class MessagingRuntimeHostedServiceTests
{
    [Fact]
    public async Task StopAsync_Should_StopTransportsAndEndpoints_When_HostStops()
    {
        // arrange
        await using var provider = CreateProvider();
        var hostedService = GetHostedService(provider);
        var runtime = provider.GetMessagingRuntime();
        await hostedService.StartAsync(TestContext.Current.CancellationToken);

        // act
        await hostedService.StopAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.False(runtime.IsStarted);
        Assert.All(runtime.Transports, transport => Assert.False(transport.IsStarted));
        Assert.All(
            runtime.Transports.SelectMany(transport => transport.ReceiveEndpoints),
            endpoint => Assert.False(endpoint.IsStarted));
    }

    [Fact]
    public async Task StartAsync_Should_Throw_When_HostWasStopped()
    {
        // arrange
        await using var provider = CreateProvider();
        var hostedService = GetHostedService(provider);
        await hostedService.StartAsync(TestContext.Current.CancellationToken);
        await hostedService.StopAsync(TestContext.Current.CancellationToken);

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => hostedService.StartAsync(TestContext.Current.CancellationToken));

        // assert
        Assert.Equal("Messaging runtime is stopped and cannot be started again", exception.Message);
    }

    [Fact]
    public async Task DisposeAsync_Should_StopTransports_When_ServiceProviderIsDisposed()
    {
        // arrange
        var provider = CreateProvider();
        var runtime = provider.GetMessagingRuntime();
        await GetHostedService(provider).StartAsync(TestContext.Current.CancellationToken);

        // act
        await provider.DisposeAsync();

        // assert
        Assert.False(runtime.IsStarted);
        Assert.All(runtime.Transports, transport => Assert.False(transport.IsStarted));
    }

    [Fact]
    public async Task StartAsync_Should_StartOnlyReplyEndpoints_When_HostModeIsSendOnly()
    {
        // arrange
        await using var provider = CreateProvider();
        var runtime = provider.GetMessagingRuntime();
        new TestHost(provider).SetMessagingRuntimeMode(MessagingRuntimeMode.SendOnly);

        // act
        await GetHostedService(provider).StartAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(MessagingRuntimeMode.SendOnly, runtime.Mode);
        Assert.Equal(
            [
                (ReceiveEndpointKind.Default, false),
                (ReceiveEndpointKind.Default, false),
                (ReceiveEndpointKind.Reply, true)
            ],
            runtime.Transports
                .SelectMany(transport => transport.ReceiveEndpoints)
                .GetEndpointStates());
    }

    [Fact]
    public async Task StartAsync_Should_StartAllEndpoints_When_HostModeIsNotSet()
    {
        // arrange
        await using var provider = CreateProvider();
        var runtime = provider.GetMessagingRuntime();

        // act
        await GetHostedService(provider).StartAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(MessagingRuntimeMode.SendAndReceive, runtime.Mode);
        Assert.Equal(
            [
                (ReceiveEndpointKind.Default, true),
                (ReceiveEndpointKind.Default, true),
                (ReceiveEndpointKind.Reply, true)
            ],
            runtime.Transports
                .SelectMany(transport => transport.ReceiveEndpoints)
                .GetEndpointStates());
    }

    [Fact]
    public async Task StopAsync_Should_StopAllEndpoints_When_HostModeIsSendOnly()
    {
        // arrange
        await using var provider = CreateProvider();
        var runtime = provider.GetMessagingRuntime();
        new TestHost(provider).SetMessagingRuntimeMode(MessagingRuntimeMode.SendOnly);
        var hostedService = GetHostedService(provider);
        await hostedService.StartAsync(TestContext.Current.CancellationToken);

        // act
        await hostedService.StopAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.False(runtime.IsStarted);
        Assert.All(runtime.Transports, transport => Assert.False(transport.IsStarted));
        Assert.All(
            runtime.Transports.SelectMany(transport => transport.ReceiveEndpoints),
            endpoint => Assert.False(endpoint.IsStarted));
    }

    [Fact]
    public async Task SetMessagingRuntimeMode_Should_SetOptionAndReturnHost_When_ModeIsGiven()
    {
        // arrange
        await using var provider = CreateProvider();
        var host = new TestHost(provider);

        // act
        var result = host.SetMessagingRuntimeMode(MessagingRuntimeMode.SendOnly);

        // assert
        Assert.Same(host, result);
        Assert.Equal(
            MessagingRuntimeMode.SendOnly,
            provider.GetRequiredService<IOptions<MessageBusHostOptions>>().Value.RuntimeMode);
    }

    [Fact]
    public async Task SetMessagingRuntimeMode_Should_Throw_When_MessageBusHasStarted()
    {
        // arrange
        await using var provider = CreateProvider();
        await GetHostedService(provider).StartAsync(TestContext.Current.CancellationToken);
        var host = new TestHost(provider);

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => host.SetMessagingRuntimeMode(MessagingRuntimeMode.SendOnly));

        // assert
        Assert.Equal("The messaging runtime mode cannot be changed after the message bus has started", exception.Message);
        Assert.Equal(
            MessagingRuntimeMode.SendAndReceive,
            provider.GetRequiredService<IOptions<MessageBusHostOptions>>().Value.RuntimeMode);
    }

    [Fact]
    public void SetMessagingRuntimeMode_Should_Throw_When_HostIsNull()
    {
        // arrange
        IHost host = null!;

        // act
        var exception = Assert.Throws<ArgumentNullException>(
            () => host.SetMessagingRuntimeMode(MessagingRuntimeMode.SendOnly));

        // assert
        Assert.Equal("host", exception.ParamName);
    }

    private static ServiceProvider CreateProvider()
        => new ServiceCollection()
            .AddMessageBus()
            .AddEventHandler<EventHandler>()
            .AddBatchHandler<BatchHandler>(o => o.MaxBatchSize = 1)
            .AddInMemory(t =>
            {
                t.Queue("events").Handler<EventHandler>();
                t.Queue("batches").Handler<BatchHandler>();
            })
            .Services.BuildServiceProvider();

    private static MessagingRuntimeHostedService GetHostedService(IServiceProvider provider)
        => provider.GetServices<IHostedService>().OfType<MessagingRuntimeHostedService>().Single();

    private sealed class TestHost(IServiceProvider services) : IHost
    {
        public IServiceProvider Services => services;

        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void Dispose()
        {
        }
    }

    public sealed record TestEvent(string Name);

    public sealed class EventHandler : IEventHandler<TestEvent>
    {
        public ValueTask HandleAsync(TestEvent message, CancellationToken cancellationToken)
            => ValueTask.CompletedTask;
    }

    public sealed class BatchHandler : IBatchEventHandler<TestEvent>
    {
        public ValueTask HandleAsync(IMessageBatch<TestEvent> messages, CancellationToken cancellationToken)
            => ValueTask.CompletedTask;
    }
}
