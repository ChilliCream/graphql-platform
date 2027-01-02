using Mocha.Events;

namespace Mocha.Configuration.Faults;

internal static class FaultMapping
{
    public static NotAcknowledgedEvent ToNotAcknowledged(
        this FaultInfo fault,
        string? correlationId,
        string? messageId)
    {
        var exceptionType = fault.Exceptions.FirstOrDefault()?.ExceptionType;
        var reason = exceptionType is null
            ? "The message faulted"
            : $"The message faulted with an exception of type '{exceptionType}'";

        return new NotAcknowledgedEvent(
            correlationId,
            messageId,
            fault.ErrorCode,
            reason);
    }

    /// <summary>
    /// Maps fault metadata to transport headers so downstream tooling can inspect failures without
    /// deserializing a message body.
    /// </summary>
    public static void AddFault(this IHeaders headers, FaultInfo fault)
    {
        headers.SetMessageKind(MessageKind.Fault);

        if (fault.Exceptions.FirstOrDefault() is { } exception)
        {
            headers.Set(MessageHeaders.Fault.ExceptionType, exception.ExceptionType);
            headers.Set(MessageHeaders.Fault.Message, exception.Message);
            headers.Set(MessageHeaders.Fault.StackTrace, exception.StackTrace);
        }

        headers.Set(MessageHeaders.Fault.Timestamp, fault.Timestamp.ToString("O"));
    }
}
