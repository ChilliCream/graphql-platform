using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Testing;

/// <summary>
/// The test harness of one host. Add it with
/// <see cref="MessageBusTestHarnessServiceCollectionExtensions.AddMessageBusTestHarness"/> and
/// get it from the container of the host.
/// </summary>
public sealed class MessageBusTestHarness
{
    private readonly IServiceProvider _services;

    // The runtime is built on first use, so it is not resolved here.
    internal MessageBusTestHarness(IServiceProvider services)
    {
        _services = services;
    }

    /// <summary>
    /// Starts the message bus and its messaging workers, for a bare service container only. A real
    /// host starts the bus itself. Disposing the container stops what this call started.
    /// </summary>
    /// <param name="cancellationToken">Cancels the start.</param>
    /// <exception cref="InvalidOperationException">The message bus is already running.</exception>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var runtime = _services.GetRequiredService<IMessagingRuntime>();
        if (runtime is MessagingRuntime { IsStarted: true })
        {
            throw ThrowHelper.MessageBusAlreadyRunning();
        }

        var workers = _services.GetMessagingHostedServices(MessagingWorkers.All).ToArray();

        // Resolved after the workers, so the container disposes it first and it can stop them.
        var lifetime = _services.GetRequiredService<HarnessBusLifetime>();
        await lifetime.StartAsync(workers, cancellationToken).ConfigureAwait(false);
    }
}
