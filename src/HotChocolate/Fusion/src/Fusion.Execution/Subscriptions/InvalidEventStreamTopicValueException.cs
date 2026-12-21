namespace HotChocolate.Fusion.Subscriptions;

/// <summary>
/// Represents an argument value that the event stream broker does not accept in a topic.
/// </summary>
internal sealed class InvalidEventStreamTopicValueException(string message)
    : Exception(message);
