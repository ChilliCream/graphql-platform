namespace Mocha.Testing;

/// <summary>
/// What the harness that recorded an entry keeps to deliver its message again. All values are
/// equal, so an entry is compared by what it shows.
/// </summary>
internal readonly struct RecordedDelivery(HarnessRecorder recorder, AttemptEntry attempt)
    : IEquatable<RecordedDelivery>
{
    /// <summary>
    /// The recorder of the harness, or null for an entry that no harness recorded.
    /// </summary>
    public HarnessRecorder? Recorder { get; } = recorder;

    public AttemptEntry Attempt { get; } = attempt;

    public bool Equals(RecordedDelivery other) => true;

    public override bool Equals(object? obj) => obj is RecordedDelivery;

    public override int GetHashCode() => 0;
}
