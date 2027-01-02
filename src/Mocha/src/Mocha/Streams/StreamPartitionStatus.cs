namespace Mocha;

/// <summary>
/// The state of an owned partition at one moment. Times are timestamps of the clock of the endpoint.
/// </summary>
internal readonly record struct StreamPartitionStatus
{
    /// <summary>
    /// The offset of the first record that is not finished, or <c>null</c> when it is not known.
    /// </summary>
    public long? Position { get; init; }

    /// <summary>
    /// The offset that the partition is at: that of the first buffered record, or else the next to read.
    /// </summary>
    public long Offset { get; init; }

    /// <summary>
    /// The timestamp of the first buffered record as Unix milliseconds, or <c>null</c> when no record is
    /// held or it has none.
    /// </summary>
    public long? Timestamp { get; init; }

    /// <summary>
    /// The offset that the next record of the partition gets, or <c>null</c> before the first lookup.
    /// </summary>
    public long? End { get; init; }

    public bool IsPaused { get; init; }

    public bool IsStalled { get; init; }

    public bool IsHeldByEarlierHandler { get; init; }

    public Exception? LookupFailure { get; init; }

    public Exception? ReadFailure { get; init; }

    public Exception? CopyFailure { get; init; }

    public Exception? Failure { get; init; }

    public long? BlockedSince { get; init; }

    public long? UnreadSince { get; init; }

    public long? EndUnknownSince { get; init; }
}
