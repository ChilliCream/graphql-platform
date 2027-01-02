namespace Mocha;

/// <summary>
/// The partition key extractor of a message type, stored as a feature on <see cref="MessageType"/>.
/// </summary>
internal sealed class PartitionKeyExtractor(Func<object, string?> extractor)
{
    public string? Extract(object message) => extractor(message);

    public static PartitionKeyExtractor Create<TMessage>(Func<TMessage, string?> extractor)
        => new(message => extractor((TMessage)message));
}
