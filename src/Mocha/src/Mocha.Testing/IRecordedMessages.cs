namespace Mocha.Testing;

/// <summary>Calls recorded by a test double or a single isolated consumer or saga step.</summary>
public interface IRecordedMessages
{
    /// <summary>Gets the ordered operations, including explicit schedules.</summary>
    IReadOnlyList<RecordedMessage> Messages { get; }
}

/// <summary>A typed view of an operation, retaining its original record.</summary>
public readonly record struct RecordedMessage<TMessage, TOptions>(
    TMessage Message,
    TOptions Options,
    RecordedMessage Record)
    where TOptions : struct;

/// <summary>Typed views of calls, in recording order.</summary>
public static class RecordedMessageExtensions
{
    public static IReadOnlyList<RecordedMessage<T, SendOptions>> Sends<T>(this IRecordedMessages source)
        => Select<T, SendOptions>(source, MessageOperation.Send);

    public static IReadOnlyList<RecordedMessage<T, SendOptions>> Requests<T>(this IRecordedMessages source)
        => Select<T, SendOptions>(source, MessageOperation.Request);

    public static IReadOnlyList<RecordedMessage<T, ReplyOptions>> Replies<T>(this IRecordedMessages source)
        => Select<T, ReplyOptions>(source, MessageOperation.Reply);

    public static IReadOnlyList<RecordedMessage<T, PublishOptions>> Publications<T>(
        this IRecordedMessages source)
        => Select<T, PublishOptions>(source, MessageOperation.Publish);

    public static IReadOnlyList<RecordedMessage<T, SendOptions>> ScheduledSends<T>(
        this IRecordedMessages source)
        => Select<T, SendOptions>(source, MessageOperation.ScheduleSend);

    public static IReadOnlyList<RecordedMessage<T, PublishOptions>> ScheduledPublications<T>(
        this IRecordedMessages source)
        => Select<T, PublishOptions>(source, MessageOperation.SchedulePublish);

    private static IReadOnlyList<RecordedMessage<T, TOptions>> Select<T, TOptions>(
        IRecordedMessages source,
        MessageOperation kind)
        where TOptions : struct
        => source.Messages
            .Where(m => m.Kind == kind && m.Message is T)
            .Select(m => new RecordedMessage<T, TOptions>((T)m.Message, (TOptions)m.Options, m))
            .ToArray();
}
