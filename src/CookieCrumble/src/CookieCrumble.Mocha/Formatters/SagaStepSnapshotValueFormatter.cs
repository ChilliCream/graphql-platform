using System.Buffers;
using CookieCrumble.Formatters;
using global::Mocha.Testing;

namespace CookieCrumble.Mocha.Formatters;

internal sealed class SagaStepSnapshotValueFormatter : SnapshotValueFormatter<ISagaStepResult>
{
    protected override void Format(IBufferWriter<byte> snapshot, ISagaStepResult value)
        => WriteStep(snapshot, value);

    internal static void WriteStep(IBufferWriter<byte> snapshot, ISagaStepResult step)
    {
        var previous = step.PreviousStateName ?? "(new)";
        var state = step.StateName ?? "(none)";
        var error = step.Error is null ? string.Empty : $" ! {step.Error.GetType().Name}";
        snapshot.Append($"{previous} -> {state} [{step.Outcome}]{error}");
        RecordedMessagesSnapshotValueFormatter.WriteOperations(snapshot, step, indent: true);
    }
}

internal sealed class SagaHistorySnapshotValueFormatter : SnapshotValueFormatter<IEnumerable<ISagaStepResult>>
{
    protected override void Format(IBufferWriter<byte> snapshot, IEnumerable<ISagaStepResult> history)
    {
        var first = true;
        foreach (var step in history)
        {
            if (!first)
            {
                snapshot.AppendLine();
            }

            first = false;
            SagaStepSnapshotValueFormatter.WriteStep(snapshot, step);
        }
    }
}
