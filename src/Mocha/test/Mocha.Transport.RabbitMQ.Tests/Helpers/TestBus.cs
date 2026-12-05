using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Transport.RabbitMQ.Tests.Helpers;

public sealed class TestBus(ServiceProvider provider, MessagingRuntime runtime) : IAsyncDisposable
{
    public ServiceProvider Provider => provider;

    /// <summary>
    /// Gets the RabbitMQ transport of the bus.
    /// </summary>
    public RabbitMQMessagingTransport Transport => runtime.Transports.OfType<RabbitMQMessagingTransport>().Single();

    /// <summary>
    /// Gets the kinds of the receive endpoints of the transport that are started.
    /// </summary>
    public ReceiveEndpointKind[] GetStartedEndpointKinds()
        => Transport.ReceiveEndpoints.Where(endpoint => endpoint.IsStarted).Select(endpoint => endpoint.Kind).ToArray();

    public async ValueTask DisposeAsync()
    {
        // A host stops with a shutdown timeout, after which handlers that still run are cancelled.
        using var shutdownTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        foreach (var transport in runtime.Transports)
        {
            if (transport.IsStarted)
            {
                await transport.StopAsync(runtime, shutdownTimeout.Token);
            }
        }

        await provider.DisposeAsync();
    }
}

internal static class MessageBusHostBuilderTestExtensions
{
    public static Task<TestBus> BuildTestBusAsync(this IMessageBusHostBuilder builder)
        => builder.BuildTestBusAsync(MessagingRuntimeMode.SendAndReceive);

    public static async Task<TestBus> BuildTestBusAsync(this IMessageBusHostBuilder builder, MessagingRuntimeMode mode)
    {
        var provider = builder.Services.BuildServiceProvider();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        try
        {
            await runtime.StartAsync(mode, TestContext.Current.CancellationToken);
            return new TestBus(provider, runtime);
        }
        catch
        {
            await provider.DisposeAsync();
            throw;
        }
    }

    public static MessagingRuntime BuildRuntime(this IMessageBusHostBuilder builder)
    {
        var provider = builder.Services.BuildServiceProvider();
        return (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
    }
}
