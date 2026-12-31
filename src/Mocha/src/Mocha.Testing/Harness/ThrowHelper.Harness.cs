namespace Mocha.Testing;

internal static partial class ThrowHelper
{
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

    public static MessageBusTestHarnessException NothingAnswers(UnansweredRequest request)
    {
        var sender = request.Sender is null ? "outside a handler" : $"by {request.Sender}";

        return new(
            $"{request.Type} was sent {sender}, but nothing answers it:\n"
            + $"no handler in '{request.Host}', and no harness.On<{request.Type}>() in this test.");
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
