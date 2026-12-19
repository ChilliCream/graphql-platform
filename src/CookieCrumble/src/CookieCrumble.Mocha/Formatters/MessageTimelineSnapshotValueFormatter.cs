using System.Buffers;
using CookieCrumble.Formatters;
using global::Mocha.Testing;

namespace CookieCrumble.Mocha.Formatters;

internal sealed class MessageTimelineSnapshotValueFormatter : SnapshotValueFormatter<IReadOnlyList<TrackedMessage>>
{
    protected override void Format(IBufferWriter<byte> snapshot, IReadOnlyList<TrackedMessage> events)
        => WriteEvents(snapshot, events);

    internal static void WriteEvents(IBufferWriter<byte> snapshot, IEnumerable<TrackedMessage> events)
    {
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        var first = true;
        foreach (var item in events)
        {
            if (!first)
            {
                snapshot.AppendLine();
            }

            first = false;
            var name = item.MessageType is { } type
                ? MessageTypeName.Format(type)
                : item.MessageIdentity ?? "(unknown)";
            var operation = item.Delivery?.ToString() ?? item.Stage.ToString();
            var kind = item.Kind is null ? string.Empty : $" {item.Kind}";
            var handler = item.ConsumerType is null ? string.Empty : $" -> {item.ConsumerType.Name}";
            var failure = item.Error is null ? string.Empty : $" ! {item.Error.GetType().Name}";
            var id = Identify(item.MessageId);
            var parent = item.CausationId is null ? string.Empty : $" from {Identify(item.CausationId)}";
            var retry = item.ImmediateRetries + item.DelayedRetries == 0
                ? string.Empty
                : $" retry {item.ImmediateRetries}/{item.DelayedRetries}";
            snapshot.Append($"{item.Host} {id}{parent} {operation}{kind} {name}{handler}{retry}{failure}");
        }

        string Identify(string? key)
        {
            if (key is null)
            {
                return "-";
            }

            if (!ids.TryGetValue(key, out var id))
            {
                id = ids.Count + 1;
                ids.Add(key, id);
            }

            return $"#{id}";
        }
    }
}
