namespace Mocha;

/// <summary>
/// A record of a stream cannot be mapped to a message, or its body cannot be deserialized to the type
/// that its handler takes.
/// </summary>
public sealed class UnreadableMessageException : Exception
{
    /// <summary>
    /// Creates the exception.
    /// </summary>
    /// <param name="message">The message that describes the error.</param>
    /// <param name="innerException">The reason why the record cannot be read.</param>
    public UnreadableMessageException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
