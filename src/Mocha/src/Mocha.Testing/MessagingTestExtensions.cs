using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;

namespace Mocha.Testing;

/// <summary>
/// Helpers for exercising a configured message bus without running an application host.
/// </summary>
public static class MessagingTestExtensions
{
    /// <summary>
    /// Starts the registered Mocha hosted services in registration order. Disposing the result
    /// stops them in reverse order. Use a fresh service provider for each run.
    /// </summary>
    public static ValueTask<IAsyncDisposable> StartMessageBusAsync(
        this IServiceProvider services,
        CancellationToken cancellationToken = default)
        => services.StartMessageBusAsync(MessagingWorkers.All, cancellationToken);

    /// <summary>
    /// Starts only the selected messaging workers. The returned handle owns their shutdown.
    /// </summary>
    public static async ValueTask<IAsyncDisposable> StartMessageBusAsync(
        this IServiceProvider services,
        MessagingWorkers workers,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        cancellationToken.ThrowIfCancellationRequested();

        if ((workers & MessagingWorkers.Runtime) != 0
            && services.GetService<IMessagingRuntime>() is MessagingRuntime { IsStarted: true })
        {
            throw ThrowHelper.WorkerAlreadyStarted();
        }

        var running = new RunningServices();

        try
        {
            foreach (var worker in services.GetMessagingHostedServices(workers))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await running.StartAsync(worker, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception startupError)
        {
            try
            {
                await running.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception cleanupError)
            {
                throw ThrowHelper.StartupFailed(startupError, cleanupError);
            }

            throw;
        }

        if (running.Started.Count == 0 && workers != MessagingWorkers.None)
        {
            throw ThrowHelper.NoHostedServices();
        }

        return running;
    }

    /// <summary>
    /// Reads a captured envelope using the message type and serializer registered on the runtime.
    /// </summary>
    public static object DeserializeMessage(this IMessagingRuntime runtime, MessageEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(envelope);

        var messageType = runtime.GetMessageType(envelope.MessageType);
        if (messageType is null && envelope.EnclosedMessageTypes is { } identities)
        {
            foreach (var identity in identities)
            {
                if (runtime.GetMessageType(identity) is { } enclosed)
                {
                    messageType = enclosed;
                    break;
                }
            }
        }

        if (messageType is null)
        {
            throw ThrowHelper.UnknownMessageType(envelope.MessageType);
        }

        var contentType = MessageContentType.Parse(envelope.ContentType);
        var serializer = contentType is null ? null : messageType.GetSerializer(contentType);
        return serializer?.Deserialize(envelope.Body)
            ?? throw ThrowHelper.CannotDeserializeMessage(messageType.Identity, envelope.ContentType);
    }

    private sealed class RunningServices : IAsyncDisposable
    {
        private static readonly ConditionalWeakTable<IMessagingHostedService, RunningServices> s_owners = [];

        public Stack<IMessagingHostedService> Started { get; } = [];

        public async Task StartAsync(IMessagingHostedService worker, CancellationToken cancellationToken)
        {
            if (!s_owners.TryAdd(worker, this))
            {
                throw ThrowHelper.WorkerAlreadyStarted();
            }

            try
            {
                await worker.StartAsync(cancellationToken).ConfigureAwait(false);
                Started.Push(worker);
            }
            catch
            {
                s_owners.Remove(worker);
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            List<Exception>? errors = null;

            while (Started.TryPop(out var service))
            {
                try
                {
                    await service.StopAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    (errors ??= []).Add(error);
                }
                finally
                {
                    s_owners.Remove(service);
                }
            }

            if (errors is not null)
            {
                throw ThrowHelper.StopFailed(errors);
            }
        }
    }
}
