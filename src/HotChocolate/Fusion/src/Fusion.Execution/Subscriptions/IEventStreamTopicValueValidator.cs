namespace HotChocolate.Fusion.Subscriptions;

/// <summary>
/// Decides which argument values an event stream broker accepts in its topics.
/// </summary>
internal interface IEventStreamTopicValueValidator
{
    /// <summary>
    /// Determines whether a formatted argument value can replace a placeholder in a topic.
    /// </summary>
    /// <param name="value">
    /// The formatted argument value.
    /// </param>
    /// <returns>
    /// <c>true</c> if the broker accepts the value; otherwise, <c>false</c>.
    /// </returns>
    bool IsValidTopicValue(string value);
}
