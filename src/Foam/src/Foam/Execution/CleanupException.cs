namespace Foam;

/// <summary>
/// An exception raised when cleanup throws a cancellation after a successful body,
/// or when both the body and cleanup fail. The cleanup exception is the inner exception.
/// </summary>
public sealed class CleanupException : Exception
{
    internal CleanupException(string message, Exception cleanup, Exception? body, Failure? failure)
        : base(message, cleanup)
    {
        BodyException = body;
        BodyFailure = failure;
    }

    /// <summary>
    /// The exception raised by the body, if it threw.
    /// </summary>
    public Exception? BodyException { get; }

    /// <summary>
    /// The declared failure of the body, if it failed.
    /// </summary>
    public Failure? BodyFailure { get; }
}
