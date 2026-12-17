using System.Text;

namespace Mocha.Testing;

/// <summary>A failed condition and its recent message history, without message bodies or headers.</summary>
public sealed class MessageTrackingException : Exception
{
    public MessageTrackingException(string message, string diagnosticOutput)
        : base(message + Environment.NewLine + diagnosticOutput)
        => DiagnosticOutput = diagnosticOutput;

    public string DiagnosticOutput { get; }
}

internal static class TrackingDiagnostics
{
    public static string Format(IEnumerable<TrackedMessage> messages)
    {
        var output = new StringBuilder("Message timeline").AppendLine();
        foreach (var item in messages)
        {
            output.Append('#').Append(item.Sequence)
                .Append(" +").Append(item.Timestamp.TotalMilliseconds.ToString("F1")).Append("ms ")
                .Append(item.Host).Append('/').Append(item.Bus).Append(' ')
                .Append(item.Delivery?.ToString() ?? item.Stage.ToString()).Append(' ')
                .Append(item.MessageType?.Name ?? item.MessageIdentity ?? "<unknown>")
                .Append(' ').Append(item.MessageId);
            if (item.ConsumerName is not null)
            {
                output.Append(" -> ").Append(item.ConsumerName)
                    .Append(" retries=").Append(item.ImmediateRetries)
                    .Append('/').Append(item.DelayedRetries);
            }

            if (item.Endpoint is not null)
            {
                output.Append(" @ ").Append(item.Endpoint);
            }

            if (item.Error is not null)
            {
                output.Append(" ! ").Append(item.Error.GetType().Name);
            }

            output.AppendLine();
        }

        return output.ToString();
    }
}

internal static partial class ThrowHelper
{
    public static MessageTrackingException TrackingFailure(string message, IEnumerable<TrackedMessage> events)
        => new(message, TrackingDiagnostics.Format(events.TakeLast(50)));

    public static InvalidOperationException HistoryLost(int capacity)
        => new($"The observation exceeds the tracker's {capacity} event capacity. "
            + "Increase capacity or use a more recent checkpoint.");

    public static ArgumentException InvalidCheckpoint()
        => new("Use a checkpoint created by this tracker.", "checkpoint");
}
