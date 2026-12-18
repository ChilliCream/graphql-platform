using System.Buffers;
using CookieCrumble.Formatters;
using global::Mocha.Testing;

namespace CookieCrumble.Mocha.Formatters;

internal sealed class TrackedMessagesSnapshotValueFormatter : SnapshotValueFormatter<ITrackedMessages>
{
    protected override void Format(IBufferWriter<byte> snapshot, ITrackedMessages messages)
    {
        var operations = messages.Dispatched
            .Concat(messages.Consumed)
            .Concat(messages.Failed)
            .OrderBy(m => m.Stage)
            .ThenBy(m => m.Host, StringComparer.Ordinal)
            .ThenBy(m => m.MessageType?.FullName, StringComparer.Ordinal)
            .ThenBy(m => m.ConsumerType?.FullName, StringComparer.Ordinal);
        MessageTimelineSnapshotValueFormatter.WriteEvents(snapshot, operations);
    }
}
