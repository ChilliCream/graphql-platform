namespace Mocha;

/// <summary>
/// What a <see cref="StreamProcessor{TRecord}"/> asks of the client of a transport.
/// </summary>
internal interface IStreamSource
{
    /// <summary>
    /// Stops reading a partition. Called by the thread that reads the stream.
    /// </summary>
    void Pause(int partition);

    /// <summary>
    /// Continues to read a partition. Called by the thread that reads the stream.
    /// </summary>
    void Resume(int partition);

    /// <summary>
    /// Starts to read a partition that the client does not read by itself, at the offset. Returns
    /// <c>false</c> when the client cannot do that yet. Called by the thread that reads the stream.
    /// </summary>
    bool TryStart(int partition, long offset);

    /// <summary>
    /// Moves a paused partition that the client reads, so that the next record is the one at the offset.
    /// Returns <c>false</c> when the client cannot do that yet. Called by the thread that reads the stream.
    /// </summary>
    bool TrySeek(int partition, long offset);

    /// <summary>
    /// Gets the offset the group has stored for a partition, or <c>null</c> when it has none. A lookup
    /// that fails throws, and never returns <c>null</c>.
    /// </summary>
    Task<long?> GetCommittedAsync(int partition, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the offset of a start position in a partition.
    /// </summary>
    Task<long> ResolveStartAsync(int partition, StreamPosition position, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the offset of the first record a partition holds and the offset its next record gets.
    /// </summary>
    Task<(long First, long End)> GetRangeAsync(int partition, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the offset that the next record of a partition gets, as far as the group can read it. Asks
    /// the broker, and must not block the calling thread.
    /// </summary>
    Task<long> GetEndAsync(int partition, CancellationToken cancellationToken);

    /// <summary>
    /// Stores the offsets of the group. Must not block the calling thread.
    /// </summary>
    Task CommitAsync(IReadOnlyList<StreamCommit> commits, CancellationToken cancellationToken);
}

/// <summary>
/// The offset of the next record of a partition that the group has not finished.
/// </summary>
internal readonly record struct StreamCommit(int Partition, long Offset);
