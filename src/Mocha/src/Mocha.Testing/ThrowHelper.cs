namespace Mocha.Testing;

internal static class ThrowHelper
{
    public static InvalidOperationException MissingResponse(Type request, Type response)
        => new($"No response configured for {request.Name}. "
            + $"Call Respond<{request.Name}, {response.Name}> before making the request.");

    public static InvalidOperationException MissingAcknowledgement(Type request)
        => new($"No acknowledgement configured for {request.Name}. "
            + $"Call Acknowledge<{request.Name}> before making the request.");

    public static InvalidOperationException NoHostedServices()
        => new("No Mocha hosted services were registered. Call AddMessageBus before starting the bus.");

    public static AggregateException StartupFailed(Exception startup, Exception cleanup)
        => new("Starting the message bus and rolling back startup both failed.", startup, cleanup);

    public static AggregateException StopFailed(List<Exception> errors)
        => new("Stopping one or more messaging services failed.", errors);

    public static InvalidOperationException UnknownMessageType(string? identity)
        => new($"The message type '{identity}' is not registered on this runtime.");

    public static InvalidOperationException CannotDeserializeMessage(string identity, string? contentType)
        => new($"Could not read '{identity}' using content type '{contentType}'.");
}
