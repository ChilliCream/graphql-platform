namespace Mocha.Testing;

/// <summary>
/// Checks a fixed observation interval. A positive assertion without a count expects exactly one
/// match and returns it. The overload with a count expects exactly that many and returns them.
/// </summary>
public static class MessageAssertions
{
    public static T ShouldHavePublished<T>(this ITrackedMessages source, Func<T, bool>? predicate = null)
        => ShouldHavePublished(source, 1, predicate)[0];

    public static IReadOnlyList<T> ShouldHavePublished<T>(
        this ITrackedMessages source,
        int count,
        Func<T, bool>? predicate = null)
        => Expect<T>(source, count, source.Published(predicate), predicate is not null, "published");

    public static T ShouldHaveSent<T>(this ITrackedMessages source, Func<T, bool>? predicate = null)
        => ShouldHaveSent(source, 1, predicate)[0];

    public static IReadOnlyList<T> ShouldHaveSent<T>(
        this ITrackedMessages source,
        int count,
        Func<T, bool>? predicate = null)
        => Expect<T>(source, count, source.Sent(predicate), predicate is not null, "sent");

    public static T ShouldHaveScheduled<T>(
        this ITrackedMessages source,
        Func<T, bool>? predicate = null)
        => ShouldHaveScheduled(source, 1, predicate)[0];

    public static IReadOnlyList<T> ShouldHaveScheduled<T>(
        this ITrackedMessages source,
        int count,
        Func<T, bool>? predicate = null)
        => Expect<T>(source, count, source.Scheduled(predicate), predicate is not null, "scheduled");

    public static T ShouldHaveDispatched<T>(this ITrackedMessages source, Func<T, bool>? predicate = null)
        => ShouldHaveDispatched(source, 1, predicate)[0];

    public static IReadOnlyList<T> ShouldHaveDispatched<T>(
        this ITrackedMessages source,
        int count,
        Func<T, bool>? predicate = null)
        => Expect<T>(source, count, source.Dispatched(predicate), predicate is not null, "dispatched");

    public static T ShouldHaveRequested<T>(this ITrackedMessages source, Func<T, bool>? predicate = null)
        => ShouldHaveRequested(source, 1, predicate)[0];

    public static IReadOnlyList<T> ShouldHaveRequested<T>(
        this ITrackedMessages source,
        int count,
        Func<T, bool>? predicate = null)
        => Expect<T>(
            source,
            count,
            source.Dispatched(predicate, m => m.Kind == MessageKind.Request),
            predicate is not null,
            "requested");

    public static T ShouldHaveReplied<T>(this ITrackedMessages source, Func<T, bool>? predicate = null)
        => ShouldHaveReplied(source, 1, predicate)[0];

    public static IReadOnlyList<T> ShouldHaveReplied<T>(
        this ITrackedMessages source,
        int count,
        Func<T, bool>? predicate = null)
        => Expect<T>(
            source,
            count,
            source.Dispatched(predicate, m => m.Kind == MessageKind.Reply),
            predicate is not null,
            "replied");

    public static T ShouldHaveCommitted<T>(this ITrackedMessages source, Func<T, bool>? predicate = null)
        => ShouldHaveCommitted(source, 1, predicate)[0];

    public static IReadOnlyList<T> ShouldHaveCommitted<T>(
        this ITrackedMessages source,
        int count,
        Func<T, bool>? predicate = null)
        => Expect<T>(
            source,
            count,
            source.Committed(predicate),
            predicate is not null,
            "committed to an outbox");

    public static T ShouldHaveReachedTransport<T>(
        this ITrackedMessages source,
        Func<T, bool>? predicate = null)
        => ShouldHaveReachedTransport(source, 1, predicate)[0];

    public static IReadOnlyList<T> ShouldHaveReachedTransport<T>(
        this ITrackedMessages source,
        int count,
        Func<T, bool>? predicate = null)
        => Expect<T>(
            source,
            count,
            source.ReachedTransport(predicate),
            predicate is not null,
            "sent by a transport");

    public static T ShouldHaveConsumed<T>(this ITrackedMessages source, Func<T, bool>? predicate = null)
        => ShouldHaveConsumed(source, 1, predicate)[0];

    public static IReadOnlyList<T> ShouldHaveConsumed<T>(
        this ITrackedMessages source,
        int count,
        Func<T, bool>? predicate = null)
        => Expect<T>(
            source,
            count,
            source.Consumed.Where(m => Matches(m, predicate)),
            predicate is not null,
            "consumed");

    public static T ShouldHaveConsumed<T, TConsumer>(
        this ITrackedMessages source,
        Func<T, bool>? predicate = null)
        => ShouldHaveConsumed<T, TConsumer>(source, 1, predicate)[0];

    public static IReadOnlyList<T> ShouldHaveConsumed<T, TConsumer>(
        this ITrackedMessages source,
        int count,
        Func<T, bool>? predicate = null)
        => Expect<T>(
            source,
            count,
            source.Consumed.Where(m => m.ConsumerType == typeof(TConsumer) && Matches(m, predicate)),
            predicate is not null,
            $"consumed by {typeof(TConsumer).Name}");

    public static void ShouldNotHavePublished<T>(this TestRun run)
        => ExpectNone(run, run.Published<T>().Count, $"publication of {typeof(T).Name}");

    public static void ShouldNotHaveSent<T>(this TestRun run)
        => ExpectNone(run, run.Sent<T>().Count, $"send of {typeof(T).Name}");

    public static void ShouldNotHaveDispatched<T>(this TestRun run)
        => ExpectNone(run, run.Dispatched<T>(null).Length, $"dispatch of {typeof(T).Name}");

    public static void ShouldNotHaveConsumed<T>(this TestRun run)
        => ExpectNone(run, run.Consumed<T>().Count, $"consumption of {typeof(T).Name}");

    /// <summary>Checks for failed attempts, including those recovered by a subsequent retry.</summary>
    public static void ShouldHaveNoFailures(this TestRun run)
        => ExpectNone(run, run.Failed.Count, "failures");

    public static void ShouldHaveNoMessages(this TestRun run)
        => ExpectNone(run, run.Timeline.Count, "message activity");

    public static T ShouldHavePublished<T>(this IRecordedMessages source, Func<T, bool>? predicate = null)
        => ShouldHavePublished(source, 1, predicate)[0];

    public static IReadOnlyList<T> ShouldHavePublished<T>(
        this IRecordedMessages source,
        int count,
        Func<T, bool>? predicate = null)
        => Recorded(source, MessageOperation.Publish, count, predicate);

    public static T ShouldHaveSent<T>(this IRecordedMessages source, Func<T, bool>? predicate = null)
        => ShouldHaveSent(source, 1, predicate)[0];

    public static IReadOnlyList<T> ShouldHaveSent<T>(
        this IRecordedMessages source,
        int count,
        Func<T, bool>? predicate = null)
        => Recorded(source, MessageOperation.Send, count, predicate);

    public static T ShouldHaveRequested<T>(this IRecordedMessages source, Func<T, bool>? predicate = null)
        => ShouldHaveRequested(source, 1, predicate)[0];

    public static IReadOnlyList<T> ShouldHaveRequested<T>(
        this IRecordedMessages source,
        int count,
        Func<T, bool>? predicate = null)
        => Recorded(source, MessageOperation.Request, count, predicate);

    public static T ShouldHaveReplied<T>(this IRecordedMessages source, Func<T, bool>? predicate = null)
        => ShouldHaveReplied(source, 1, predicate)[0];

    public static IReadOnlyList<T> ShouldHaveReplied<T>(
        this IRecordedMessages source,
        int count,
        Func<T, bool>? predicate = null)
        => Recorded(source, MessageOperation.Reply, count, predicate);

    public static void ShouldHaveNoMessages(this IRecordedMessages source)
    {
        var messages = source.Messages;
        if (messages.Count != 0)
        {
            throw ThrowHelper.UnexpectedOperations(messages);
        }
    }

    private static T[] Recorded<T>(
        IRecordedMessages source,
        MessageOperation kind,
        int count,
        Func<T, bool>? predicate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        var messages = source.Messages;
        var matches = new List<T>();
        foreach (var item in messages)
        {
            if (item.Kind == kind && item.Message is T t && (predicate is null || predicate(t)))
            {
                matches.Add(t);
            }
        }

        return matches.Count == count
            ? [.. matches]
            : throw ThrowHelper.WrongOperationCount(
                kind,
                typeof(T),
                count,
                matches.Count,
                predicate is not null,
                messages);
    }

    private static T[] Expect<T>(
        ITrackedMessages source,
        int count,
        IEnumerable<TrackedMessage> matches,
        bool filtered,
        string description)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        var found = matches.Select(m => (T)m.Message!).ToArray();
        return found.Length == count
            ? found
            : throw ThrowHelper.WrongCount(
                typeof(T),
                description,
                count,
                found.Length,
                filtered,
                source.Timeline);
    }

    private static bool Matches<T>(TrackedMessage item, Func<T, bool>? predicate)
        => item.Message is T t && (predicate is null || predicate(t));

    private static void ExpectNone(TestRun run, int found, string description)
    {
        if (found != 0)
        {
            throw ThrowHelper.TrackingFailure($"Expected no {description}, found {found}.", run.Timeline);
        }
    }
}

internal static partial class ThrowHelper
{
    public static MessageTrackingException WrongCount(
        Type type,
        string description,
        int expected,
        int found,
        bool filtered,
        IReadOnlyList<TrackedMessage> events)
        => new(
            $"Expected exactly {expected} {type.Name}{(filtered ? " matching the predicate" : string.Empty)} "
                + $"to be {description}, found {found}.",
            TrackingDiagnostics.Format(events));

    public static MessageTrackingException WrongOperationCount(
        MessageOperation kind,
        Type type,
        int expected,
        int found,
        bool filtered,
        IReadOnlyList<RecordedMessage> messages)
        => new(
            $"Expected exactly {expected} {kind} of {type.Name}"
                + $"{(filtered ? " matching the predicate" : string.Empty)}, found {found}.",
            Describe(messages));

    public static MessageTrackingException UnexpectedOperations(IReadOnlyList<RecordedMessage> messages)
        => new($"Expected no messages, found {messages.Count}.", Describe(messages));

    private static string Describe(IReadOnlyList<RecordedMessage> messages)
        => string.Join(Environment.NewLine, messages.Select(Describe));

    private static string Describe(RecordedMessage message)
        => $"{message.Kind} {message.Message.GetType().Name}"
            + (message.IsCancelled ? " (cancelled)" : string.Empty);
}
