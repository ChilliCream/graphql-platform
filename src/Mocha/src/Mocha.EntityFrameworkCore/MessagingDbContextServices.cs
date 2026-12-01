using Mocha.Outbox;

namespace Mocha.EntityFrameworkCore;

/// <summary>
/// The application singletons that the messaging interceptors of a DbContext type use.
/// </summary>
/// <param name="outboxSignal">The outbox signal of the context type, or <c>null</c> when it has no outbox.</param>
internal sealed class MessagingDbContextServices(IOutboxSignal? outboxSignal)
{
    /// <summary>
    /// Gets the outbox signal of the context type, or <c>null</c> when the context type has no outbox.
    /// </summary>
    public IOutboxSignal? OutboxSignal { get; } = outboxSignal;
}
