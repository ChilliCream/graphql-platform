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

    [Fact]
    public void ShouldHavePublished_Should_StateHowManyMatched_When_MoreThanOneMessageMatches()
    {
        // arrange
        var observed = Observed(
            Dispatch("m1", new OrderPlaced(1), MessageKind.Publish, null),
            Dispatch("m2", new OrderPlaced(2), MessageKind.Publish, null));

        // act
        var failure = Record.Exception(() => observed.ShouldHavePublished<OrderPlaced>());
        var filtered = Record.Exception(() => observed.ShouldHavePublished<OrderPlaced>(2, o => o.Id == 2));

        // assert
        Assert.Equal(
            "Expected exactly 1 OrderPlaced to be published, found 2.",
            Assert.IsType<MessageTrackingException>(failure).Headline());
        Assert.Equal(
            "Expected exactly 2 OrderPlaced matching the predicate to be published, found 1.",
            Assert.IsType<MessageTrackingException>(filtered).Headline());
        Assert.Equal(
            [new OrderPlaced(1), new OrderPlaced(2)],
            observed.ShouldHavePublished<OrderPlaced>(2));
    }

    [Fact]
    public void ShouldHavePublished_Should_ReturnTheMatch_When_UnknownOutcomeBelongsToAnotherMessage()
    {
        // arrange
        var observed = Observed(
            Dispatch("m1", new OrderPlaced(1), MessageKind.Publish, null),
            Fact(MessageDeliveryKind.OutboxStaged, "m1"),
            Fact(MessageDeliveryKind.OutboxOutcomeUnknown, "m1"),
            Dispatch("m2", new OrderPlaced(2), MessageKind.Publish, null));

        // act
        var published = observed.ShouldHavePublished<OrderPlaced>(o => o.Id == 2);
        var unknown = Record.Exception(() => observed.ShouldHaveDispatched<OrderPlaced>(o => o.Id == 1));

        // assert
        Assert.Equal(new OrderPlaced(2), published);
        Assert.Equal(UnknownOutcome, Assert.IsType<MessageTrackingException>(unknown).Headline());
    }

    [Fact]
    public void Dispatched_Should_LeaveOutTheMessage_When_OutboxRolledItBack()
    {
        // arrange
        var rolledBack = Dispatch("m1", new OrderPlaced(1), MessageKind.Publish, null);
        var committed = Dispatch("m2", new OrderPlaced(2), MessageKind.Publish, null);
        var observed = Observed(
            rolledBack,
            Fact(MessageDeliveryKind.OutboxStaged, "m1"),
            Fact(MessageDeliveryKind.OutboxRolledBack, "m1"),
            committed,
            Fact(MessageDeliveryKind.OutboxStaged, "m2"),
            Fact(MessageDeliveryKind.OutboxCommitted, "m2"),
            Fact(MessageDeliveryKind.TransportSent, "m2"));

        // act
        var dispatched = observed.Dispatched;

        // assert
        Assert.Equal([committed], dispatched);
        Assert.Equal([committed], observed.Published<OrderPlaced>());
        Assert.Equal([rolledBack], observed.RolledBack<OrderPlaced>());
        Assert.Equal(new OrderPlaced(2), observed.ShouldHaveCommitted<OrderPlaced>());
        Assert.Equal(new OrderPlaced(2), observed.ShouldHaveReachedTransport<OrderPlaced>());
    }

    [Fact]
    public void Published_Should_ListTheMessage_When_ItIsStagedAndNotYetResolved()
    {
        // arrange
        var staged = Dispatch("m1", new OrderPlaced(1), MessageKind.Publish, null);
        var observed = Observed(staged, Fact(MessageDeliveryKind.OutboxStaged, "m1"));

        // act
        var published = observed.Published<OrderPlaced>();

        // assert
        Assert.Equal([staged], published);
        Assert.Equal([staged], observed.Staged<OrderPlaced>());
        Assert.Empty(observed.Committed<OrderPlaced>());
        Assert.Empty(observed.ReachedTransport<OrderPlaced>());
    }

    [Fact]
    public void BeginSession_Should_UseTheDefaultDeadlineOfARun_When_NoTimeoutIsGiven()
    {
        // arrange
        var tracker = new MessageTracker();

        // act
        using var session = tracker.BeginSession();

        // assert
        Assert.Equal(TestRunOptions.Default.EffectiveTimeout, session.Timeout);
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
