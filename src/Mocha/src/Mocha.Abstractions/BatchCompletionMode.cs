namespace Mocha;

/// <summary>
/// Indicates why a batch was dispatched to the handler.
/// </summary>
public enum BatchCompletionMode
{
    /// <summary>
    /// Batch reached the configured maximum size.
    /// </summary>
    Size,

    /// <summary>
    /// Batch timeout expired with pending messages.
    /// </summary>
    Time,

    /// <summary>
    /// The batch was dispatched before it was full and before its timeout, for example at shutdown,
    /// or on a stream because no further record can join it.
    /// </summary>
    Forced
}
