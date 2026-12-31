using Microsoft.Extensions.Primitives;

namespace Mocha;

/// <summary>
/// Represents the fully initialized messaging runtime, providing access to endpoints, message types, transports, and configuration options.
/// </summary>
public interface IMessagingRuntime : IMessagingRuntimeContext
{
    /// <summary>
    /// Gets the read-only messaging options that were used to configure this runtime.
    /// </summary>
    IReadOnlyMessagingOptions Options { get; }

    /// <summary>
    /// Gets the current message bus topology snapshot.
    /// </summary>
    MessageBusDescription Description { get; }

    /// <summary>
    /// Gets a change token that fires when the message bus topology snapshot may have changed.
    /// </summary>
    IChangeToken GetChangeToken();

    /// <summary>
    /// Gets the dispatch endpoint configured for sending (point-to-point) the specified message type.
    /// </summary>
    /// <param name="messageType">The message type to look up.</param>
    /// <returns>The dispatch endpoint for sending this message type.</returns>
    DispatchEndpoint GetSendEndpoint(MessageType messageType);

    /// <summary>
    /// Gets the dispatch endpoint configured for publishing (fan-out) the specified message type.
    /// </summary>
    /// <param name="messageType">The message type to look up.</param>
    /// <returns>The dispatch endpoint for publishing this message type.</returns>
    DispatchEndpoint GetPublishEndpoint(MessageType messageType);

    /// <summary>
    /// Gets the dispatch endpoint for the specified destination address.
    /// </summary>
    /// <param name="address">The destination URI.</param>
    /// <returns>The dispatch endpoint for the given address.</returns>
    DispatchEndpoint GetDispatchEndpoint(Uri address);

    /// <summary>
    /// Gets the registered message type metadata for the specified CLR type.
    /// </summary>
    /// <param name="type">The CLR type of the message.</param>
    /// <returns>The message type metadata.</returns>
    MessageType GetMessageType(Type type);

    /// <summary>
    /// Gets the registered message type metadata for the specified identity string, or <c>null</c> if not found.
    /// </summary>
    /// <param name="identity">The message type identity string (URN).</param>
    /// <returns>The message type metadata, or <c>null</c> if no message type matches the identity.</returns>
    MessageType? GetMessageType(string? identity);

    /// <summary>
    /// Gets the transport associated with the specified address, or <c>null</c> if no transport handles that scheme.
    /// </summary>
    /// <param name="address">The address URI whose scheme identifies the transport.</param>
    /// <returns>The messaging transport, or <c>null</c> if no matching transport is found.</returns>
    MessagingTransport? GetTransport(Uri address);

    /// <summary>
    /// Adds a receive endpoint for the consumer to the running bus and starts it. Disposing the
    /// result removes it.
    /// </summary>
    /// <param name="consumer">
    /// A consumer that was not added before. All its routes are of one kind.
    /// </param>
    /// <param name="configure">
    /// Changes the configuration of the endpoint before it is added, or <c>null</c>.
    /// </param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The added consumer. It is not listed in the consumers of the runtime.</returns>
    /// <exception cref="InvalidOperationException">
    /// The bus is not running, the routes of the consumer do not fit on one endpoint of one kind,
    /// or the transport already has a receive endpoint of the same name or of the same queue.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The transport cannot add a receive endpoint to a running bus.
    /// </exception>
    ValueTask<RuntimeConsumer> AddConsumerAsync(
        Consumer consumer,
        Action<ReceiveEndpointConfiguration>? configure,
        CancellationToken cancellationToken);

    /// <summary>
    /// Cancels the running handlers, waits until they have ended, and removes the messages of every
    /// <see cref="IPendingMessageStore"/> and of the started transports, while the bus keeps
    /// running. The messages are lost, also those in queues that this host only sends to.
    /// </summary>
    /// <param name="cancellationToken">
    /// A token to stop waiting, for example for a handler that ignores its token. What was not yet
    /// removed stays.
    /// </param>
    /// <exception cref="NotSupportedException">
    /// A started transport cannot empty its queues.
    /// </exception>
    ValueTask ClearMessagesAsync(CancellationToken cancellationToken);
}
