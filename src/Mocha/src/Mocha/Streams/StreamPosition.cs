namespace Mocha;

/// <summary>
/// Where a group starts to read a partition that it has no position for.
/// </summary>
public sealed class StreamPosition
{
    private StreamPosition(StreamPositionKind kind, DateTimeOffset time)
    {
        Kind = kind;
        Time = time;
    }

    /// <summary>
    /// The first record that the partition holds.
    /// </summary>
    public static StreamPosition Earliest { get; } = new(StreamPositionKind.Earliest, default);

    /// <summary>
    /// The first record that is written after the group reads the partition for the first time.
    /// </summary>
    public static StreamPosition Latest { get; } = new(StreamPositionKind.Latest, default);

    internal StreamPositionKind Kind { get; }

    internal DateTimeOffset Time { get; }

    /// <summary>
    /// The first record that was written at or after the time.
    /// </summary>
    /// <param name="time">The time of the first record to read.</param>
    /// <returns>The position.</returns>
    public static StreamPosition At(DateTimeOffset time) => new(StreamPositionKind.Time, time);
}
