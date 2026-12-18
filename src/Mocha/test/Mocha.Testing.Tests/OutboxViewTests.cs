namespace Mocha.Testing.Tests;

public sealed class OutboxViewTests
{
    private const string UnknownOutcome =
        "The outbox outcome of OrderPlaced m1 is unknown: the provider could not tell whether the "
        + "transaction that staged the message wrote it, for example after a rollback to a "
        + "savepoint. The tracker cannot say whether the message was published, sent or scheduled. "
        + "Read the database to check for the message or its effect.";

    private static readonly DateTimeOffset s_later = new(2026, 12, 18, 1, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("published")]
    [InlineData("sent")]
    [InlineData("scheduled")]
    [InlineData("staged")]
    [InlineData("rolled back")]
    public void View_Should_SayTheOutcomeIsUnknown_When_OutboxOutcomeOfMessageIsUnknown(string view)
    {
        // arrange
        var dispatch = Dispatch(
            "m1",
            new OrderPlaced(1),
            view == "sent" ? MessageKind.Send : MessageKind.Publish,
            view == "scheduled" ? s_later : null);
        var observed = Observed(
            dispatch,
            Fact(MessageDeliveryKind.OutboxStaged, "m1"),
            Fact(MessageDeliveryKind.OutboxOutcomeUnknown, "m1"));

        // act
        var failure = Record.Exception(() => view switch
        {
            "published" => observed.Published<OrderPlaced>(),
            "sent" => observed.Sent<OrderPlaced>(),
            "scheduled" => observed.Scheduled<OrderPlaced>(),
            "staged" => observed.Staged<OrderPlaced>(),
            _ => observed.RolledBack<OrderPlaced>()
        });

        // assert
        Assert.Equal(UnknownOutcome, Assert.IsType<MessageTrackingException>(failure).Headline());
    }

    [Fact]
    public void Published_Should_ListTheCommittedMessage_When_MessageOfAnotherTypeHasUnknownOutcome()
    {
        // arrange
        var invoiced = Dispatch("m2", new Invoiced(2), MessageKind.Publish, null);
        var observed = Observed(
            Dispatch("m1", new OrderPlaced(1), MessageKind.Publish, null),
            Fact(MessageDeliveryKind.OutboxStaged, "m1"),
            invoiced,
            Fact(MessageDeliveryKind.OutboxStaged, "m2"),
            Fact(MessageDeliveryKind.OutboxOutcomeUnknown, "m1"),
            Fact(MessageDeliveryKind.OutboxCommitted, "m2"));

        // act
        var published = observed.Published<Invoiced>();

        // assert
        Assert.Equal([invoiced], published);
        Assert.Empty(observed.Sent<OrderPlaced>());
        Assert.Empty(observed.Scheduled<OrderPlaced>());
    }

    [Fact]
    public void Published_Should_ListTheMessage_When_ItIsCommittedAfterAnUnknownOutcome()
    {
        // arrange
        var first = Dispatch("m1", new OrderPlaced(1), MessageKind.Publish, null);
        var observed = Observed(
            first,
            Fact(MessageDeliveryKind.OutboxStaged, "m1"),
            Fact(MessageDeliveryKind.OutboxOutcomeUnknown, "m1"),
            Fact(MessageDeliveryKind.OutboxStaged, "m1"),
            Fact(MessageDeliveryKind.OutboxCommitted, "m1"));

        // act
        var published = observed.Published<OrderPlaced>();

        // assert
        Assert.Equal([first], published);
        Assert.Empty(observed.Staged<OrderPlaced>());
        Assert.Empty(observed.RolledBack<OrderPlaced>());
    }

    private static MessageTrackingResult Observed(params TrackedMessage[] events) => new([.. events]);

    private static TrackedMessage Dispatch(
        string id,
        object message,
        string kind,
        DateTimeOffset? scheduledTime)
        => new()
        {
            Host = "h",
            Bus = "b",
            Stage = MessageStage.Dispatched,
            Kind = kind,
            Message = message,
            MessageType = message.GetType(),
            MessageId = id,
            ScheduledTime = scheduledTime
        };

    private static TrackedMessage Fact(MessageDeliveryKind kind, string id)
        => new()
        {
            Host = "h",
            Bus = "b",
            Stage = MessageStage.Delivery,
            Delivery = kind,
            MessageId = id
        };

    private sealed record OrderPlaced(int Id);

    private sealed record Invoiced(int Id);
}
