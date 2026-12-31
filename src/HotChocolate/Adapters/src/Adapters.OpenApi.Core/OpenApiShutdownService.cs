using Microsoft.Extensions.Hosting;

namespace HotChocolate.Adapters.OpenApi;

internal sealed class OpenApiShutdownService(OpenApiManager manager) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken)
        => manager.StopAsync(cancellationToken);
}
