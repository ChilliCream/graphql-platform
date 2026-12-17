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
        Dispatched = timeline.Where(m => m.Stage == MessageStage.Dispatched).ToImmutableArray();
        Consumed = timeline.Where(m => m.Stage == MessageStage.Consumed).ToImmutableArray();
        Failed = timeline.Where(m => m.Stage == MessageStage.Failed).ToImmutableArray();
    }

    public IReadOnlyList<TrackedMessage> Timeline { get; }

    /// <summary>Successful logical dispatches, including messages staged in an outbox.</summary>
    public IReadOnlyList<TrackedMessage> Dispatched { get; }

    /// <summary>Closed attempts whose handler and consume pipeline both returned successfully.</summary>
    public IReadOnlyList<TrackedMessage> Consumed { get; }

    /// <summary>Failed pipeline attempts, including attempts subsequently retried.</summary>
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
        => source.Dispatched.Where(m => m.Kind == MessageKind.Publish && m.Message is T).ToArray();

    public static IReadOnlyList<TrackedMessage> Sent<T>(this ITrackedMessages source)
        => source.Dispatched.Where(m => m.Kind == MessageKind.Send && m.Message is T).ToArray();

    public static IReadOnlyList<TrackedMessage> Consumed<T>(this ITrackedMessages source)
        => source.Consumed.Where(m => m.Message is T).ToArray();

    public static IReadOnlyList<TrackedMessage> Failed<T>(this ITrackedMessages source)
        => source.Failed.Where(m => m.Message is T || m.MessageType == typeof(T)).ToArray();

    public static IReadOnlyList<TrackedMessage> Deliveries(
        this ITrackedMessages source,
        MessageDeliveryKind kind)
        => source.Timeline.Where(m => m.Delivery == kind).ToArray();
}
