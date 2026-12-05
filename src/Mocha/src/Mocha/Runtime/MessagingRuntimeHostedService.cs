using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Mocha;

/// <summary>
/// Hosted service that starts and stops the messaging runtime with the host.
/// </summary>
internal sealed class MessagingRuntimeHostedService(
    IMessagingRuntime runtime,
    IOptions<MessageBusHostOptions> options) : IHostedService
{
    private readonly MessagingRuntime _runtime = (MessagingRuntime)runtime;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var hostOptions = options.Value;
        hostOptions.IsRuntimeStarted = true;

        await _runtime.StartAsync(hostOptions.RuntimeMode, cancellationToken);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _runtime.StopAsync(cancellationToken);
    }
}
