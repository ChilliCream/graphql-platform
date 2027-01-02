using Microsoft.Extensions.DependencyInjection;
using Mocha.Testing;

namespace Mocha.TestHelpers;

/// <summary>
/// A host with a harness, as one of the transports builds it.
/// </summary>
public sealed class HarnessHost(ServiceProvider provider, Func<ValueTask> cleanup)
    : IAsyncDisposable
{
    public IServiceProvider Services => provider;

    public MessageBusTestHarness Harness { get; } =
        provider.GetRequiredService<MessageBusTestHarness>();

    /// <summary>
    /// Runs the action with the bus of a new scope.
    /// </summary>
    public async Task RunAsync(Func<IMessageBus, ValueTask> action)
    {
        var scope = provider.CreateAsyncScope();
        await using var scopeDisposal = scope.ConfigureAwait(false);
        await action(scope.ServiceProvider.GetRequiredService<IMessageBus>()).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await provider.DisposeAsync().ConfigureAwait(false);
        await cleanup().ConfigureAwait(false);
    }
}
