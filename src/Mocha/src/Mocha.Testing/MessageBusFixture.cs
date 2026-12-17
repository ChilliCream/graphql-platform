using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.InMemory;

namespace Mocha.Testing;

/// <summary>Owns a fresh test provider, its workers, and a scoped bus for one scenario.</summary>
public sealed class MessageBusFixture : IAsyncDisposable
{
    private readonly ServiceProvider _provider;
    private readonly IAsyncDisposable _running;
    private readonly AsyncServiceScope _scope;

    private MessageBusFixture(
        ServiceProvider provider,
        AsyncServiceScope scope,
        IAsyncDisposable running,
        MessageTracker tracker)
    {
        _provider = provider;
        _scope = scope;
        _running = running;
        Tracker = tracker;
    }

    public MessageTracker Tracker { get; }
    public IServiceProvider Services => _scope.ServiceProvider;
    public IMessageBus Bus => Services.GetRequiredService<IMessageBus>();

    /// <summary>Runs a real in-memory bus with the configured handlers and services.</summary>
    public static async Task<MessageBusFixture> StartAsync(
        Action<IMessageBusHostBuilder> configure,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var tracker = new MessageTracker();
        var builder = new ServiceCollection().AddMessageBus().AddInMemory().AddMessageTracking(tracker);
        configure(builder);
        var provider = builder.Services.BuildServiceProvider(validateScopes: true);
        try
        {
            var running = await provider.StartMessageBusAsync(cancellationToken).ConfigureAwait(false);
            return new(provider, provider.CreateAsyncScope(), running, tracker);
        }
        catch
        {
            await provider.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await using var provider = _provider.ConfigureAwait(false);
        await using var running = _running.ConfigureAwait(false);
        await _scope.DisposeAsync().ConfigureAwait(false);
    }
}
