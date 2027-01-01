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

/// <summary>
/// One message that waits for a time on the clock of its host, with an event that describes it.
/// The kind is null while a handler waits for a request that gets no answer. The queue is the one
/// whose endpoint holds the message in its pipeline, or null when no endpoint does.
/// </summary>
internal sealed record ParkedWork(
    ParkedDeliveryKind? Kind,
    HarnessEvent Event,
    DateTimeOffset Due,
    string? Queue);
