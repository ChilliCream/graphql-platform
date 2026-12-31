namespace Mocha.Testing;

/// <summary>
/// The consumers that the harness added to the bus, one for each message type.
/// </summary>
internal sealed class PlayedConsumers
{
    // One call at a time, so that a message type gets one consumer only.
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly Dictionary<Type, RuntimeConsumer> _added = [];

    /// <summary>
    /// Refuses a message type that the harness cannot handle in place of another service, among
    /// others one that the host handles itself.
    /// </summary>
    public static void ThrowIfCannotPlay(IMessagingRuntime runtime, Type messageType)
    {
        var name = MessageTypeName.Format(messageType);

        if (runtime is MessagingRuntime { IsStarted: false })
        {
            throw ThrowHelper.PlayedOnStoppedBus(name);
        }

        var type = runtime.GetMessageType(messageType);
        var send = runtime.GetSendEndpoint(type);

        if (!send.Transport.CanAddReceiveEndpoints)
        {
            throw ThrowHelper.PlayNotSupported(name, send.Transport.Name);
        }

        var handlers = HandlersOf(
            runtime.Router
                .GetInboundByMessageType(type)
                .Where(r => r.Kind is InboundRouteKind.Send or InboundRouteKind.Request));

        if (handlers.Length > 0)
        {
            throw ThrowHelper.PlayedTypeHandled(name, handlers);
        }

        // A receive endpoint of the host that reads the queue of the type gets the sent messages.
        var reader = send.Transport.ReceiveEndpoints.FirstOrDefault(
            e => e.Source.Address == send.Destination.Address
                && e.Features.Get<PlayedEndpointFeature>() is null);

        if (reader is not null)
        {
            throw ThrowHelper.PlayedQueueRead(
                name,
                reader.Name,
                HandlersOf(runtime.Router.GetInboundByEndpoint(reader)));
        }
    }

    /// <summary>
    /// Adds a consumer for the message type, or changes the answer of the one that exists.
    /// </summary>
    public async Task PlayAsync(
        IMessagingRuntime runtime,
        Type messageType,
        Func<IConsumeContext, ValueTask> answer)
    {
        await _lock.WaitAsync().ConfigureAwait(false);

        try
        {
            if (_added.TryGetValue(messageType, out var existing))
            {
                ((PlayedConsumer)existing.Consumer).Answer = answer;
                return;
            }

            _added[messageType] = await runtime
                .AddConsumerAsync(
                    new PlayedConsumer(messageType, answer),
                    PlayedConsumer.Configure,
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Removes every added consumer from the bus, with its receive endpoint.
    /// </summary>
    public async Task RemoveAllAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);

        try
        {
            foreach (var added in _added.Values)
            {
                await added.DisposeAsync().ConfigureAwait(false);
            }

            _added.Clear();
        }
        finally
        {
            _lock.Release();
        }
    }

    // The names of the consumers of the application that the routes lead to.
    private static string HandlersOf(IEnumerable<InboundRoute> routes)
        => string.Join(
            ", ",
            routes
                .Where(r => r.Consumer is not null and not PlayedConsumer)
                .Select(r => r.Consumer!.Name)
                .Distinct()
                .Order(StringComparer.Ordinal));
}
