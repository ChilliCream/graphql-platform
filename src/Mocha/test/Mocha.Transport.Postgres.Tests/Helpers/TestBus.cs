using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Transport.Postgres.Tests.Helpers;

public sealed class TestBus(ServiceProvider provider, MessagingRuntime runtime) : IAsyncDisposable
{
    public ServiceProvider Provider => provider;

    /// <summary>
    /// Gets the PostgreSQL transport of the bus.
    /// </summary>
    public PostgresMessagingTransport Transport => runtime.Transports.OfType<PostgresMessagingTransport>().Single();

    /// <summary>
    /// Gets the kinds of the receive endpoints of the transport that are started.
    /// </summary>
    public ReceiveEndpointKind[] GetStartedEndpointKinds()
        => Transport.ReceiveEndpoints.Where(endpoint => endpoint.IsStarted).Select(endpoint => endpoint.Kind).ToArray();

    public async ValueTask DisposeAsync()
    {
        foreach (var transport in runtime.Transports)
        {
            if (transport.IsStarted)
            {
                await transport.StopAsync(runtime, CancellationToken.None);
            }
        }

        await provider.DisposeAsync();
    }
}

internal static class PostgresTestBusExtensions
{
    public static Task<TestBus> BuildTestBusAsync(this IMessageBusHostBuilder builder)
        => builder.BuildTestBusAsync(MessagingRuntimeMode.SendAndReceive);

    public static async Task<TestBus> BuildTestBusAsync(this IMessageBusHostBuilder builder, MessagingRuntimeMode mode)
    {
        var provider = builder.Services.BuildServiceProvider();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(mode, CancellationToken.None);
        return new TestBus(provider, runtime);
    }
}
