namespace Mocha.Testing;

internal static partial class ThrowHelper
{
    public static InvalidOperationException AmbiguousResponder(Type type)
        => new($"A handler for {type.Name} is already registered. Configure the test responder on an isolated bus.");

    public static InvalidOperationException DuplicatePeer(string name)
        => new($"A consumer named '{name}' is already registered. Supply a unique test peer name.");

    public static InvalidOperationException NullResponse(Type type)
        => new($"The configured responder returned null for {type.Name}.");

    public static TimeoutException ProbeTimedOut(Type type, TimeSpan timeout, int count)
        => new($"No matching {type.Name} within {timeout:c}. Checked {count} message(s).");

    public static InvalidOperationException MissingResponse(
        Type request,
        Type response,
        Type? assignable)
        => new($"No response configured for {request.Name}. "
            + $"Call Respond<{request.Name}, {response.Name}> before making the request."
            + (assignable is null
                ? string.Empty
                : $" A responder for {assignable.Name} exists, "
                    + "but responders match the exact request type."));

    public static InvalidOperationException MissingAcknowledgement(Type request)
        => new($"No acknowledgement configured for {request.Name}. "
            + $"Call Acknowledge<{request.Name}> before making the request.");

    public static InvalidOperationException WorkerAlreadyStarted()
        => new("A selected Mocha service is already running. Use its existing lifetime owner.");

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

    public static InvalidOperationException NoState()
        => new("Expected a saga state. Deliver a message or seed a state first.");

    public static InvalidOperationException WrongState(string expected, string? actual)
        => new($"Expected saga state '{expected}', found '{actual ?? "<none>"}'.");

    public static InvalidOperationException SagaAlreadyStarted()
        => new("A state can only be seeded before the first step.");

    public static InvalidOperationException SagaCompleted()
        => new("The saga has completed. Use a new tester for another instance.");

    public static InvalidOperationException SagaNotCompleted(string? state)
        => new($"Expected a completed saga, found state '{state ?? "<none>"}'.");

    public static InvalidOperationException ExpectedSend()
        => new("Call ExpectSendMessage before checking send options.");

    public static InvalidOperationException NoSagaRoute(string saga, Type message)
        => new($"Saga '{saga}' has no route for {message.Name}.");

    public static InvalidOperationException UnexpectedMessages(
        MessageOperation kind,
        Type message,
        int count)
        => new($"Expected one {kind} of {message.Name} in the last saga step, found {count}.");
}
