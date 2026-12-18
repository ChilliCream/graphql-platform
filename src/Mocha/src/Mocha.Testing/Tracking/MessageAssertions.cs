namespace Mocha.Testing;

/// <summary>
/// Checks a fixed observation interval. Positive assertions return the first matching payload.
/// Use the typed collections to assert exact counts.
/// </summary>
public static class MessageAssertions
{
    public static T ShouldHavePublished<T>(this ITrackedMessages source, Func<T, bool>? predicate = null)
        => Find(source, source.Published<T>(), predicate, "published");

    public static T ShouldHaveSent<T>(this ITrackedMessages source, Func<T, bool>? predicate = null)
        => Find(source, source.Sent<T>(), predicate, "sent");

    public static T ShouldHaveScheduled<T>(
        this ITrackedMessages source,
        Func<T, bool>? predicate = null)
        => Find(source, source.Scheduled<T>(), predicate, "scheduled");

    public static void ShouldNotHavePublished<T>(this ITrackedMessages source)
        => ExpectNone(source, source.Published<T>().Count != 0, $"publication of {typeof(T).Name}");

    public static void ShouldNotHaveSent<T>(this ITrackedMessages source)
        => ExpectNone(source, source.Sent<T>().Count != 0, $"send of {typeof(T).Name}");

    public static T ShouldHaveConsumed<T>(this ITrackedMessages source, Func<T, bool>? predicate = null)
        => Find(source, source.Consumed, predicate, "consumed");

    public static T ShouldHaveConsumed<T, TConsumer>(
        this ITrackedMessages source,
        Func<T, bool>? predicate = null)
        => Find(
            source,
            source.Consumed.Where(m => m.ConsumerType == typeof(TConsumer)),
            predicate,
            $"consumed by {typeof(TConsumer).Name}");

    public static T ShouldHaveDispatched<T>(this ITrackedMessages source, Func<T, bool>? predicate = null)
        => Find(source, source.Dispatched, predicate, "dispatched");

    public static T ShouldHaveRequested<T>(this ITrackedMessages source, Func<T, bool>? predicate = null)
        => Find(source, source.Dispatched.Where(m => m.Kind == MessageKind.Request), predicate, "requested");

    public static T ShouldHaveReplied<T>(this ITrackedMessages source, Func<T, bool>? predicate = null)
        => Find(source, source.Dispatched.Where(m => m.Kind == MessageKind.Reply), predicate, "replied");

    public static void ShouldNotHaveDispatched<T>(this ITrackedMessages source)
        => ExpectNone(source, source.Dispatched.Any(m => m.Message is T), $"dispatch of {typeof(T).Name}");

    public static void ShouldNotHaveConsumed<T>(this ITrackedMessages source)
        => ExpectNone(source, source.Consumed.Any(m => m.Message is T), $"consumption of {typeof(T).Name}");

    /// <summary>Checks for failed attempts, including those recovered by a subsequent retry.</summary>
    public static void ShouldHaveNoFailures(this ITrackedMessages source)
        => ExpectNone(source, source.Failed.Count != 0, "failures");

    public static void ShouldHaveNoMessages(this ITrackedMessages source)
        => ExpectNone(source, source.Timeline.Count != 0, "message activity");

    public static T ShouldHavePublished<T>(this IRecordedMessages source, Func<T, bool>? predicate = null)
        => Recorded(source, MessageOperation.Publish, predicate);

    public static T ShouldHaveSent<T>(this IRecordedMessages source, Func<T, bool>? predicate = null)
        => Recorded(source, MessageOperation.Send, predicate);

    public static T ShouldHaveRequested<T>(this IRecordedMessages source, Func<T, bool>? predicate = null)
        => Recorded(source, MessageOperation.Request, predicate);

    public static T ShouldHaveReplied<T>(this IRecordedMessages source, Func<T, bool>? predicate = null)
        => Recorded(source, MessageOperation.Reply, predicate);

    public static void ShouldHaveNoMessages(this IRecordedMessages source)
    {
        var messages = source.Messages;
        if (messages.Count != 0)
        {
            throw ThrowHelper.UnexpectedOperations(messages);
        }
    }

    private static T Recorded<T>(IRecordedMessages source, MessageOperation kind, Func<T, bool>? predicate)
    {
        var messages = source.Messages;
        foreach (var item in messages)
        {
            if (item.Kind == kind && item.Message is T t && (predicate is null || predicate(t)))
            {
                return t;
            }
        }

        throw ThrowHelper.MissingOperation(kind, typeof(T), messages);
    }

    private static T Find<T>(
        ITrackedMessages source,
        IEnumerable<TrackedMessage> candidates,
        Func<T, bool>? predicate,
        string description)
    {
        foreach (var item in candidates)
        {
            if (item.Message is T t && (predicate is null || predicate(t)))
            {
                return t;
            }
        }

        throw ThrowHelper.TrackingFailure(
            $"Expected a matching {typeof(T).Name} to be {description}.", source.Timeline);
    }

    private static void ExpectNone(ITrackedMessages source, bool found, string description)
    {
        if (found)
        {
            throw ThrowHelper.TrackingFailure($"Expected no {description}.", source.Timeline);
        }
    }
}

internal static partial class ThrowHelper
{
    public static MessageTrackingException MissingOperation(
        MessageOperation kind,
        Type type,
        IReadOnlyList<RecordedMessage> messages)
        => new($"Expected a matching {kind} of {type.Name}.", Describe(messages));

    public static MessageTrackingException UnexpectedOperations(IReadOnlyList<RecordedMessage> messages)
        => new($"Expected no messages, found {messages.Count}.", Describe(messages));

    private static string Describe(IReadOnlyList<RecordedMessage> messages)
        => string.Join(Environment.NewLine, messages.Select(Describe));

    private static string Describe(RecordedMessage message)
        => $"{message.Kind} {message.Message.GetType().Name}"
            + (message.IsCancelled ? " (cancelled)" : string.Empty);
}
