using Microsoft.Extensions.Hosting;

namespace Foam;

// The check runs in StartingAsync so that it fails the start before any hosted service, the web server
// included, has started.
internal sealed class StartupServiceCheck(IServiceProvider services, StartupStepLists steps) : IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken cancellationToken)
    {
        if (ServiceValidationVisitor.FindProbe(services) is not { } probe)
        {
            throw ThrowHelper.StartupProbeUnavailable();
        }

        if (steps.Lists.Count == 0)
        {
            throw ThrowHelper.StartupStepsUnavailable();
        }

        var visitor = new ServiceValidationVisitor(probe);
        var check = new ServiceCheck(visitor);
        foreach (var list in steps.Lists)
        {
            list(check);
        }

        var missing = visitor.GetMissingServices();
        if (!missing.IsEmpty)
        {
            throw ThrowHelper.MissingStartupServices(missing);
        }

        return Task.CompletedTask;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
