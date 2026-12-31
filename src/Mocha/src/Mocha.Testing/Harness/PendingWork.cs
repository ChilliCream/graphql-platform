namespace Mocha.Testing;

/// <summary>
/// Why a host is not idle.
/// </summary>
internal enum PendingWorkKind
{
    Dispatch,
    Receive,
    Send,
    QueuedCopy,
    Scheduled,
    Outbox,
    Redelivery
}

/// <summary>
/// One piece of work that has not finished, with the event that opened it.
/// </summary>
internal sealed record PendingWork(PendingWorkKind Kind, HarnessEvent Event);
