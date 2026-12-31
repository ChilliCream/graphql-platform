using Microsoft.Extensions.Logging;

namespace Mocha.Testing;

/// <summary>
/// Holds the workers that the harness started and stops them in reverse order.
/// </summary>
internal sealed partial class HarnessBusLifetime(ILogger<HarnessBusLifetime> logger)
    : IAsyncDisposable
{
    private readonly Stack<IMessagingHostedService> _started = [];

    public async Task StartAsync(
        IReadOnlyList<IMessagingHostedService> workers,
        CancellationToken cancellationToken)
    {
        try
        {
            foreach (var worker in workers)
            {
                await worker.StartAsync(cancellationToken).ConfigureAwait(false);
                _started.Push(worker);
            }
        }
        catch
        {
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        while (_started.TryPop(out var worker))
        {
            try
            {
                await worker.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogStopFailed(logger, ex, worker.GetType().Name);
            }
        }
    }

    [LoggerMessage(LogLevel.Error, "The messaging worker {Worker} failed to stop.")]
    private static partial void LogStopFailed(ILogger logger, Exception exception, string worker);
}
