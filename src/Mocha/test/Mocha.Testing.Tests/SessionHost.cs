using Microsoft.Extensions.DependencyInjection;
using Mocha.Sagas;
using Mocha.Transport.InMemory;

namespace Mocha.Testing.Tests;

internal sealed class SessionHost : IAsyncDisposable
{
    private readonly ServiceProvider _provider;
    private readonly IAsyncDisposable _running;
    private readonly AsyncServiceScope _scope;

    private SessionHost(ServiceProvider provider, IAsyncDisposable running, MessageTracker tracker)
    {
        _provider = provider;
        _running = running;
        _scope = provider.CreateAsyncScope();
        Tracker = tracker;
    }

    public MessageTracker Tracker { get; }

    public IServiceProvider Services => _scope.ServiceProvider;

    public IMessageBus Bus => Services.GetRequiredService<IMessageBus>();

    public static async Task<SessionHost> StartAsync(
        Action<IMessageBusHostBuilder> configure,
        CancellationToken cancellationToken,
        MessageTracker? tracker = null)
    {
        tracker ??= new MessageTracker();
        var services = new ServiceCollection();
        configure(services.AddMessageBus().AddInMemory().AddMessageTracking(tracker));
        services.AddInMemorySagas();
        var provider = services.BuildServiceProvider(validateScopes: true);
        return new(provider, await provider.StartMessageBusAsync(cancellationToken), tracker);
    }

    public async ValueTask DisposeAsync()
    {
        await _scope.DisposeAsync();
        await _running.DisposeAsync();
        await _provider.DisposeAsync();
    }
}
