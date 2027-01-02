namespace Mocha;

/// <summary>
/// The settings of the stream endpoints that an operator can change while the application runs.
/// </summary>
public sealed class StreamOptions
{
    /// <summary>
    /// Gets the records that are dead-lettered when they fail, instead of blocking their partition.
    /// </summary>
    public IList<ReleasedRecord> ReleasedRecords { get; } = [];
}
