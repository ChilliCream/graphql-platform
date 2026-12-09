namespace HotChocolate.Fusion.Subscriptions.NATS;

/// <summary>
/// Accepts a topic value only when it contains no ASCII control character (U+0000 to U+001F
/// and U+007F), no space (U+0020), and no NATS wildcard (<c>*</c> or <c>&gt;</c>).
/// </summary>
internal sealed class NatsTopicValueValidator : IEventStreamTopicValueValidator
{
    public bool IsValidTopicValue(string value)
        => !value.AsSpan().ContainsAnyInRange('\u0000', ' ')
            && !value.AsSpan().ContainsAny('*', '>', '\u007f');
}
