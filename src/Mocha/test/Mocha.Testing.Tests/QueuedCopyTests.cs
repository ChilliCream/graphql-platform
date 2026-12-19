namespace Mocha.Testing.Tests;

public sealed class QueuedCopyTests
{
    private const string Orders = "postgres://localhost:5432/q/orders";
    private const string Errors = "postgres://localhost:5432/q/orders_error";

    private static readonly DateTimeOffset s_now = new(2026, 12, 18, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void IsIdle_Should_BeIdle_When_AcknowledgementIsObservedBeforeEnqueued()
    {
        // arrange
        var ledger = Consuming(Orders);
        ledger.Account(Queue(MessageDeliveryKind.Acknowledged, "m1", Orders));
        var afterAcknowledgement = ledger.IsIdle(s_now, true, []);

        // act
        ledger.Account(Queue(MessageDeliveryKind.Enqueued, "m1", Orders));

        // assert
        Assert.True(afterAcknowledgement);
        Assert.True(ledger.IsIdle(s_now, true, []));
    }

    [Fact]
    public void IsIdle_Should_WaitForSecondCopy_When_TwoCopiesAreOpenAtOneKey()
    {
        // arrange
        var ledger = Consuming(Orders);
        ledger.Account(Queue(MessageDeliveryKind.Enqueued, "m1", Orders));
        ledger.Account(Queue(MessageDeliveryKind.Enqueued, "m1", Orders));

        // act
        ledger.Account(Queue(MessageDeliveryKind.Acknowledged, "m1", Orders));
        var afterFirst = ledger.IsIdle(s_now, true, []);
        ledger.Account(Queue(MessageDeliveryKind.Acknowledged, "m1", Orders));

        // assert
        Assert.False(afterFirst);
        Assert.True(ledger.IsIdle(s_now, true, []));
    }

    [Theory]
    [InlineData(MessageDeliveryKind.Released)]
    [InlineData(MessageDeliveryKind.SettlementFailed)]
    public void IsIdle_Should_KeepCopyOpen_When_SettlementIsNotTerminal(MessageDeliveryKind kind)
    {
        // arrange
        var ledger = Consuming(Orders);
        ledger.Account(Queue(MessageDeliveryKind.Enqueued, "m1", Orders));

        // act
        ledger.Account(Queue(kind, "m1", Orders));
        var afterSettlement = ledger.IsIdle(s_now, true, []);
        ledger.Account(Queue(MessageDeliveryKind.Acknowledged, "m1", Orders));

        // assert
        Assert.False(afterSettlement);
        Assert.True(ledger.IsIdle(s_now, true, []));
    }

    [Theory]
    [InlineData(MessageDeliveryKind.Discarded)]
    [InlineData(MessageDeliveryKind.SettlementSkipped)]
    public void IsIdle_Should_CloseCopy_When_TransportDropsIt(MessageDeliveryKind kind)
    {
        // arrange
        var ledger = Consuming(Orders);
        ledger.Account(Queue(MessageDeliveryKind.Enqueued, "m1", Orders));
        var queued = ledger.IsIdle(s_now, true, []);

        // act
        ledger.Account(Queue(kind, "m1", Orders));

        // assert
        Assert.False(queued);
        Assert.True(ledger.IsIdle(s_now, true, []));
    }

    [Fact]
    public void IsIdle_Should_IgnorePipelineDiscard_When_ItCarriesNoQueueAddress()
    {
        // arrange
        var ledger = Consuming(Orders);
        ledger.Account(Queue(MessageDeliveryKind.Enqueued, "m1", Orders));
        var pipelineFact = Queue(MessageDeliveryKind.Discarded, "m1", null) with
        {
            Destination = Orders
        };

        // act
        ledger.Account(pipelineFact);
        var afterPipelineFact = ledger.IsIdle(s_now, true, []);
        ledger.Account(Queue(MessageDeliveryKind.Acknowledged, "m1", Orders));
        ledger.Account(Queue(MessageDeliveryKind.Enqueued, "m1", Orders));

        // assert
        Assert.False(afterPipelineFact);
        Assert.False(ledger.IsIdle(s_now, true, []));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IsIdle_Should_FollowTheMove_When_TransportMovesCopyToErrorQueue(bool errorsConsumed)
    {
        // arrange
        var ledger = errorsConsumed ? Consuming(Orders, Errors) : Consuming(Orders);
        ledger.Account(Queue(MessageDeliveryKind.Enqueued, "m1", Orders));

        // act
        if (errorsConsumed)
        {
            ledger.Account(Queue(MessageDeliveryKind.Enqueued, "m1", Errors));
        }

        ledger.Account(Queue(MessageDeliveryKind.DeadLettered, "m1", Errors));
        var beforeSourceCloses = ledger.IsIdle(s_now, true, []);
        ledger.Account(Queue(MessageDeliveryKind.Acknowledged, "m1", Orders));
        var afterSourceCloses = ledger.IsIdle(s_now, true, []);
        ledger.Account(Queue(MessageDeliveryKind.Acknowledged, "m1", Errors));

        // assert
        Assert.False(beforeSourceCloses);
        Assert.Equal(!errorsConsumed, afterSourceCloses);
        Assert.True(ledger.IsIdle(s_now, true, []));
    }

    [Fact]
    public void IsIdle_Should_WaitForLaterCopy_When_EarlierDispatchLeftAnUnmatchedAcknowledgement()
    {
        // arrange
        var ledger = Consuming(Orders);
        ledger.Account(Queue(MessageDeliveryKind.TransportSending, "m1", null));
        ledger.Account(Queue(MessageDeliveryKind.Acknowledged, "m1", Orders));
        ledger.Account(Queue(MessageDeliveryKind.TransportSent, "m1", null));

        // act
        ledger.Account(Queue(MessageDeliveryKind.Enqueued, "m1", Orders));
        var queuedAgain = ledger.IsIdle(s_now, true, []);
        ledger.Account(Queue(MessageDeliveryKind.Acknowledged, "m1", Orders));

        // assert
        Assert.False(queuedAgain);
        Assert.True(ledger.IsIdle(s_now, true, []));
    }

    [Fact]
    public void IsIdle_Should_FollowTheReceiver_When_QueueGainsAndLosesItsConsumer()
    {
        // arrange
        var consumed = new ConsumedQueues();
        var ledger = new RunLedger(consumed);
        ledger.Account(Queue(MessageDeliveryKind.Enqueued, "m1", Orders));
        var withoutReceiver = ledger.IsIdle(s_now, true, []);

        // act
        consumed.Account(Queue(MessageDeliveryKind.ReceiverStarted, null, Orders));
        consumed.Account(Queue(MessageDeliveryKind.ReceiverStarted, null, Orders));
        consumed.Account(Queue(MessageDeliveryKind.ReceiverStopped, null, Orders));
        var withOneOfTwoReceivers = ledger.IsIdle(s_now, true, []);
        consumed.Account(Queue(MessageDeliveryKind.ReceiverStopped, null, Orders));

        // assert
        Assert.True(withoutReceiver);
        Assert.False(withOneOfTwoReceivers);
        Assert.True(ledger.IsIdle(s_now, true, []));
    }

    [Fact]
    public void Pending_Should_NameTheQueue_When_CopyIsNotAcknowledged()
    {
        // arrange
        var ledger = Consuming(Orders);
        var enqueued = Queue(MessageDeliveryKind.Enqueued, "m1", Orders);

        // act
        ledger.Account(enqueued);

        // assert
        Assert.Equal(
            [(enqueued, $"queued on {Orders}, not yet acknowledged")],
            ledger.Pending(s_now, true, []));
    }

    [Fact]
    public void Account_Should_NoteUnconsumed_When_CopyOpensWhereNoReceiverConsumes()
    {
        // arrange
        var ledger = Consuming(Orders);

        // act
        var consumed = ledger.Account(Queue(MessageDeliveryKind.Enqueued, "m1", Orders));
        var unconsumed = ledger.Account(Queue(MessageDeliveryKind.Enqueued, "m1", Errors));

        // assert
        Assert.Equal(LedgerNote.None, consumed);
        Assert.Equal(LedgerNote.Unconsumed, unconsumed);
    }

    [Fact]
    public void Account_Should_NoteNothing_When_UnconsumedCopyWasAlreadyClosed()
    {
        // arrange
        var ledger = Consuming();
        ledger.Account(Queue(MessageDeliveryKind.Discarded, "m1", Orders));

        // act
        var note = ledger.Account(Queue(MessageDeliveryKind.Enqueued, "m1", Orders));

        // assert
        Assert.Equal(LedgerNote.None, note);
    }

    [Fact]
    public void IsIdle_Should_NotWaitForCopy_When_QueueIsExternal()
    {
        // arrange
        var ledger = Consuming(Orders, Errors);

        // act
        ledger.Account(Queue(MessageDeliveryKind.Enqueued, "m1", Errors));

        // assert
        Assert.False(ledger.IsIdle(s_now, true, []));
        Assert.False(ledger.IsIdle(s_now, true, ["orders"]));
        Assert.True(ledger.IsIdle(s_now, true, ["orders_error"]));
        Assert.Empty(ledger.Pending(s_now, true, ["orders_error"]));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Account_Should_NoteUnrouted_When_DispatchThatReachedNoQueueIsNotAForward(
        bool forward,
        bool unrouted)
    {
        // arrange
        var ledger = Consuming(Orders);
        ledger.Account(Queue(MessageDeliveryKind.TransportSending, "m1", null));

        // act
        var note = ledger.Account(
            Queue(MessageDeliveryKind.TransportSent, "m1", null) with { Forward = forward });

        // assert
        Assert.Equal(unrouted ? LedgerNote.Unrouted : LedgerNote.None, note);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Account_Should_NoteUntracked_When_TransportDoesNotReportQueueDeliveries(
        bool reports,
        bool untracked)
    {
        // arrange
        var ledger = Consuming(Orders);
        var sending = Queue(MessageDeliveryKind.TransportSending, "m1", null) with
        {
            ReportsDeliveries = reports
        };

        // act
        var note = ledger.Account(sending);

        // assert
        Assert.Equal(untracked ? LedgerNote.Untracked : LedgerNote.None, note);
    }

    [Theory]
    [InlineData("postgres://localhost:5432/q/orders", "orders")]
    [InlineData("memory://mocha.testing.tests/q/desk.placed/", "desk.placed")]
    [InlineData("memory://host/q/a%20b", "a b")]
    [InlineData("orders", "orders")]
    public void QueueName_Should_ReturnTheLastPathSegment_When_AddressIsAQueue(
        string address,
        string expected)
    {
        // act
        var name = RunLedger.QueueName(address);

        // assert
        Assert.Equal(expected, name);
    }

    private static RunLedger Consuming(params string[] queues)
    {
        var consumed = new ConsumedQueues();
        foreach (var queue in queues)
        {
            consumed.Account(Queue(MessageDeliveryKind.ReceiverStarted, null, queue));
        }

        return new RunLedger(consumed);
    }

    private static TrackedMessage Queue(MessageDeliveryKind kind, string? messageId, string? address)
        => new()
        {
            Host = "h",
            Bus = "b",
            Stage = MessageStage.Delivery,
            Delivery = kind,
            MessageId = messageId,
            QueueAddress = address,
            ReportsDeliveries = true
        };
}
