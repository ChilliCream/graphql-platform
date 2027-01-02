using Mocha.Features;

namespace Mocha;

/// <summary>
/// The record of the stream that the message being consumed came from.
/// </summary>
public sealed class StreamRecordFeature : IPooledFeature
{
    /// <summary>
    /// Gets the name of the stream.
    /// </summary>
    public string Stream { get; private set; } = null!;

    /// <summary>
    /// Gets the group that reads the stream.
    /// </summary>
    public string Group { get; private set; } = null!;

    /// <summary>
    /// Gets the partition of the record.
    /// </summary>
    public int Partition { get; private set; }

    /// <summary>
    /// Gets the offset of the record in its partition.
    /// </summary>
    public long Offset { get; private set; }

    /// <summary>
    /// Gets the key of the record as it was written, or <c>null</c> when the record has none.
    /// </summary>
    public ReadOnlyMemory<byte>? Key { get; private set; }

    /// <summary>
    /// Gets the timestamp of the record, or <c>null</c> when the record has none.
    /// </summary>
    public DateTimeOffset? Timestamp { get; private set; }

    internal StreamRecordRun? Run { get; set; }

    internal void Set(
        string stream,
        string group,
        int partition,
        long offset,
        ReadOnlyMemory<byte>? key,
        DateTimeOffset? timestamp)
    {
        Stream = stream;
        Group = group;
        Partition = partition;
        Offset = offset;
        Key = key;
        Timestamp = timestamp;
    }

    /// <inheritdoc />
    public void Initialize(object state) => Reset();

    /// <inheritdoc />
    public void Reset()
    {
        Set(null!, null!, 0, 0, null, null);
        Run = null;
    }
}
