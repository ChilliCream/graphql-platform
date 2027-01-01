using Microsoft.Extensions.DependencyInjection;
using Mocha.Testing;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Acceptance;

internal sealed class AcceptanceHost : IAsyncDisposable
{
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    private readonly ServiceProvider _provider;

    private AcceptanceHost(ServiceProvider provider)
    {
        _provider = provider;
    }

    public IServiceProvider Services => _provider;

    public MessageBusTestHarness Harness => _provider.GetRequiredService<MessageBusTestHarness>();

    public static async Task<AcceptanceHost> StartAsync(
        Action<IServiceCollection, IMessageBusHostBuilder> configure,
        Func<IServiceProvider, Task>? prepare = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMessageBusTestHarness();
        configure(services, services.AddMessageBus());
        var host = new AcceptanceHost(services.BuildServiceProvider());
        try
        {
            if (prepare is not null)
            {
                await prepare(host.Services);
            }

            await host.Harness.StartAsync(TestContext.Current.CancellationToken);
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    public ValueTask DisposeAsync() => _provider.DisposeAsync();
}
