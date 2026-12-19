using CookieCrumble.Formatters;
using CookieCrumble.Mocha.Formatters;

namespace CookieCrumble.Mocha;

/// <summary>Registers formatters for Mocha.Testing observations and saga steps.</summary>
public sealed class CookieCrumbleMocha : SnapshotModule
{
    protected override IEnumerable<ISnapshotValueFormatter> CreateFormatters()
    {
        yield return new TrackedMessagesSnapshotValueFormatter();
        yield return new MessageTimelineSnapshotValueFormatter();
        yield return new SagaStepSnapshotValueFormatter();
        yield return new SagaHistorySnapshotValueFormatter();
        yield return new RecordedMessagesSnapshotValueFormatter();
    }
}
