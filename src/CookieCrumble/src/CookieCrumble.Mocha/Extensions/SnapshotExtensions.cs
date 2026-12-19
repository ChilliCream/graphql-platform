using CookieCrumble.Mocha.Formatters;
using global::Mocha.Testing;

namespace CookieCrumble.Mocha;

/// <summary>Composes Mocha observations with other snapshot segments.</summary>
public static class SnapshotExtensions
{
    /// <summary>Includes each event in observed order, with normalized message and parent identifiers.</summary>
    public static Snapshot AddTimeline(this Snapshot snapshot, ITrackedMessages messages, string? name = null)
        => snapshot.Add(messages.Timeline, name, formatter: new MessageTimelineSnapshotValueFormatter());

    /// <summary>Includes each step and its outbound calls in order.</summary>
    public static Snapshot AddSagaHistory(
        this Snapshot snapshot,
        IEnumerable<ISagaStepResult> history,
        string? name = null)
        => snapshot.Add(history, name, formatter: new SagaHistorySnapshotValueFormatter());
}
