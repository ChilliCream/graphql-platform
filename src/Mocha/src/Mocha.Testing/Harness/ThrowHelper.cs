using Mocha.Testing.Properties;

namespace Mocha.Testing;

internal static class ThrowHelper
{
    public static ArgumentException NoHarnesses(string parameter)
        => new(
            MochaTestingResources.MessageBusTestHarness_WaitUntilIdleAsync_NoHarnesses,
            parameter);

    public static InvalidOperationException MessageBusAlreadyRunning()
        => new(MochaTestingResources.MessageBusTestHarness_StartAsync_AlreadyRunning);

    public static MessageBusTestHarnessException QueueDeliveriesNotReported(
        string call,
        string transport)
        => new(
            string.Format(
                MochaTestingResources.MessageBusTestHarness_QueueDeliveriesNotReported,
                call,
                transport));

    public static MessageBusTestHarnessException ResetNotSupported(string transport)
        => new(
            string.Format(
                MochaTestingResources.MessageBusTestHarness_ResetAsync_NotSupported,
                transport));

    public static MessageBusTestHarnessException TestClockRequired(string call)
        => new(
            string.Format(
                MochaTestingResources.MessageBusTestHarness_TestClockRequired,
                call));

    public static MessageBusTestHarnessException NothingParked(
        string call,
        string kind,
        string messageType,
        string parked)
        => new(
            string.Format(
                MochaTestingResources.MessageBusTestHarness_AdvanceToNext_NothingParked,
                call,
                kind,
                messageType,
                parked));

    public static MessageBusTestHarnessException RedeliveryNotRecorded(string messageType)
        => new(
            string.Format(
                MochaTestingResources.MessageBusTestHarness_RedeliverAsync_EntryNotRecorded,
                messageType));

    public static MessageBusTestHarnessException RedeliveryNotSupported(string transport)
        => new(
            string.Format(
                MochaTestingResources.MessageBusTestHarness_RedeliverAsync_NotSupported,
                transport));

    public static MessageBusTestHarnessException RedeliveryFailed(
        string messageType,
        string handler,
        Exception exception)
        => new(
            string.Format(
                MochaTestingResources.HarnessRecorder_RedeliveryFailed,
                messageType,
                handler),
            exception);

    public static MessageBusTestHarnessException ResetCancelled(string busy)
    {
        // Nothing is listed when only the removal of the stored messages was left.
        return new(
            busy.Length == 0
                ? MochaTestingResources.MessageBusTestHarness_ResetAsync_Cancelled
                : string.Format(
                    MochaTestingResources.MessageBusTestHarness_ResetAsync_CancelledWhileBusy,
                    busy));
    }

    public static MessageBusTestHarnessException Unusable(string call)
        => new(string.Format(MochaTestingResources.MessageBusTestHarness_Unusable, call));

    public static MessageBusTestHarnessException NothingAnswers(
        string request,
        string? sender,
        IReadOnlyList<string> hosts)
    {
        var quoted = hosts.Select(h => $"'{h}'").ToArray();
        var names = quoted.Length == 1
            ? quoted[0]
            : string.Format(
                MochaTestingResources.HarnessRecorder_NothingAnswers_LastOfHosts,
                string.Join(", ", quoted[..^1]),
                quoted[^1]);

        return new(
            sender is null
                ? string.Format(
                    MochaTestingResources.HarnessRecorder_NothingAnswers_OutsideAHandler,
                    request,
                    names)
                : string.Format(
                    MochaTestingResources.HarnessRecorder_NothingAnswers_SentBySender,
                    request,
                    sender,
                    names));
    }

    public static MessageBusTestHarnessException AcknowledgedRequestWithResponse(
        string request,
        string response)
        => new(
            string.Format(
                MochaTestingResources.OnExtensions_Acknowledge_RequestDeclaresResponse,
                request,
                response));

    public static MessageBusTestHarnessException PlayedOnStoppedBus(string messageType)
        => new(string.Format(MochaTestingResources.PlayedConsumers_BusNotRunning, messageType));

    public static MessageBusTestHarnessException PlayNotSupported(
        string messageType,
        string transport)
        => new(
            string.Format(
                MochaTestingResources.PlayedConsumers_TransportNotSupported,
                messageType,
                transport));

    public static MessageBusTestHarnessException PlayedTypeHandled(
        string messageType,
        string handlers)
        => new(
            string.Format(
                MochaTestingResources.PlayedConsumers_TypeHandled,
                messageType,
                handlers));

    public static MessageBusTestHarnessException PlayedQueueRead(
        string messageType,
        string endpoint,
        string handlers)
        => new(
            string.Format(
                MochaTestingResources.PlayedConsumers_QueueRead,
                messageType,
                endpoint,
                handlers));

    public static MessageBusTestHarnessException OutcomeUnknown(
        string call,
        IEnumerable<(HarnessTree.Message Message, Exception? Cause)> rows,
        Exception? innerException)
    {
        // Only an external transaction that outlives its context comes without a cause.
        var lines = rows.Select(
            row => row.Cause is { } cause
                ? string.Format(
                    MochaTestingResources.HarnessRecorder_OutcomeUnknown_Row,
                    row.Message.Verb,
                    row.Message.Type,
                    HarnessText.OneLine(cause).TrimEnd('.'))
                : string.Format(
                    MochaTestingResources.HarnessRecorder_OutcomeUnknown_Row_TransactionStillOpen,
                    row.Message.Verb,
                    row.Message.Type));

        return new(
            string.Format(
                MochaTestingResources.HarnessRecorder_OutcomeUnknown,
                call,
                string.Join('\n', lines)),
            innerException);
    }

    public static MessageBusTestHarnessException ReadWhileBusy(string call, string busy)
        => new(string.Format(MochaTestingResources.HarnessRecorder_ReadWhileBusy, call, busy));

    public static MessageBusTestHarnessException EndedWhileBusy(string busy)
        => new(string.Format(MochaTestingResources.HarnessRecorder_Verify_EndedWhileBusy, busy));

    public static MessageBusTestHarnessException NotRead(IEnumerable<string> blocks)
        => new(string.Join("\n\n", blocks));

    public static string FailuresNotRead(string failures)
        => string.Format(
            MochaTestingResources.HarnessRecorder_Verify_FailuresNotRead,
            failures);

    public static string LostWithoutFailure(string messages)
        => string.Format(
            MochaTestingResources.HarnessRecorder_Verify_LostWithoutFailure,
            messages);

    public static string SkippedNotRead(string messages)
        => string.Format(
            MochaTestingResources.HarnessRecorder_Verify_SkippedNotRead,
            messages);

    public static OperationCanceledException WaitCancelled(
        string busy,
        CancellationToken cancellationToken)
        => new(
            string.Format(
                MochaTestingResources.HarnessRecorder_WaitUntilIdleAsync_Cancelled,
                busy),
            cancellationToken);
}
