using System.Buffers;
using CookieCrumble.Formatters;
using global::Mocha.Testing;

namespace CookieCrumble.Mocha.Formatters;

internal sealed class RecordedMessagesSnapshotValueFormatter : SnapshotValueFormatter<IRecordedMessages>
{
    protected override bool CanHandle(IRecordedMessages? value) => value is not ISagaStepResult;

    protected override void Format(IBufferWriter<byte> snapshot, IRecordedMessages value)
        => WriteOperations(snapshot, value, indent: false);

    internal static void WriteOperations(
        IBufferWriter<byte> snapshot,
        IRecordedMessages value,
        bool indent)
    {
        var first = true;
        foreach (var operation in value.Messages)
        {
            if (indent || !first)
            {
                snapshot.AppendLine();
            }

            first = false;
            if (indent)
            {
                snapshot.Append("  ");
            }

            var type = operation.Message.GetType();
            var name = type.DeclaringType is { IsAbstract: true } contract
                ? $"{contract.Name}.{type.Name}"
                : type.Name;
            var timing = operation.IsCancelled ? " (cancelled)"
                : operation.ScheduledTime.HasValue ? " (scheduled)" : string.Empty;
            snapshot.Append($"{operation.Kind} {name}{timing}");
        }
    }
}
