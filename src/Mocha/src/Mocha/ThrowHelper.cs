using System.Globalization;
using System.Text.Json;
using Mocha.Events;
using Mocha.Properties;
using Mocha.Sagas;
using Mocha.Scheduling;

namespace Mocha;

internal static class ThrowHelper
{
    public static Exception HeaderDictionaryKeyMustBeString(string headerKey, object? dictionaryKey)
    {
        var keyType = dictionaryKey?.GetType().FullName ?? "null";

        return new JsonException(
            $"The header '{headerKey}' holds a dictionary keyed by '{keyType}' that cannot be "
                + "written as JSON. Use string keys.");
    }

    public static Exception HeaderValueNotSupported(
        string headerKey,
        object value,
        NotSupportedException innerException)
        => new JsonException(
            $"The header '{headerKey}' holds a value of type '{value.GetType().FullName}' that cannot be "
                + "written as JSON. Set the header to a supported value type, or register JSON type "
                + "metadata for it.",
            innerException);

    public static Exception RequestReplyNotSupported(string transportName)
        => new InvalidOperationException(
            string.Format(
                CultureInfo.CurrentCulture,
                MochaResources.ThrowHelper_RequestReplyNotSupported,
                transportName));

    public static Exception BeforeAndAfterConflict()
        => new ArgumentException(
            "Only one of 'before' or 'after' can be specified at the same time.");

    public static Exception MiddlewareKeyNotFound(string key)
        => new InvalidOperationException($"Middleware with key '{key}' not found");

    public static Exception MessageTypeNotRegistered(Type messageType)
        => new InvalidOperationException(
            $"Message type '{messageType.FullName}' was not registered at startup. "
            + "Register it via the source generator or AddMessage<T>(). "
            + "Set IsAotCompatible = false to allow runtime type registration.");

    public static Exception DuplicateMessageIdentity(string identity, Type messageType, Type existingMessageType)
        => new InvalidOperationException(
            $"The message type '{messageType.FullName}' has the identity '{identity}', which is already "
            + $"used by the message type '{existingMessageType.FullName}'. Each message type must have a "
            + "unique identity.");

    public static Exception RouteEndpointNotConnected(InboundRoute route)
    {
        var consumerName = route.Consumer?.Identity.FullName ?? route.Consumer?.Name;
        var consumer = consumerName is null ? "(unknown consumer)" : $"'{consumerName}'";
        var message = QuoteMessageType(route.MessageType);

        return new InvalidOperationException(
            $"Inbound route for consumer {consumer}, message {message}, and kind '{route.Kind}' "
            + "is not connected to a receive endpoint.");
    }

    public static Exception RouteEndpointNotConnected(OutboundRoute route)
    {
        var message = QuoteMessageType(route.MessageType);
        var destination = route.Destination is { } address ? $"'{address}'" : "(no destination)";

        return new InvalidOperationException(
            $"Outbound route for message {message}, kind '{route.Kind}', "
            + $"and destination {destination} "
            + "is not connected to a dispatch endpoint.");
    }

    public static Exception RouteMustNotBeInitialized()
        => new InvalidOperationException("Route must not be initialized");

    public static Exception RouteMustBeInitialized()
        => new InvalidOperationException("Route must be initialized");

    public static Exception RouteMustNotBeCompleted()
        => new InvalidOperationException("Route must not be completed");

    public static Exception RouteRequiresMessageType()
        => new InvalidOperationException("Route requires a message type");

    public static Exception RouteRequiresConsumer()
        => new InvalidOperationException("Route requires a consumer");

    public static Exception RouteNotInitialized()
        => new InvalidOperationException("Route is not initialized");

    public static Exception NoHandlerForMessageType(Type messageType, string? endpointName)
        => new InvalidOperationException(
            $"No handler or consumer handles message type '{messageType.FullName}' "
            + $"declared on receive endpoint '{endpointName}'.");

    public static Exception TransportConfigurationMissing()
        => new InvalidOperationException("Could not create configuration for transport");

    public static Exception TransportNameRequired()
        => new InvalidOperationException("Transport name is required");

    public static Exception TransportSchemaRequired()
        => new InvalidOperationException("Transport schema is required");

    public static Exception TransportRoutingStrategyRequired()
        => new InvalidOperationException("Transport routing strategy is required");

    public static Exception TransportAlreadyStarted()
        => new InvalidOperationException("Transport is already started");

    public static Exception TransportNotStarted()
        => new InvalidOperationException("Transport is not started");

    public static Exception RuntimeStopped()
        => new InvalidOperationException("Messaging runtime is stopped and cannot be started again");

    public static Exception EndpointConfigurationFailed()
        => new InvalidOperationException("Failed to create endpoint configuration");

    public static Exception ReplyConsumerNotFound()
        => new InvalidOperationException("Reply consumer not found");

    public static Exception FeaturesNotInitialized()
        => new InvalidOperationException("Features are not initialized");

    public static Exception ConsumerNameRequired()
        => new InvalidOperationException("Consumer name is null");

    public static Exception HandlerConfigurationMissing()
        => new InvalidOperationException("Handler configuration is null");

    public static Exception HandlerAlreadyInitialized()
        => new InvalidOperationException("Handler already initialized");

    public static Exception InvalidHandlerContext()
        => new InvalidOperationException("Context is not a handler context");

    public static Exception EndpointNameRequired()
        => new InvalidOperationException("Name is required");

    public static Exception EndpointAlreadyInitialized()
        => new InvalidOperationException("Endpoint already initialized");

    public static Exception NoTransportForAddress(string address)
        => new InvalidOperationException($"No transport can handle address: '{address}'");

    public static Exception NoTransportForMessageType(MessageType messageType)
        => new InvalidOperationException(
            $"No transport can handle message type '{messageType.RuntimeType.FullName}'.");

    public static Exception MultipleDefaultTransports(IEnumerable<string> transportNames)
        => new InvalidOperationException(
            $"Multiple transports are flagged as default: {string.Join(", ", transportNames.Select(t => $"'{t}'"))}. "
            + "Only one transport can be the default. Use IsDefaultTransport() to designate the default.");

    public static Exception EndpointMustBeRegistered()
        => new InvalidOperationException("Endpoint must be registered before adding addresses");

    public static Exception TransportNotFoundForAddress(string address)
        => new InvalidOperationException($"Transport not found for address '{address}'");

    public static Exception ReplyDispatchEndpointNotFound(string address)
        => new InvalidOperationException(
            $"Reply dispatch endpoint not found for address '{address}'");

    public static Exception NoReplyEndpointFound(string endpoint)
        => new InvalidOperationException($"No reply endpoint was found for '{endpoint}'");

    public static Exception UnexpectedResponseType()
        => new InvalidOperationException("Unexpected response type.");

    public static Exception ResponseIsNull()
        => new InvalidOperationException("Response is null.");

    public static Exception ResponseBodyNotSet()
        => new InvalidOperationException("Response body is not set. Could not be parsed.");

    public static Exception PromiseNotFound()
        => new InvalidOperationException("Promise with correlation ID not found.");

    public static Exception ResponseTimedOut(string correlationId, TimeSpan timeout)
        => new ResponseTimeoutException(correlationId, timeout);

    public static Exception EnvelopeRequired()
        => new InvalidOperationException("Envelope is required for deserialization");

    public static Exception MessageTypeRequired()
        => new InvalidOperationException("Message type is required for deserialization");

    public static Exception ContentTypeRequired()
        => new InvalidOperationException("Content type is required for deserialization");

    public static Exception SerializerNotFound(string messageType, string contentType)
        => new InvalidOperationException(
            $"No serializer was found for message type '{messageType}' "
            + $"and content type '{contentType}'");

    public static Exception CouldNotDeserializeMessage()
        => new InvalidOperationException("Could not deserialize message");

    public static Exception DispatchMessageRequired()
        => new InvalidOperationException(
            "To send a message either the body must be set or the message must be set");

    public static Exception DispatchMessageTypeRequired()
        => new InvalidOperationException(
            "To send a message a message type must be set. Otherwise there is no way to serialize the message");

    public static Exception DispatchContentTypeRequired()
        => new InvalidOperationException(
            "To send a message a content type must be set. Otherwise there is no way to serialize the message");

    public static Exception DispatchSerializerNotFound(string contentType, string messageType)
        => new InvalidOperationException(
            $"No serializer found for content type '{contentType}' "
            + $"and message type '{messageType}'");

    public static Exception EnvelopeNotSet()
        => new InvalidOperationException("Envelope is not set");

    public static Exception ScheduledDispatchUnsupported(Type transportType)
        => new NotSupportedException(
            "Scheduled dispatch is not supported for transport "
            + $"'{transportType.FullName}'. Register a transport-specific scheduled "
            + "message store or configure a fallback scheduler.");

    public static Exception ScheduledStoreTokenPrefixEmpty()
        => new InvalidOperationException(
            "Scheduled message store registrations must define a non-empty token prefix.");

    public static Exception ScheduledStoreTypeInvalid(Type storeType)
        => new InvalidOperationException(
            $"Scheduled message store type '{storeType.FullName}' must implement "
            + $"'{typeof(IScheduledMessageStore).FullName}'.");

    public static Exception ScheduledStoreFallbackMustNotSpecifyTransport()
        => new InvalidOperationException(
            "Fallback scheduled message store registrations must not specify a transport type.");

    public static Exception ScheduledStoreTransportRequired()
        => new InvalidOperationException(
            "Transport-specific scheduled message store registrations must specify a transport type.");

    public static Exception ScheduledStoreTokenPrefixesOverlap(string left, string right)
        => new InvalidOperationException(
            $"Scheduled message store token prefixes '{left}' and '{right}' overlap.");

    public static Exception ScheduledStoreDuplicateTransport(Type transportType)
        => new InvalidOperationException(
            $"Duplicate scheduled message store registration for transport '{transportType.FullName}'.");

    public static Exception ScheduledStoreMultipleFallbacks()
        => new InvalidOperationException(
            "Only one fallback scheduled message store registration is allowed.");

    public static Exception ScheduledStoreAmbiguousMatch(Type transportType)
        => new InvalidOperationException(
            "Multiple scheduled message store registrations match transport "
            + $"'{transportType.FullName}'.");

    public static Exception TopologyRequired()
        => new InvalidOperationException("Topology is required");

    public static Exception MessagingRuntimeNotInitialized()
        => new InvalidOperationException(
            "Messaging runtime is not initialized, you can only access the runtime after it has been built.");

    public static Exception FailedToCreateConsumer(Type consumerType)
        => new InvalidOperationException($"Failed to create consumer for type '{consumerType}'");

    public static Exception InvalidHandlerType()
        => new InvalidOperationException(
            "Handler type must be either an event handler, a request handler, or both.");

    public static Exception NoRootServicesFound()
        => new InvalidOperationException("No root services found");

    public static Exception SagaNotInitialized()
        => new InvalidOperationException("Saga is not initialized.");

    public static Exception SagaInstanceNotFound(Saga saga, Type eventType, Guid correlationId)
        => new SagaInstanceNotFoundException(
            saga,
            correlationId,
            $"No instance of saga '{saga.Name}' exists for correlation ID '{correlationId}', "
            + $"so the event '{eventType.Name}' cannot be applied.");

    public static Exception SagaEventIsRequest(Type eventType)
        => new InvalidOperationException(
            $"Event type '{eventType}' is a request and should be handled with 'OnRequest' method.");

    public static Exception FeatureIsReadOnly()
        => new InvalidOperationException("The feature is read-only.");

    public static Exception HostDescriptionMissing()
        => new InvalidOperationException("Host description is missing.");

    public static Exception ReceivesClaimedType(string messageTypeName, string claimingEndpoint, string conflictingEndpoint)
        => new InvalidOperationException(
            $"Message type '{messageTypeName}' is already claimed by receive endpoint '{claimingEndpoint}' "
            + $"and cannot be claimed by endpoint '{conflictingEndpoint}'. Each message type can be claimed by at most one endpoint.");

    public static Exception ConsumerExceptionPolicyConflict(string consumerName, string endpoint, string conflictingEndpoint)
        => new InvalidOperationException(
            $"Consumer '{consumerName}' is bound to receive endpoints '{endpoint}' and '{conflictingEndpoint}', "
            + "which resolve to different exception policies. A consumer must resolve to one exception policy.");

    public static Exception LogScopeIndexOutOfRange(int index)
        => new ArgumentOutOfRangeException(
            nameof(index),
            index,
            "The index is outside the range of values in the log scope.");

    public static UnreadableMessageException UnreadableMessage(Exception innerException)
        => new(MochaResources.ThrowHelper_UnreadableMessage, innerException);

    public static Exception HandlerNotBoundToStream(string consumerName)
        => new InvalidOperationException(
            Format(MochaResources.ThrowHelper_HandlerNotBoundToStream, consumerName));

    public static Exception StreamConfiguredTwice(string stream, string group)
        => new InvalidOperationException(
            Format(MochaResources.ThrowHelper_StreamConfiguredTwice, stream, group));

    public static Exception StreamStartPositionRequired(string stream, string group)
        => new InvalidOperationException(
            Format(MochaResources.ThrowHelper_StreamStartPositionRequired, stream, group));

    public static Exception StreamHandlerRequired(string stream, string group)
        => new InvalidOperationException(
            Format(MochaResources.ThrowHelper_StreamHandlerRequired, stream, group));

    public static Exception SagaNotSupportedOnStream(string consumerName)
        => new InvalidOperationException(
            Format(MochaResources.ThrowHelper_SagaNotSupportedOnStream, consumerName));

    public static Exception RecordRunsAgain()
        => new OperationCanceledException(MochaResources.ThrowHelper_RecordRunsAgain);

    public static Exception RequestHandlerNeedsQueues(string consumerName)
        => new InvalidOperationException(
            Format(MochaResources.ThrowHelper_RequestHandlerNeedsQueues, consumerName));

    public static Exception RequestHandlerNotSupportedOnStream(
        string consumerName,
        string stream,
        string group)
        => new InvalidOperationException(
            Format(
                MochaResources.ThrowHelper_RequestHandlerNotSupportedOnStream,
                consumerName,
                stream,
                group));

    public static Exception StreamConcurrentBatchesNotSupported(
        string consumerName,
        string stream,
        string group)
        => new InvalidOperationException(
            Format(
                MochaResources.ThrowHelper_StreamConcurrentBatchesNotSupported,
                consumerName,
                stream,
                group));

    public static Exception StreamHandlersOverlap(
        string consumerName,
        string otherConsumerName,
        Type messageType,
        string stream,
        string group)
        => new InvalidOperationException(
            Format(
                MochaResources.ThrowHelper_StreamHandlersOverlap,
                consumerName,
                otherConsumerName,
                messageType.FullName,
                stream,
                group));

    public static Exception StreamDefaultMessageTypeIsTombstone(string stream, string group)
        => new InvalidOperationException(
            Format(MochaResources.ThrowHelper_StreamDefaultMessageTypeIsTombstone, stream, group));

    public static Exception StreamDefaultMessageTypeNotHandled(
        Type messageType,
        string stream,
        string group)
        => new InvalidOperationException(
            Format(
                MochaResources.ThrowHelper_StreamDefaultMessageTypeNotHandled,
                messageType.FullName,
                stream,
                group));

    public static Exception TombstoneHandlerNeedsStream(string consumerName)
        => new InvalidOperationException(
            Format(MochaResources.ThrowHelper_TombstoneHandlerNeedsStream, consumerName));

    public static Exception TombstoneKeyRequired()
        => new ArgumentNullException("Key", MochaResources.ThrowHelper_TombstoneKeyRequired);

    public static Exception TombstoneSerializerRequired(string consumerName, Type messageType)
        => new InvalidOperationException(
            Format(
                MochaResources.ThrowHelper_TombstoneSerializerRequired,
                consumerName,
                messageType.FullName,
                messageType.Name));

    public static Exception TombstonesNotSupported(string transportName, Type messageType)
        => new NotSupportedException(
            Format(
                MochaResources.ThrowHelper_TombstonesNotSupported,
                transportName,
                messageType.FullName));

    private static string Format(string format, params ReadOnlySpan<object?> arguments)
        => string.Format(CultureInfo.CurrentCulture, format, arguments);

    private static string QuoteMessageType(MessageType? messageType)
        => (messageType?.RuntimeType.FullName ?? messageType?.Identity) is { } name
            ? $"'{name}'"
            : "(no message type)";
}
