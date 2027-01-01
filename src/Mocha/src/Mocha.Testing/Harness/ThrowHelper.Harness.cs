namespace Mocha.Testing;

internal static partial class ThrowHelper
{
    public static ArgumentException NoHarnesses(string parameter)
        => new("harness.WaitUntilIdleAsync needs at least one harness.", parameter);

    public static InvalidOperationException MessageBusAlreadyRunning()
        => new(
            "The message bus of this host is already running. Call harness.StartAsync once, "
            + "and only for a bare service container. A real host starts the bus itself.");

    public static MessageBusTestHarnessException QueueDeliveriesNotReported(
        string call,
        string transport)
        => new(
            $"{call} is not supported on {transport}: "
            + "the transport does not report its queue deliveries.\n"
            + "Run this test on a transport that does (in-memory, PostgreSQL).");

    public static MessageBusTestHarnessException ResetNotSupported(string transport)
        => new(
            $"harness.ResetAsync is not supported on {transport}: "
            + "the transport cannot empty its queues.\n"
            + "Run this test on a transport that does (in-memory, PostgreSQL).");

    public static MessageBusTestHarnessException TestClockRequired(string call)
        => new(
            $"{call}() needs a test clock, but this host uses the system clock.\n"
            + "Register one: services.AddSingleton<TimeProvider>(new FakeTimeProvider());");

    public static MessageBusTestHarnessException NothingParked(
        string call,
        string kind,
        string messageType,
        string parked)
        => new($"{call}() found no parked {kind} of {messageType}.\n{parked}");

    public static MessageBusTestHarnessException RedeliveryNotRecorded(string messageType)
        => new(
            $"harness.RedeliverAsync needs an entry from harness.Consumed<{messageType}>() "
            + "of this host.");

    public static MessageBusTestHarnessException RedeliveryNotSupported(string transport)
        => new(
            $"harness.RedeliverAsync is not supported on {transport}: "
            + "the transport cannot deliver a message to one handler again.\n"
            + "Run this test on a transport that does (in-memory, PostgreSQL).");

    public static MessageBusTestHarnessException RedeliveryFailed(
        string messageType,
        string handler,
        Exception exception)
        => new(
            $"harness.RedeliverAsync of {messageType} to {handler} failed. "
            + "The inner exception says why.",
            exception);

    public static MessageBusTestHarnessException ResetCancelled(string busy)
    {
        const string message =
            "harness.ResetAsync was cancelled while work was still running. "
            + "This host cannot be used any more.\nBuild a new host.";

        // Nothing is listed when only the removal of the stored messages was left.
        return new(busy.Length == 0 ? message : $"{message}\n\n{busy}");
    }

    public static MessageBusTestHarnessException Unusable(string call)
        => new(
            $"{call} cannot be used: an earlier harness.ResetAsync did not finish.\n"
            + "Build a new host.");

    public static MessageBusTestHarnessException NothingAnswers(
        string request,
        string? sender,
        IReadOnlyList<string> hosts)
    {
        var by = sender is null ? "outside a handler" : $"by {sender}";
        var quoted = hosts.Select(h => $"'{h}'").ToArray();
        var names = quoted.Length == 1
            ? quoted[0]
            : $"{string.Join(", ", quoted[..^1])} or {quoted[^1]}";

        return new(
            $"{request} was sent {by}, but nothing answers it:\n"
            + $"no handler in {names}, and no harness.On<{request}>() in this test.");
    }

    public static MessageBusTestHarnessException AcknowledgedRequestWithResponse(
        string request,
        string response)
        => new(
            $"harness.On<{request}>().Acknowledge() cannot answer {request}, "
            + $"which declares the response type {response}.\n"
            + $"Answer it with harness.On<{request}>().Reply(...).");

    public static MessageBusTestHarnessException PlayedOnStoppedBus(string messageType)
        => new(
            $"harness.On<{messageType}>() needs a running message bus.\n"
            + "Start the host before it, or await harness.StartAsync for a bare service "
            + "container.");

    public static MessageBusTestHarnessException PlayNotSupported(
        string messageType,
        string transport)
        => new(
            $"harness.On<{messageType}>() is not supported on {transport}: "
            + "the transport cannot add a receive endpoint to a running bus.\n"
            + "Run this test on a transport that does (in-memory, PostgreSQL).");

    public static MessageBusTestHarnessException PlayedTypeHandled(
        string messageType,
        string handlers)
        => new(
            $"harness.On<{messageType}>() cannot play {messageType}: "
            + $"the host handles it itself, with {handlers}.\n"
            + $"Assert on harness.Consumed<{messageType}>() instead, or leave the handler out "
            + "of the host.");

    public static MessageBusTestHarnessException PlayedQueueRead(
        string messageType,
        string endpoint,
        string handlers)
        => new(
            $"harness.On<{messageType}>() cannot play {messageType}: the host handles it "
            + $"itself, because its receive endpoint '{endpoint}' with {handlers} reads the "
            + $"queue that {messageType} is sent to.\n"
            + $"Assert on harness.Consumed<{messageType}>() instead, or send {messageType} to "
            + "a queue that the host does not read.");

    public static MessageBusTestHarnessException OutcomeUnknown(
        string call,
        IEnumerable<(HarnessTree.Message Message, Exception? Cause)> rows,
        Exception? innerException)
    {
        var lines = rows.Select(
            row =>
            {
                // Only an external transaction that outlives its context comes without a cause.
                var reason = row.Cause is { } cause
                    ? HarnessText.OneLine(cause).TrimEnd('.')
                    : "the transaction was still open when its DbContext was disposed";

                return $"The transaction that {row.Message.Verb} {row.Message.Type} ended "
                    + $"without a known outcome ({reason}).";
            });

        return new(
            $"{call} cannot tell whether the host is idle.\n{string.Join('\n', lines)}",
            innerException);
    }

    public static MessageBusTestHarnessException ReadWhileBusy(string call, string busy)
        => new(
            $"{call}() was read while the host was still busy.\n"
            + $"Await harness.WaitUntilIdleAsync first.\n\n{busy}");

    public static MessageBusTestHarnessException EndedWhileBusy(string busy)
        => new($"The test ended while the host was still busy.\n\n{busy}");

    public static MessageBusTestHarnessException FailuresNotRead(string failures)
        => new(
            "A handler failed and the test never read harness.Failed<T>() or "
            + $"harness.DeadLettered<T>().\n\n{failures}");

    public static MessageBusTestHarnessException LostWithoutFailure(string messages)
        => new(
            "A message was moved to an error queue or dropped, although no failed handler "
            + $"attempt was recorded.\n\n{messages}");

    public static OperationCanceledException WaitCancelled(
        string busy,
        CancellationToken cancellationToken)
        => new(
            $"The wait was cancelled while the host was still busy.\n\n{busy}",
            cancellationToken);
}
