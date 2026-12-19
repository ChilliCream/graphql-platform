namespace Mocha.Testing;

/// <summary>
/// An operation recorded by <see cref="TestMessageBus"/>. The message is captured by reference.
/// </summary>
/// <param name="Kind">The dispatch operation.</param>
/// <param name="Message">The message supplied by the caller.</param>
/// <param name="Options">The publish, send or reply options, including a copy of the headers.</param>
/// <param name="Schedule">The scheduling result for an explicitly scheduled operation.</param>
/// <param name="IsCancelled">Whether that schedule has been cancelled.</param>
public sealed record RecordedMessage(
    MessageOperation Kind,
    object Message,
    object Options,
    SchedulingResult? Schedule = null,
    bool IsCancelled = false)
{
    /// <summary>The local ID of this test operation, retained by correlated responses.</summary>
    public string MessageId { get; init; } = Guid.NewGuid().ToString("D");

    public string CorrelationId { get; init; }
        = (Options as ReplyOptions?)?.CorrelationId ?? Guid.NewGuid().ToString("D");

    public string ConversationId { get; init; }
        = (Options as ReplyOptions?)?.ConversationId ?? Guid.NewGuid().ToString("D");

    /// <summary>Gets the explicit schedule or delay supplied on a normal send or publication.</summary>
    public DateTimeOffset? ScheduledTime => Schedule?.ScheduledTime ?? Options switch
    {
        SendOptions send => send.ScheduledTime,
        PublishOptions publish => publish.ScheduledTime,
        _ => null
    };
}
