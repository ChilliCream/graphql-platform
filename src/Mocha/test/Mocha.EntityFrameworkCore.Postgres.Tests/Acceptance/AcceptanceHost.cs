using Microsoft.Extensions.DependencyInjection;
using Mocha.Testing;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Acceptance;

internal sealed class AcceptanceHost : IAsyncDisposable
{
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    private readonly ServiceProvider _provider;
    private readonly IAsyncDisposable _running;

    private AcceptanceHost(ServiceProvider provider, IAsyncDisposable running)
    {
        _provider = provider;
        _running = running;
    }

    public IServiceProvider Services => _provider;

    public static async Task<AcceptanceHost> StartAsync(
        Action<IServiceCollection, IMessageBusHostBuilder> configure,
        MessagingWorkers workers = MessagingWorkers.All,
        Func<IServiceProvider, Task>? prepare = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        configure(services, services.AddMessageBus());
        var provider = services.BuildServiceProvider();
        try
        {
            if (prepare is not null)
            {
                await prepare(provider);
            }

            var running = await provider.StartMessageBusAsync(workers, TestContext.Current.CancellationToken);
            return new AcceptanceHost(provider, running);
        }
        catch
        {
            await provider.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _running.DisposeAsync();
        }
        finally
        {
            await _provider.DisposeAsync();
        }
    }
}
