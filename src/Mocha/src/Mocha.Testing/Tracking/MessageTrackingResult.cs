using System.Collections.Immutable;

namespace Mocha.Testing;

/// <summary>A stable view of pipeline operations from one observation interval.</summary>
public interface ITrackedMessages
{
    IReadOnlyList<TrackedMessage> Timeline { get; }
    IReadOnlyList<TrackedMessage> Dispatched { get; }
    IReadOnlyList<TrackedMessage> Consumed { get; }
    IReadOnlyList<TrackedMessage> Failed { get; }
}

/// <summary>Events between two positions in a tracker's history. Payloads are held by reference.</summary>
public sealed class MessageTrackingResult : ITrackedMessages
{
    internal MessageTrackingResult(ImmutableArray<TrackedMessage> timeline)
    {
        Timeline = timeline;
        Dispatched = TimelineIndex.Dispatched(timeline);
        Consumed = TimelineIndex.Consumed(timeline);
        Failed = TimelineIndex.Failed(timeline);
    }

    public IReadOnlyList<TrackedMessage> Timeline { get; }

    /// <summary>Successful logical dispatches, including messages staged in an outbox.</summary>
    public IReadOnlyList<TrackedMessage> Dispatched { get; }

    public IReadOnlyList<TrackedMessage> Consumed { get; }

    public IReadOnlyList<TrackedMessage> Failed { get; }

    /// <summary>Filters the entire timeline to a single conversation.</summary>
    public MessageTrackingResult ForConversation(string conversationId)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);
        return new(Timeline.Where(m => m.ConversationId == conversationId).ToImmutableArray());
    }

    public string ToDiagnosticString() => TrackingDiagnostics.Format(Timeline);
}

/// <summary>Queries over completed attempts and independently observed delivery decisions.</summary>
public static class TrackedMessageExtensions
{
    public static IReadOnlyList<TrackedMessage> Published<T>(this ITrackedMessages source)
        => Delivered<T>(source, MessageKind.Publish);

    public static IReadOnlyList<TrackedMessage> Sent<T>(this ITrackedMessages source)
        => Delivered<T>(source, MessageKind.Send);

    public static IReadOnlyList<TrackedMessage> Scheduled<T>(this ITrackedMessages source)
    {
        var outbox = OutboxStates(source);
        return source.Dispatched
            .Where(m => m.Message is T && m.ScheduledTime is not null && IsReleased(outbox, m))
            .ToArray();
    }

    public static IReadOnlyList<TrackedMessage> Staged<T>(this ITrackedMessages source)
    {
        var outbox = OutboxStates(source);
        return source.Dispatched
            .Where(m => m.Message is T && m.MessageId is { } id
                && outbox.TryGetValue(id, out var state)
                && state == MessageDeliveryKind.OutboxStaged)
            .ToArray();
    }

    public static IReadOnlyList<TrackedMessage> RolledBack<T>(this ITrackedMessages source)
    {
        var outbox = OutboxStates(source);
        return source.Dispatched
            .Where(m => m.Message is T && m.MessageId is { } id
                && outbox.TryGetValue(id, out var state)
                && state == MessageDeliveryKind.OutboxRolledBack)
            .ToArray();
    }

    public static IReadOnlyList<TrackedMessage> Consumed<T>(this ITrackedMessages source)
        => source.Consumed.Where(m => m.Message is T).ToArray();

    public static IReadOnlyList<TrackedMessage> Failed<T>(this ITrackedMessages source)
        => source.Failed.Where(m => m.Message is T || m.MessageType == typeof(T)).ToArray();

    public static IReadOnlyList<TrackedMessage> Deliveries(
        this ITrackedMessages source,
        MessageDeliveryKind kind)
        => source.Timeline.Where(m => m.Delivery == kind).ToArray();

    private static TrackedMessage[] Delivered<T>(ITrackedMessages source, string kind)
    {
        var outbox = OutboxStates(source);
        return source.Dispatched
            .Where(m => m.Kind == kind
                && m.Message is T
                && m.ScheduledTime is null
                && IsReleased(outbox, m))
            .ToArray();
    }

    private static bool IsReleased(
        Dictionary<string, MessageDeliveryKind> outbox,
        TrackedMessage dispatch)
        => dispatch.MessageId is not { } id
            || !outbox.TryGetValue(id, out var state)
            || state == MessageDeliveryKind.OutboxCommitted;

    private static Dictionary<string, MessageDeliveryKind> OutboxStates(ITrackedMessages source)
    {
        var states = new Dictionary<string, MessageDeliveryKind>(StringComparer.Ordinal);
        foreach (var item in source.Timeline)
        {
            if (item is
                {
                    Delivery: MessageDeliveryKind.OutboxStaged
                        or MessageDeliveryKind.OutboxCommitted
                        or MessageDeliveryKind.OutboxRolledBack,
                    MessageId: { } id
                })
            {
                states[id] = item.Delivery.Value;
            }
        }

        return states;
    }
}
