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

    /// <summary>
    /// Waits until the host has no messaging work left: nothing queued, running, due, or committed
    /// to the outbox and unsent. A message scheduled for later and a retry delay on a test clock do
    /// not count.
    /// </summary>
    /// <remarks>
    /// Work that a handler starts outside messaging and does not await is not seen. Only the token
    /// ends the wait for a host that stays busy.
    /// </remarks>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <exception cref="MessageBusTestHarnessException">
    /// A transport does not report its queue deliveries, or a request was sent that nothing in the
    /// host can answer.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The token was cancelled while the host was busy. The message lists the pending work.
    /// </exception>
    public async Task WaitUntilIdleAsync(CancellationToken cancellationToken)
    {
        ThrowIfQueueDeliveriesAreNotReported("harness.WaitUntilIdleAsync");

        await _services
            .GetRequiredService<HarnessRecorder>()
            .WaitUntilIdleAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Refuses a call that needs to see every queue delivery, on a transport that does not report
    /// them.
    /// </summary>
    internal void ThrowIfQueueDeliveriesAreNotReported(string call)
    {
        foreach (var transport in _services.GetRequiredService<IMessagingRuntime>().Transports)
        {
            if (!transport.ReportsQueueDeliveries)
            {
                throw ThrowHelper.QueueDeliveriesNotReported(call, transport.Name);
            }
        }
    }
}
