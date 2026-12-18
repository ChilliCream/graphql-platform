using System.Text;

namespace Mocha.Testing;

/// <summary>A failed condition and its recent message history, without message bodies or headers.</summary>
public sealed class MessageTrackingException : Exception
{
    public MessageTrackingException(string message, string diagnosticOutput)
        : base(message + Environment.NewLine + diagnosticOutput)
        => DiagnosticOutput = diagnosticOutput;

    public MessageTrackingException(
        string message,
        string diagnosticOutput,
        Exception? innerException)
        : base(message + Environment.NewLine + diagnosticOutput, innerException)
        => DiagnosticOutput = diagnosticOutput;

    public string DiagnosticOutput { get; }
}

internal static class TrackingDiagnostics
{
    public const int MaxRows = 50;

    public static string Format(IReadOnlyCollection<TrackedMessage> messages)
    {
        var output = new StringBuilder("Message timeline").AppendLine();
        if (messages.Count > MaxRows)
        {
            output
                .Append('(')
                .Append(messages.Count - MaxRows)
                .Append(" earlier events omitted)")
                .AppendLine();
        }

        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in messages)
        {
            if (item is { MessageId: { } id, MessageType: { } type })
            {
                names.TryAdd(id, type.Name);
            }
        }

        foreach (var item in messages.Skip(Math.Max(0, messages.Count - MaxRows)))
        {
            var name = item.MessageType?.Name
                ?? (item.MessageId is { } id && names.TryGetValue(id, out var known) ? known : null)
                ?? item.MessageIdentity
                ?? "<unknown>";
            output.Append('#').Append(item.Sequence)
                .Append(" +").Append(item.Timestamp.TotalMilliseconds.ToString("F1")).Append("ms ")
                .Append(item.Host).Append('/').Append(item.Bus).Append(' ')
                .Append(item.Delivery?.ToString() ?? item.Stage.ToString()).Append(' ')
                .Append(name).Append(' ').Append(item.MessageId);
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
                output.Append(" ! ").Append(Describe(item.Error));
            }

            output.AppendLine();
        }

        return output.ToString();
    }

    public static string Describe(Exception error)
    {
        var message = error.Message.Split('\n', 2)[0].TrimEnd('\r');
        return $"{error.GetType().Name}: {message}";
    }

    public static string Describe(TrackedMessage item)
    {
        var message = item.MessageType?.Name ?? item.MessageIdentity ?? "<unknown>";
        var where = item.ConsumerName ?? item.Endpoint ?? item.Host;
        var what = item.Delivery?.ToString() ?? item.Stage.ToString();
        return $"{message} {what} at {where}";
    }
}

internal static partial class ThrowHelper
{
    public static MessageTrackingException TrackingFailure(string message, IEnumerable<TrackedMessage> events)
        => new(message, TrackingDiagnostics.Format(events.ToArray()));

    public static MessageTrackingException RunFailed(
        TrackedMessage failure,
        IEnumerable<TrackedMessage> events)
        => new(
            $"The run failed: {TrackingDiagnostics.Describe(failure)}: "
                + TrackingDiagnostics.Describe(failure.Error!)
                + ". Set TestRunOptions.AllowFailures to assert on failures instead.",
            TrackingDiagnostics.Format(events.ToArray()),
            failure.Error);

    public static MessageTrackingException RunTimedOut(
        TimeSpan timeout,
        string pending,
        IEnumerable<TrackedMessage> events)
        => new(
            $"The run did not complete within {timeout:c}. Still in flight:"
                + Environment.NewLine
                + (pending.Length == 0
                    ? "  (the action itself)" + Environment.NewLine
                    : pending),
            TrackingDiagnostics.Format(events.ToArray()));

    public static MessageTrackingException RunNeedsCondition(
        TrackedMessage dispatch,
        IEnumerable<TrackedMessage> events)
        => new(
            $"The run sent {dispatch.MessageType?.Name ?? dispatch.MessageIdentity} from host "
                + $"'{dispatch.Host}' over a transport that does not report deliveries, "
                + "so completion cannot be observed. Set TestRunOptions.Until.",
            TrackingDiagnostics.Format(events.ToArray()));

    public static MessageTrackingException WaitAborted(
        string description,
        TrackedMessage failure,
        IEnumerable<TrackedMessage> events)
        => new(
            $"Stopped waiting for {description}: {TrackingDiagnostics.Describe(failure)}: "
                + TrackingDiagnostics.Describe(failure.Error!) + ".",
            TrackingDiagnostics.Format(events.ToArray()),
            failure.Error);

    public static MessageTrackingException UnobservedWork(IEnumerable<TrackedMessage> events)
        => new(
            "Messages were dispatched outside RunAsync, so their completion and failures were "
                + "not observed. Dispatch through RunAsync or ContinueAsync.",
            TrackingDiagnostics.Format(events.ToArray()));

    public static InvalidOperationException HistoryLost(int capacity)
        => new($"The observation exceeds the tracker's {capacity} event capacity. "
            + "Increase capacity or use a more recent checkpoint.");

    public static ArgumentException InvalidCheckpoint()
        => new("Use a checkpoint created by this tracker.", "checkpoint");
}
