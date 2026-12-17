using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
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
    public static async ValueTask<IAsyncDisposable> StartMessageBusAsync(
        this IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        cancellationToken.ThrowIfCancellationRequested();

        var workers = services.GetServices<IHostedService>().OfType<IMessagingHostedService>();
        var running = new RunningServices();

        try
        {
            foreach (var worker in workers)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await worker.StartAsync(cancellationToken).ConfigureAwait(false);
                running.Started.Push(worker);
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

        if (running.Started.Count == 0)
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

        var messageType = runtime.GetMessageType(envelope.MessageType)
            ?? throw ThrowHelper.UnknownMessageType(envelope.MessageType);
        var contentType = MessageContentType.Parse(envelope.ContentType);
        var serializer = contentType is null ? null : messageType.GetSerializer(contentType);
        return serializer?.Deserialize(envelope.Body)
            ?? throw ThrowHelper.CannotDeserializeMessage(messageType.Identity, envelope.ContentType);
    }

    private sealed class RunningServices : IAsyncDisposable
    {
        public Stack<IMessagingHostedService> Started { get; } = [];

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
            }

            if (errors is not null)
            {
                throw ThrowHelper.StopFailed(errors);
            }
        }
    }
}
