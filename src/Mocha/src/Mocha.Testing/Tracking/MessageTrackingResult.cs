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
        Dispatched = TimelineIndex.Dispatched(timeline);
        Consumed = TimelineIndex.Consumed(events, timeline);
        Failed = TimelineIndex.Failed(timeline);
        OutboxStates = TimelineIndex.OutboxStates(events);
    }

    public IReadOnlyList<TrackedMessage> Timeline { get; }

    /// <summary>Successful logical dispatches, including messages staged in an outbox.</summary>
    public IReadOnlyList<TrackedMessage> Dispatched { get; }

    public IReadOnlyList<TrackedMessage> Consumed { get; }

    public IReadOnlyList<TrackedMessage> Failed { get; }

    internal Dictionary<string, MessageDeliveryKind> OutboxStates { get; }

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
        => Released<T>(source, m => m.Kind == MessageKind.Publish && m.ScheduledTime is null);

    public static IReadOnlyList<TrackedMessage> Sent<T>(this ITrackedMessages source)
        => Released<T>(source, m => m.Kind == MessageKind.Send && m.ScheduledTime is null);

    public static IReadOnlyList<TrackedMessage> Scheduled<T>(this ITrackedMessages source)
        => Released<T>(source, m => m.ScheduledTime is not null);

    public static IReadOnlyList<TrackedMessage> Staged<T>(this ITrackedMessages source)
        => InOutbox<T>(source, MessageDeliveryKind.OutboxStaged);

    public static IReadOnlyList<TrackedMessage> RolledBack<T>(this ITrackedMessages source)
        => InOutbox<T>(source, MessageDeliveryKind.OutboxRolledBack);

    public static IReadOnlyList<TrackedMessage> Consumed<T>(this ITrackedMessages source)
        => source.Consumed.Where(m => m.Message is T).ToArray();

    public static IReadOnlyList<TrackedMessage> Failed<T>(this ITrackedMessages source)
        => source.Failed.Where(m => m.Message is T || m.MessageType == typeof(T)).ToArray();

    public static IReadOnlyList<TrackedMessage> Deliveries(
        this ITrackedMessages source,
        MessageDeliveryKind kind)
        => source.Timeline.Where(m => m.Delivery == kind).ToArray();

    private static TrackedMessage[] Released<T>(
        ITrackedMessages source,
        Func<TrackedMessage, bool> selects)
    {
        var outbox = OutboxStates(source);
        var released = new List<TrackedMessage>();
        foreach (var dispatch in source.Dispatched)
        {
            if (dispatch.Message is not T || !selects(dispatch))
            {
                continue;
            }

            var state = StateOf(source, outbox, dispatch);
            if (state is null or MessageDeliveryKind.OutboxCommitted)
            {
                released.Add(dispatch);
            }
        }

        return [.. released];
    }

    private static TrackedMessage[] InOutbox<T>(ITrackedMessages source, MessageDeliveryKind state)
    {
        var outbox = OutboxStates(source);
        return source.Dispatched
            .Where(m => m.Message is T && StateOf(source, outbox, m) == state)
            .ToArray();
    }

    private static MessageDeliveryKind? StateOf(
        ITrackedMessages source,
        Dictionary<string, MessageDeliveryKind> outbox,
        TrackedMessage dispatch)
    {
        if (dispatch.MessageId is not { } id || !outbox.TryGetValue(id, out var state))
        {
            return null;
        }

        if (state == MessageDeliveryKind.OutboxOutcomeUnknown)
        {
            throw ThrowHelper.OutboxOutcomeUnknown(dispatch, source.Timeline);
        }

        return state;
    }

    private static Dictionary<string, MessageDeliveryKind> OutboxStates(ITrackedMessages source)
        => source is MessageTrackingResult result
            ? result.OutboxStates
            : TimelineIndex.OutboxStates(source.Timeline);
}
