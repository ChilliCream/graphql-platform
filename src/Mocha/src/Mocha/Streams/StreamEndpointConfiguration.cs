namespace Mocha;

/// <summary>
/// The configuration of a receive endpoint that reads a partitioned stream.
/// </summary>
internal sealed class StreamEndpointConfiguration : ReceiveEndpointConfiguration
{
    public string StreamName { get; set; } = string.Empty;

    public string Group { get; set; } = string.Empty;

    public StreamPosition? StartFrom { get; set; }

    /// <summary>
    /// The message type of a record that names none, or <c>null</c> when such a record is passed
    /// over.
    /// </summary>
    public Type? DefaultMessageType { get; set; }

    /// <summary>
    /// Whether a record that still fails after its retries is dead-lettered instead of blocking.
    /// </summary>
    public bool DeadLettersOnFailure { get; set; }
}
