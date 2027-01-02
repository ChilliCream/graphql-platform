using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Mocha.Testing;

/// <summary>
/// Describes the messages of a host and renders its pending work and its failures: one entry per
/// message, with one line per handler or other thing that keeps it pending, or per failed attempt.
/// </summary>
internal sealed class HarnessTree
{
    /// <summary>
    /// What the text says that was done with a scheduled message.
    /// </summary>
    public const string ScheduledVerb = "scheduled";

    /// <summary>
    /// What the text says that was done with a message that a transaction only cancelled.
    /// </summary>
    public const string CancelledVerb = "cancelled";

    private const string BeingSent = "being sent";

    private readonly Dictionary<string, Message> _messages = [];

    // What the handler of each delivery does. A delivery without a state waits for its next retry.
    private readonly Dictionary<DeliveryKey, HandlerState?> _handlers = [];

    public void Observe(HarnessEvent item)
    {
        Describe(item);

        if (item is not { Source: { } source, DeliveryId: { } id })
        {
            return;
        }

        var delivery = new DeliveryKey(source, id);

        if (item.Stage == HarnessStage.ReceiveEnded)
        {
            _handlers.Remove(delivery);
            return;
        }

        switch (item.Delivery)
        {
            case MessageDeliveryKind.AttemptStarted:
                // The time in the text is real time, so it is not read from the clock of the host.
                _handlers[delivery] = new RunningAttempt(
                    item.Consumer?.Name,
                    item.Attempt,
                    Stopwatch.GetTimestamp());
                break;

            case MessageDeliveryKind.AttemptSucceeded or MessageDeliveryKind.AttemptFailed:
                _handlers.Remove(delivery);
                break;

            case MessageDeliveryKind.Retrying when item.Parked == ParkedDeliveryKind.Retry:
                _handlers[delivery] = null;
                break;

            case MessageDeliveryKind.BatchWaiting:
                _handlers[delivery] =
                    new CollectingBatch(item.Consumer?.Name, item.DueTime!.Value);
                break;
        }
    }

    public void Clear()
    {
        _messages.Clear();
        _handlers.Clear();
    }

    public Message MessageOf(HarnessEvent item)
        => _messages.GetValueOrDefault(KeyOf(item))
            ?? new Message(
                int.MaxValue,
                "unknown message",
                "sent",
                Sender: null,
                IsReceived: true,
                IsRequest: false);

    /// <summary>
    /// Renders the pending work of the hosts, and the parked messages that hold it back, one host
    /// after the other.
    /// </summary>
    public static string Render(IReadOnlyList<HostWork> hosts, DateTimeOffset now)
    {
        var trees = hosts.Select(h => h.Tree).ToArray();
        var received = hosts
            .SelectMany(h => h.Pending)
            .Where(p => p.Kind == PendingWorkKind.Receive)
            .Select(p => (p.Event.Source, p.Event.DeliveryId))
            .ToHashSet();

        var text = new StringBuilder();

        foreach (var host in hosts)
        {
            var messages = host
                .Pending
                // The line of the running receive covers the copy that it took from the queue.
                .Where(p => p.Kind != PendingWorkKind.QueuedCopy
                    || !received.Contains((p.Event.Address, p.Event.DeliveryId)))
                .Select(p => (p.Event, Line: host.Tree.LineOf(p, now)))
                .Concat(host.Holding.Select(p => (p.Event, Line: LineOf(p, now))))
                .GroupBy(p => KeyOf(p.Event))
                .Select(g => (Work: g, Described: Describe(trees, g.First().Event)))
                .OrderBy(m => m.Described.Tree)
                .ThenBy(m => m.Described.Message.Order);

            foreach (var (work, described) in messages)
            {
                var label = host.Name is null ? "" : $"[{host.Name}] ";
                AppendMessage(text, label, described.Message);

                var all = work.Select(p => p.Line).ToList();
                var lines = all.Where(l => l != BeingSent).Order(StringComparer.Ordinal).ToList();

                // A dispatch and the send of its transport are one line.
                if (all.Contains(BeingSent))
                {
                    lines.Add(BeingSent);
                }

                for (var i = 0; i < lines.Count; i++)
                {
                    text.Append(i < lines.Count - 1 ? "\n  ├─ " : "\n  └─ ").Append(lines[i]);
                }
            }
        }

        return text.ToString().TrimStart('\n');
    }

    /// <summary>
    /// Describes the message of the event with the first tree whose host made its bus call, or
    /// else the first that knows it, and tells which tree that is.
    /// </summary>
    public static (Message Message, int Tree) Describe(
        IReadOnlyList<HarnessTree> trees,
        HarnessEvent item)
    {
        var key = KeyOf(item);
        (Message, int)? received = null;

        for (var i = 0; i < trees.Count; i++)
        {
            if (!trees[i]._messages.TryGetValue(key, out var message))
            {
                continue;
            }

            if (!message.IsReceived)
            {
                return (message, i);
            }

            received ??= (message, i);
        }

        return received ?? (trees[0].MessageOf(item), 0);
    }

    /// <summary>
    /// Renders the parked messages in the order they are due, with the time from now until then.
    /// </summary>
    public string Render(IReadOnlyList<ParkedWork> parked, DateTimeOffset now)
    {
        if (parked.Count == 0)
        {
            return "Nothing is parked.";
        }

        var lines = parked
            .OrderBy(p => p.Due)
            .ThenBy(p => MessageOf(p.Event).Order)
            .Select(
                p => $"  {MessageOf(p.Event).Type}  {NameOf(p.Kind)}, "
                    + $"due in {Format(p.Due - now)}");

        return $"Parked instead:\n\n{string.Join('\n', lines)}";
    }

    /// <summary>
    /// Renders failed attempts, and dead letters and dropped messages without one, with their
    /// exceptions, or the messages that matched no handler.
    /// </summary>
    public string Render(IReadOnlyList<AttemptEntry> entries)
    {
        var messages = entries
            .GroupBy(f => KeyOf(f.Event))
            .OrderBy(g => MessageOf(g.First().Event).Order);

        var text = new StringBuilder();

        foreach (var message in messages)
        {
            AppendMessage(text, label: "", NamedMessageOf(message.First()));

            // No attempt of a handler failed for a dead letter or a dropped message, so it has no
            // line of its own.
            foreach (var lost in message.Where(e => !HasOwnLine(e)))
            {
                AppendException(text, "     ", lost.Exception);
            }

            var own = message.Where(HasOwnLine).ToList();

            for (var i = 0; i < own.Count; i++)
            {
                var isLast = i == own.Count - 1;
                var entry = own[i];
                text.Append(isLast ? "\n  └─ " : "\n  ├─ ")
                    .Append(
                        entry.Kind == AttemptKind.Skipped
                            ? HarnessText.SkippedLine
                            : $"{entry.Event.Consumer!.Name}  failed, attempt {entry.Attempt}");
                AppendException(text, isLast ? "     " : "  │  ", entry.Exception);
            }
        }

        return text.ToString().TrimStart('\n');
    }

    private static bool HasOwnLine(AttemptEntry entry)
        => entry.Kind is AttemptKind.Failed or AttemptKind.Skipped;

    // A skipped message that cannot be read is named as its envelope says.
    private Message NamedMessageOf(AttemptEntry entry)
    {
        var message = MessageOf(entry.Event);

        return entry is { Kind: AttemptKind.Skipped, Message: null, Envelope.MessageType: { } type }
            ? message with { Type = type }
            : message;
    }

    private static void AppendMessage(StringBuilder text, string label, Message message)
    {
        var sender = message.Sender is null ? "outside a handler" : $"by {message.Sender}";
        text.Append($"\n  {label}{message.Type}  {message.Verb} {sender}");
    }

    private static void AppendException(StringBuilder text, string indent, Exception? exception)
    {
        if (exception is null)
        {
            return;
        }

        foreach (var line in exception.ToString().ReplaceLineEndings("\n").Split('\n'))
        {
            text.Append('\n').Append(indent).Append(line);
        }
    }

    private void Describe(HarnessEvent item)
    {
        var key = KeyOf(item);
        var known = _messages.GetValueOrDefault(key);
        var order = known?.Order ?? _messages.Count;

        if (item.Origin is { } origin)
        {
            _messages[key] = new Message(
                order,
                MessageTypeName.Format(origin.Message.GetType()),
                VerbOf(origin.Kind, origin.IsScheduled),
                item.Sender?.Name,
                IsReceived: false,
                IsRequest: origin.Kind == MessageKind.Request);
        }
        else if (known is null && item.Envelope is { MessageType: { } identity } envelope)
        {
            // No bus call of this host sent the message, so only the envelope describes it.
            var kind = envelope.Headers?.GetMessageKind();

            _messages[key] = new Message(
                order,
                identity,
                VerbOf(kind, envelope.ScheduledTime is not null),
                Sender: null,
                IsReceived: true,
                IsRequest: kind == MessageKind.Request);
        }
    }

    private string LineOf(PendingWork work, DateTimeOffset now)
    {
        var item = work.Event;

        return work.Kind switch
        {
            PendingWorkKind.Dispatch or PendingWorkKind.Send => BeingSent,
            PendingWorkKind.Outbox => item.Exception is { } failure
                ? "committed to the outbox, not sent; the relay failed: "
                    + HarnessText.OneLine(failure)
                : "committed to the outbox, not sent",
            PendingWorkKind.Receive => ReceiveLineOf(item, now),
            PendingWorkKind.Redelivery => "being delivered again",
            PendingWorkKind.Scheduled => ScheduledLineOf(item),
            _ => item.DueTime is { } due ? DueSince(due) : QueuedOn(item.Address)
        };
    }

    // A message whose scheduling is not known has no due time.
    private static string ScheduledLineOf(HarnessEvent item)
    {
        var line = item.DueTime is { } due ? DueSince(due) : "due, not delivered";

        return item.Exception is { } failure
            ? $"{line}; the send failed: {HarnessText.OneLine(failure)}"
            : line;
    }

    private static string DueSince(DateTimeOffset due)
        => $"due since {due.UtcDateTime:O}, not delivered";

    private string ReceiveLineOf(HarnessEvent item, DateTimeOffset now)
    {
        if (item is not { Source: { } source, DeliveryId: { } id }
            || !_handlers.TryGetValue(new(source, id), out var state))
        {
            return QueuedOn(item.Source);
        }

        return state switch
        {
            RunningAttempt attempt => $"{attempt.Handler}  running for "
                + $"{Seconds(Stopwatch.GetElapsedTime(attempt.StartedAt))} s, "
                + $"attempt {attempt.Number}",
            CollectingBatch batch => $"{batch.Handler}  collecting a batch, "
                + $"due in {Seconds(batch.Due - now)} s",
            _ => "retry waiting"
        };
    }

    // A time that has passed counts as zero.
    private static string Seconds(TimeSpan time)
        => Math.Max(time.TotalSeconds, 0).ToString("0.0", CultureInfo.InvariantCulture);

    private static string LineOf(ParkedWork parked, DateTimeOffset now)
    {
        // A relay holds no place of an endpoint, but rows wait for it.
        if (parked.Kind == ParkedDeliveryKind.OutboxRelay)
        {
            return $"outbox relay parked, due in {Format(parked.Due - now)}";
        }

        var waits = parked.Kind switch
        {
            ParkedDeliveryKind.Retry => "retry waiting",
            ParkedDeliveryKind.CircuitBreaker => "waiting at an open circuit breaker",
            ParkedDeliveryKind.Batch => "collecting a batch",
            _ => "waiting for a reply"
        };

        return $"{waits}, holds a place of '{QueueName(parked.Queue)}'";
    }

    private static string NameOf(ParkedDeliveryKind? kind)
        => kind switch
        {
            ParkedDeliveryKind.Retry => "retry",
            ParkedDeliveryKind.Redelivery => "redelivery",
            ParkedDeliveryKind.Scheduled => "scheduled",
            ParkedDeliveryKind.CircuitBreaker => "circuit breaker",
            ParkedDeliveryKind.OutboxRelay => "outbox relay",
            ParkedDeliveryKind.Batch => "batch",
            _ => "request timeout"
        };

    // The units from days to seconds that are not zero, or milliseconds below one second.
    private static string Format(TimeSpan time)
    {
        if (time < TimeSpan.FromSeconds(1))
        {
            return $"{Math.Ceiling(time.TotalMilliseconds)} ms";
        }

        var rounded = TimeSpan.FromSeconds(Math.Round(time.TotalSeconds));
        var parts = new[]
        {
            (Value: rounded.Days, Unit: "d"),
            (Value: rounded.Hours, Unit: "h"),
            (Value: rounded.Minutes, Unit: "min"),
            (Value: rounded.Seconds, Unit: "s")
        };

        return string.Join(
            ' ',
            parts.Where(p => p.Value > 0).Select(p => $"{p.Value} {p.Unit}"));
    }

    private static string QueuedOn(string? address) => $"queued on '{QueueName(address)}'";

    private static string QueueName(string? address)
        => Uri.UnescapeDataString(address?.Split('/')[^1] ?? "");

    /// <summary>
    /// What tells the messages of the events apart.
    /// </summary>
    public static string KeyOf(HarnessEvent item) => item.MessageId ?? item.DeliveryId ?? "";

    private static string VerbOf(string? kind, bool isScheduled)
    {
        if (isScheduled)
        {
            return ScheduledVerb;
        }

        return kind switch
        {
            MessageKind.Publish => "published",
            MessageKind.Request => "requested",
            MessageKind.Reply or MessageKind.Fault => "replied",
            _ => "sent"
        };
    }

    /// <summary>
    /// What the harness knows about one message. A null sender means that no handler sent it, a
    /// received message is one that no bus call of the host sent, and a request is answered.
    /// </summary>
    internal sealed record Message(
        int Order,
        string Type,
        string Verb,
        string? Sender,
        bool IsReceived,
        bool IsRequest);

    /// <summary>
    /// The work of one host that a text lists, with the tree that knows its messages. A null name
    /// leaves the host unnamed.
    /// </summary>
    internal sealed record HostWork(
        HarnessTree Tree,
        string? Name,
        IReadOnlyList<PendingWork> Pending,
        IReadOnlyList<ParkedWork> Holding);

    private abstract record HandlerState(string? Handler);

    private sealed record RunningAttempt(string? Handler, int? Number, long StartedAt)
        : HandlerState(Handler);

    private sealed record CollectingBatch(string? Handler, DateTimeOffset Due)
        : HandlerState(Handler);

    private readonly record struct DeliveryKey(string Source, string DeliveryId);
}
