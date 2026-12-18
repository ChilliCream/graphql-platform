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
public sealed class MessageTrackingResult : ITrackedMessages, ITimelineFacts
{
    private readonly ImmutableArray<TrackedMessage> _events;
    private readonly Func<TrackedMessage, bool>? _filter;

    internal MessageTrackingResult(
        ImmutableArray<TrackedMessage> events,
        Func<TrackedMessage, bool>? filter = null)
    {
        _events = events;
        _filter = filter;
        var timeline = filter is null ? events : [.. events.Where(filter)];
        Timeline = timeline;
        Facts = TimelineIndex.Facts(events);
        Dispatched = TimelineIndex.Dispatched(timeline, Facts);
        Consumed = TimelineIndex.Consumed(events, timeline);
        Failed = TimelineIndex.Failed(timeline);
    }

    public IReadOnlyList<TrackedMessage> Timeline { get; }

    /// <summary>Completed dispatches, without messages that an outbox rolled back.</summary>
    public IReadOnlyList<TrackedMessage> Dispatched { get; }

    public IReadOnlyList<TrackedMessage> Consumed { get; }

    public IReadOnlyList<TrackedMessage> Failed { get; }

    TimelineFacts ITimelineFacts.Facts => Facts;

    private TimelineFacts Facts { get; }

    /// <summary>Filters the entire timeline to a single conversation.</summary>
    public MessageTrackingResult ForConversation(string conversationId)
    {
        ArgumentException.ThrowIfNullOrEmpty(conversationId);
        var filter = _filter;
        return new(
            _events,
            m => (filter is null || filter(m)) && m.ConversationId == conversationId);
    }

    public string ToDiagnosticString() => TrackingDiagnostics.Format(Timeline);
}

/// <summary>Queries over completed attempts and independently observed delivery decisions.</summary>
public static class TrackedMessageExtensions
{
    public static IReadOnlyList<TrackedMessage> Published<T>(this ITrackedMessages source)
        => source.Published<T>(null);

    public static IReadOnlyList<TrackedMessage> Sent<T>(this ITrackedMessages source)
        => source.Sent<T>(null);

    public static IReadOnlyList<TrackedMessage> Scheduled<T>(this ITrackedMessages source)
        => source.Scheduled<T>(null);

    public static IReadOnlyList<TrackedMessage> Staged<T>(this ITrackedMessages source)
        => InOutbox<T>(source, source.Dispatched, null, MessageDeliveryKind.OutboxStaged);

    public static IReadOnlyList<TrackedMessage> Committed<T>(this ITrackedMessages source)
        => source.Committed<T>(null);

    public static IReadOnlyList<TrackedMessage> RolledBack<T>(this ITrackedMessages source)
        => InOutbox<T>(
            source,
            source.Timeline.Where(m => m.Stage == MessageStage.Dispatched),
            null,
            MessageDeliveryKind.OutboxRolledBack);

    public static IReadOnlyList<TrackedMessage> ReachedTransport<T>(this ITrackedMessages source)
        => source.ReachedTransport<T>(null);

    public static IReadOnlyList<TrackedMessage> Consumed<T>(this ITrackedMessages source)
        => source.Consumed.Where(m => m.Message is T).ToArray();

    public static IReadOnlyList<TrackedMessage> Failed<T>(this ITrackedMessages source)
        => source.Failed.Where(m => m.Message is T || m.MessageType == typeof(T)).ToArray();

    public static IReadOnlyList<TrackedMessage> Deliveries(
        this ITrackedMessages source,
        MessageDeliveryKind kind)
        => source.Timeline.Where(m => m.Delivery == kind).ToArray();

    internal static TrackedMessage[] Published<T>(this ITrackedMessages source, Func<T, bool>? predicate)
        => source.Dispatched<T>(
            predicate,
            m => m.Kind == MessageKind.Publish && m.ScheduledTime is null);

    internal static TrackedMessage[] Sent<T>(this ITrackedMessages source, Func<T, bool>? predicate)
        => source.Dispatched<T>(predicate, m => m.Kind == MessageKind.Send && m.ScheduledTime is null);

    internal static TrackedMessage[] Scheduled<T>(this ITrackedMessages source, Func<T, bool>? predicate)
        => source.Dispatched<T>(predicate, m => m.ScheduledTime is not null);

    internal static TrackedMessage[] Committed<T>(this ITrackedMessages source, Func<T, bool>? predicate)
        => InOutbox(source, source.Dispatched, predicate, MessageDeliveryKind.OutboxCommitted);

    internal static TrackedMessage[] ReachedTransport<T>(
        this ITrackedMessages source,
        Func<T, bool>? predicate)
    {
        var sent = Facts(source).Sent;
        return source.Dispatched
            .Where(m => m.Message is T t
                && (predicate is null || predicate(t))
                && m.MessageId is { } id
                && sent.Contains(id))
            .ToArray();
    }

    internal static TrackedMessage[] Dispatched<T>(
        this ITrackedMessages source,
        Func<T, bool>? predicate,
        Func<TrackedMessage, bool>? selects = null)
    {
        var facts = Facts(source);
        var dispatched = new List<TrackedMessage>();
        foreach (var dispatch in source.Dispatched)
        {
            if (dispatch.Message is T t
                && (selects is null || selects(dispatch))
                && (predicate is null || predicate(t)))
            {
                StateOf(source, facts, dispatch);
                dispatched.Add(dispatch);
            }
        }

        return [.. dispatched];
    }

    private static TrackedMessage[] InOutbox<T>(
        ITrackedMessages source,
        IEnumerable<TrackedMessage> dispatches,
        Func<T, bool>? predicate,
        MessageDeliveryKind state)
    {
        var facts = Facts(source);
        return dispatches
            .Where(m => m.Message is T t
                && (predicate is null || predicate(t))
                && StateOf(source, facts, m) == state)
            .ToArray();
    }

    private static MessageDeliveryKind? StateOf(
        ITrackedMessages source,
        TimelineFacts facts,
        TrackedMessage dispatch)
    {
        if (dispatch.MessageId is not { } id || !facts.OutboxStates.TryGetValue(id, out var state))
        {
            return null;
        }

        if (state == MessageDeliveryKind.OutboxOutcomeUnknown)
        {
            throw ThrowHelper.OutboxOutcomeUnknown(dispatch, source.Timeline);
        }

        return state;
    }

    private static TimelineFacts Facts(ITrackedMessages source)
        => source is ITimelineFacts indexed ? indexed.Facts : TimelineIndex.Facts(source.Timeline);
}
