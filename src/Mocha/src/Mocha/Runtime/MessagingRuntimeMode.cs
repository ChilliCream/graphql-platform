namespace Mocha;

/// <summary>
/// Specifies which parts of the messaging runtime are started.
/// </summary>
public enum MessagingRuntimeMode
{
    /// <summary>
    /// Starts every receive endpoint, so the host sends, publishes, and consumes messages.
    /// </summary>
    DispatchAndReceive,

    /// <summary>
    /// Starts only the reply receive endpoints, so the host sends, publishes, and consumes the replies to its
    /// own requests. All other receive endpoints are not started.
    /// </summary>
    DispatchOnly
}
