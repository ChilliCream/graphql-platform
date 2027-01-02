namespace Mocha;

/// <summary>
/// One record of a stream that an operator releases for one group.
/// </summary>
public sealed class ReleasedRecord
{
    /// <summary>
    /// Gets or sets the name of the stream.
    /// </summary>
    public string? Stream { get; set; }

    /// <summary>
    /// Gets or sets the group that reads the stream.
    /// </summary>
    public string? Group { get; set; }

    /// <summary>
    /// Gets or sets the partition of the record.
    /// </summary>
    public string? Partition { get; set; }

    /// <summary>
    /// Gets or sets the offset of the record in its partition.
    /// </summary>
    public string? Offset { get; set; }
}
