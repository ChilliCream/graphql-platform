using System.Text;
using Mocha.Events;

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
                .Append(item.Delivery?.ToString() ?? item.Stage.ToString());
            if (item.MessageId is not null || item.QueueAddress is null)
            {
                output.Append(' ').Append(name).Append(' ').Append(item.MessageId);
            }

            if (item.QueueAddress is not null)
            {
                output.Append(" on ").Append(item.QueueAddress);
            }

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

    public static string FormatPending(
        IEnumerable<(TrackedMessage Item, string State)> pending,
        IReadOnlyList<TrackedMessage> events)
    {
        var output = new StringBuilder();
        foreach (var (item, state) in pending.OrderBy(p => p.Item.Sequence))
        {
            output.Append("  #").Append(item.Sequence).Append(' ')
                .Append(NameOf(item, events)).Append(' ').Append(item.MessageId)
                .Append(": ").Append(state).AppendLine();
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

    public static string NameOf(TrackedMessage item, IReadOnlyList<TrackedMessage> events)
    {
        if (item.MessageType is { } type)
        {
            return type.Name;
        }

        foreach (var other in events)
        {
            if (other.MessageId == item.MessageId && other.MessageType is { } known)
            {
                return known.Name;
            }
        }

        return item.MessageIdentity ?? "<unknown>";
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

    public static MessageTrackingException RequestFailed(
        RemoteErrorException error,
        TrackedMessage? failure,
        IEnumerable<TrackedMessage> events)
        => new(
            "The run failed: "
                + (failure is null
                    ? TrackingDiagnostics.Describe(error)
                    : $"{TrackingDiagnostics.Describe(failure)}: "
                        + TrackingDiagnostics.Describe(failure.Error!))
                + ". A request in the action was answered with this fault. To assert on the "
                + $"failure instead, catch {nameof(RemoteErrorException)} in the action and set "
                + "TestRunOptions.AllowFailures.",
            TrackingDiagnostics.Format(events.ToArray()),
            error);

    public static MessageTrackingException RunTimedOut(
        TimeSpan timeout,
        string pending,
        bool actionReturned,
        IEnumerable<TrackedMessage> events)
        => new(
            $"The run did not complete within {timeout:c}. "
                + (actionReturned && pending.Length == 0
                    ? "All observed work has finished as the deadline passed."
                    : "Still in flight:"
                        + Environment.NewLine
                        + (actionReturned
                            ? string.Empty
                            : "  (the action itself)" + Environment.NewLine)
                        + pending),
            TrackingDiagnostics.Format(events.ToArray()));

    public static MessageTrackingException QueuesNotObserved(
        TrackedMessage dispatch,
        IReadOnlyList<TrackedMessage> events)
        => new(
            $"The run sent {TrackingDiagnostics.NameOf(dispatch, events)} from host "
                + $"'{dispatch.Host}' over a transport that does not report queue deliveries, "
                + "so the run cannot tell when its queues are empty. Open a session with "
                + "MessageTracker.BeginSession before the action and wait for the expected "
                + "outcome with one of its WaitFor methods, for example WaitForConsumedAsync.",
            TrackingDiagnostics.Format(events));

    public static MessageTrackingException QueueNotConsumed(
        TrackedMessage copy,
        IReadOnlyList<TrackedMessage> events)
        => new(
            $"The run queued {TrackingDiagnostics.NameOf(copy, events)} on {copy.QueueAddress}, "
                + "and no receive endpoint of a tracked host consumes that queue, so nothing "
                + "will handle the message. Register a handler for it on a tracked host, or add "
                + $"the queue name '{RunLedger.QueueName(copy.QueueAddress!)}' to "
                + "TestRunOptions.ExternalQueues when another system consumes the queue.",
            TrackingDiagnostics.Format(events));

    public static MessageTrackingException OutboxOutcomeUnknown(
        TrackedMessage dispatch,
        IReadOnlyList<TrackedMessage> events)
        => new(
            $"The outbox outcome of {TrackingDiagnostics.NameOf(dispatch, events)} "
                + $"{dispatch.MessageId} is unknown: the provider could not tell whether the "
                + "transaction that staged the message wrote it, for example after a rollback to "
                + "a savepoint. The tracker cannot say whether the message was published, sent or "
                + "scheduled. Read the database to check for the message or its effect.",
            TrackingDiagnostics.Format(events));

    public static MessageTrackingException WaitAborted(
        string description,
        TrackedMessage failure,
        IEnumerable<TrackedMessage> events)
        => new(
            $"Stopped waiting for {description}: {TrackingDiagnostics.Describe(failure)}: "
                + TrackingDiagnostics.Describe(failure.Error!) + ".",
            TrackingDiagnostics.Format(events.ToArray()),
            failure.Error);

    public static MessageTrackingException RunAlreadyOpen(IEnumerable<TrackedMessage> events)
        => new(
            "Another run is open on this tracker. An exclusive run holds everything the tracker "
                + "records while it is open, so it cannot overlap another run. Await the open run "
                + "first, or set TestRunOptions.Attribution to RunAttribution.Causal on every run "
                + "that overlaps.",
            TrackingDiagnostics.Format(events.ToArray()));

    public static MessageTrackingException ExclusiveRunOpen(IEnumerable<TrackedMessage> events)
        => new(
            "An exclusive run is open on this tracker, so a causal run cannot start. Await the "
                + "exclusive run first, or set TestRunOptions.Attribution to "
                + "RunAttribution.Causal on every run that overlaps.",
            TrackingDiagnostics.Format(events.ToArray()));

    public static MessageTrackingException WorkLeftRunning(
        string executing,
        IReadOnlyCollection<TrackedMessage> outside,
        int count)
        => new(
            "Work that an earlier run left running when it ended is still running. A run cannot "
                + "start until that work has finished.",
            "Still running:" + Environment.NewLine + executing
                + (count == 0 ? string.Empty : FormatOutside(outside, count)));

    public static MessageTrackingException WorkOutsideRuns(
        IReadOnlyCollection<TrackedMessage> outside,
        int count)
        => new(
            "Work was recorded outside a run, so no run waited for it or checked its failures. "
                + "Start it inside RunAsync or ContinueAsync, or keep the run that causes it "
                + "open until the work has finished.",
            FormatOutside(outside, count));

    private static string FormatOutside(IReadOnlyCollection<TrackedMessage> outside, int count)
        => TrackingDiagnostics.Format(outside)
            + (count > outside.Count
                ? $"({count - outside.Count} later events omitted)" + Environment.NewLine
                : string.Empty);

    public static ArgumentException IncludeNeedsCausalRun()
        => new(
            "TestRunOptions.Include selects the roots of a causal run. An exclusive run holds "
                + "everything the tracker records, so remove Include or set "
                + "TestRunOptions.Attribution to RunAttribution.Causal.",
            "options");

    public static ArgumentException AttributionChanged(RunAttribution attribution)
        => new(
            $"The run is {attribution} and a continuation keeps its attribution. Set "
                + $"TestRunOptions.Attribution to RunAttribution.{attribution} or continue "
                + "without options.",
            "options");

    public static MessageTrackingException HistoryLost(int capacity)
        => new(
            $"The observation exceeds the tracker's {capacity} event capacity. "
                + "Increase capacity or use a more recent checkpoint.",
            string.Empty);

    public static ArgumentException InvalidCheckpoint()
        => new("Use a checkpoint created by this tracker.", "checkpoint");
}
