using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Mocha;

/// <summary>
/// Selects which messaging services to run when controlling their lifetime explicitly.
/// </summary>
[Flags]
public enum MessagingWorkers
{
    /// <summary>No workers.</summary>
    None = 0,

    /// <summary>The bus runtime and its transports.</summary>
    Runtime = 1,

    /// <summary>Scheduled delivery workers.</summary>
    Scheduler = 2,

    /// <summary>Inbox cleanup workers.</summary>
    Inbox = 4,

    /// <summary>Outbox forwarding workers.</summary>
    Outbox = 8,

    /// <summary>All messaging services.</summary>
    All = Runtime | Scheduler | Inbox | Outbox
}

/// <summary>
/// Registers messaging workers for both the generic host and explicit lifecycle management.
/// </summary>
public static class MessagingWorkerServiceCollectionExtensions
{
    /// <summary>
    /// Resolves only the selected messaging workers, in registration order.
    /// </summary>
    public static IEnumerable<IMessagingHostedService> GetMessagingHostedServices(
        this IServiceProvider services,
        MessagingWorkers workers)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.GetServices<MessagingWorkerRegistration>()
            .Where(registration => (registration.Kind & workers) != 0)
            .Select(registration => registration.Resolve(services));
    }

    /// <summary>
    /// Exposes an existing singleton messaging worker as a hosted service.
    /// A worker registered under a key must supply that key.
    /// </summary>
    public static IServiceCollection AddMessagingHostedService<T>(
        this IServiceCollection services,
        MessagingWorkers kind,
        object? serviceKey = null)
        where T : class, IMessagingHostedService
    {
        ArgumentNullException.ThrowIfNull(services);

        if (services.Any(d => d.ServiceType == typeof(MessagingWorkerRegistration)
            && d.ImplementationInstance is MessagingWorkerRegistration worker
            && worker.Type == typeof(T)
            && Equals(worker.Key, serviceKey)))
        {
            return services;
        }

        T Resolve(IServiceProvider provider)
            => serviceKey is null
                ? provider.GetRequiredService<T>()
                : provider.GetRequiredKeyedService<T>(serviceKey);

        services.AddSingleton(new MessagingWorkerRegistration(typeof(T), serviceKey, kind, Resolve));
        services.AddSingleton<IHostedService>(provider =>
        {
            var worker = Resolve(provider);
            // Only the concrete registration owns disposal of the singleton.
            return worker is IDisposable or IAsyncDisposable
                ? new HostedWorker(worker)
                : worker;
        });
        return services;
    }

    private sealed class HostedWorker(IMessagingHostedService worker) : IMessagingHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
            => worker.StartAsync(cancellationToken);

        public Task StopAsync(CancellationToken cancellationToken)
            => worker.StopAsync(cancellationToken);
    }
}

internal sealed record MessagingWorkerRegistration(
    Type Type,
    object? Key,
    MessagingWorkers Kind,
    Func<IServiceProvider, IMessagingHostedService> Resolve);
