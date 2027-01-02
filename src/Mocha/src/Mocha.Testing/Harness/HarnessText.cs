using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Mocha.Events;
using Mocha.Middlewares;

namespace Mocha.Testing;

/// <summary>
/// Renders what the harness recorded as a tree that is the same on every run: each message with
/// its content, the attempts of its handlers and below them what those handlers sent.
/// </summary>
internal static class HarnessText
{
    // A longer chain continues as a new tree. Without a limit the indentation alone makes the
    // text grow with the square of the length of the chain.
    private const int MaxDepth = 50;

    /// <summary>
    /// The line of a delivery that matched no handler.
    /// </summary>
    public const string SkippedLine = "skipped, no handler matched";

    private static readonly JsonWriterOptions s_oneLine =
        new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Render(
        IReadOnlyList<OutgoingMessage> outgoing,
        IReadOnlyList<AttemptEntry> attempts,
        HarnessTree tree)
    {
        var entries = attempts.ToLookup(e => HarnessTree.KeyOf(e.Event));
        var sentIds = outgoing.Select(IdOf).ToHashSet();

        // A sender comes before what its handlers sent: first the messages without a record of
        // their send, then the others in the order of their sends.
        List<Node> nodes =
        [
            .. entries.Where(g => !sentIds.Contains(g.Key)).Select(g => new Node(g.Key, null)),
            .. outgoing.Select(o => new Node(IdOf(o), o))
        ];

        // Messages that share an id also share their attempts, which the first of them shows.
        var first = new Dictionary<string, int>();
        for (var i = 0; i < nodes.Count; i++)
        {
            first.TryAdd(nodes[i].Id, i);
        }

        // The attempt that each message is below, or null for the root of a tree. A sender comes
        // first, so its depth is known.
        var parents = new AttemptEntry?[nodes.Count];
        var depths = new int[nodes.Count];
        // The sender of a message whose cause is no message of the tree, as that of a batch.
        var senders = new string?[nodes.Count];
        for (var i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].Sent is not { Sender: { } sender, Envelope.CausationId: var cause })
            {
                continue;
            }

            if (cause is null || !first.TryGetValue(cause, out var parent))
            {
                senders[i] = sender.Name;
            }
            else if (parent < i
                && depths[parent] + 1 < MaxDepth
                && LastAttemptOf(sender, entries[cause]) is { } attempt)
            {
                parents[i] = attempt;
                depths[i] = depths[parent] + 1;
            }
        }

        var below = new Dictionary<AttemptEntry, List<string>>(ReferenceEqualityComparer.Instance);
        var roots = new List<string>();

        // From the last to the first, so that everything below a message is rendered before it.
        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            var node = nodes[i];
            var text = MessageText(
                node,
                senders[i],
                first[node.Id] == i ? [.. entries[node.Id]] : [],
                below,
                tree);

            if (parents[i] is { } attempt)
            {
                if (!below.TryGetValue(attempt, out var sent))
                {
                    below[attempt] = sent = [];
                }

                sent.Add(text);
            }
            else
            {
                roots.Add(text);
            }
        }

        return roots.Count == 0
            ? "Nothing was recorded."
            : string.Join('\n', roots.Order(StringComparer.Ordinal));
    }

    private static string MessageText(
        Node node,
        string? sender,
        AttemptEntry[] entries,
        Dictionary<AttemptEntry, List<string>> below,
        HarnessTree tree)
    {
        var message = node.Sent?.Message
            ?? entries.Select(e => e.Message).FirstOrDefault(m => m is not null);
        var envelope = node.Sent?.Envelope
            ?? entries.Select(e => e.Envelope).FirstOrDefault(e => e is { Body.Length: > 0 });

        var attempts = entries
            .Where(IsAttempt)
            .Select(
                e => (
                    Entry: e,
                    // Removed, so that the texts of a tree are not kept once per level.
                    Text: below.Remove(e, out var sent)
                        ? Block(AttemptText(e), sent.Order(StringComparer.Ordinal))
                        : AttemptText(e)))
            .OrderBy(a => a.Entry.Event.Consumer!.Name, StringComparer.Ordinal)
            .ThenBy(a => a.Entry.Attempt)
            .ThenBy(a => a.Text, StringComparer.Ordinal)
            .Select(a => a.Text);

        var others = entries
            .Where(e => !IsAttempt(e))
            .Select(
                e => e.Kind == AttemptKind.Skipped ? SkippedLine : "moved to the error queue")
            .Order(StringComparer.Ordinal);

        var type = message is null
            ? tree.MessageOf(entries[0].Event).Type
            : MessageTypeName.Format(message.GetType());
        var head = $"{type}  {VerbOf(node, sender, entries, tree)}";

        if (ContentOf(message, envelope) is { } content)
        {
            head += $"\n  {content}";
        }

        return Block(head, attempts.Concat(others));
    }

    private static string VerbOf(
        Node node,
        string? sender,
        AttemptEntry[] entries,
        HarnessTree tree)
    {
        if (node.Sent is { } sent)
        {
            var kind = sent.Kind.ToString().ToLowerInvariant();
            var verb = sender is null ? kind : $"{kind} by {sender}";

            return sent is { ViaOutbox: true, Kind: OutgoingKind.Published or OutgoingKind.Sent }
                ? $"{verb}, via outbox"
                : verb;
        }

        // A bus call of this host can be unrecorded, as for an acknowledgement of the bus.
        var described = tree.MessageOf(entries[0].Event);
        return described.IsReceived ? "received" : described.Verb;
    }

    private static string AttemptText(AttemptEntry attempt)
    {
        var outcome = attempt.Kind == AttemptKind.Failed ? "failed" : "consumed";
        var text = new StringBuilder(
            $"{attempt.Event.Consumer!.Name}  {outcome}, attempt {attempt.Attempt}");

        if (attempt.Transition is { } transition)
        {
            text.Append($"\n  moved from {transition.From} to {transition.To}");
        }

        if (attempt.Exception is { } exception)
        {
            var type = exception.GetType();
            var scope = type.Namespace is { } name ? $"{name}." : "";
            var description =
                $"{scope}{MessageTypeName.Format(type)}: {ExceptionMessageOf(exception)}";

            foreach (var line in description.ReplaceLineEndings("\n").Split('\n'))
            {
                text.Append("\n  ").Append(line);
            }
        }

        return text.ToString();
    }

    /// <summary>
    /// The message of an exception on one line.
    /// </summary>
    public static string OneLine(Exception exception)
        => string.Join(
            ' ',
            ExceptionMessageOf(exception)
                .ReplaceLineEndings("\n")
                .Split(
                    '\n',
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    // The getter is code of the application, which must not fail the text.
    private static string ExceptionMessageOf(Exception exception)
    {
        try
        {
            return exception.Message;
        }
        catch (Exception)
        {
            return "(the exception message cannot be read)";
        }
    }

    private static AttemptEntry? LastAttemptOf(
        Consumer handler,
        IEnumerable<AttemptEntry> entries)
        => entries
            .Where(e => IsAttempt(e) && e.Event.Consumer == handler)
            .OrderBy(e => e.Attempt)
            .ThenBy(AttemptText, StringComparer.Ordinal)
            .LastOrDefault();

    // The content of the messages of the bus holds its ids, which differ on every run.
    private static string? ContentOf(object? message, MessageEnvelope? envelope)
    {
        if (envelope is null
            || message?.GetType().Assembly == typeof(AcknowledgedEvent).Assembly
            || MessageContentType.Parse(envelope.ContentType) != MessageContentType.Json)
        {
            return null;
        }

        try
        {
            using var body = JsonDocument.Parse(envelope.Body);
            var line = new ArrayBufferWriter<byte>();

            using (var writer = new Utf8JsonWriter(line, s_oneLine))
            {
                body.RootElement.WriteTo(writer);
            }

            return Encoding.UTF8.GetString(line.WrittenSpan);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // The body is whatever the sender wrote.
            return null;
        }
    }

    private static string Block(string head, IEnumerable<string> children)
    {
        var text = new StringBuilder(head);
        var all = children.ToList();

        for (var i = 0; i < all.Count; i++)
        {
            var isLast = i == all.Count - 1;
            text.Append(isLast ? "\n└─ " : "\n├─ ")
                .Append(all[i].Replace("\n", isLast ? "\n   " : "\n│  "));
        }

        return text.ToString();
    }

    private static bool IsAttempt(AttemptEntry entry)
        => entry.Kind is AttemptKind.Consumed or AttemptKind.Failed;

    private static string IdOf(OutgoingMessage message) => message.Envelope.MessageId ?? "";

    /// <summary>
    /// One message of the tree. A message without a record of its send has no sender.
    /// </summary>
    private sealed record Node(string Id, OutgoingMessage? Sent);
}
