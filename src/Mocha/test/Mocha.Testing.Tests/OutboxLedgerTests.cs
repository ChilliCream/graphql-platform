namespace Mocha.Testing.Tests;

public sealed class OutboxLedgerTests
{
    private const string Orders = "memory://shop/q/orders";
    private const string Staged = "staged in an outbox transaction that has not committed or rolled back";
    private const string Committed = "committed to the outbox, not yet relayed to the transport";
    private const string Sending = "handed to the transport, send not yet finished";

    private static readonly DateTimeOffset s_now = new(2026, 12, 18, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void IsIdle_Should_WaitForTheOutcome_When_MessageIsStaged()
    {
        // arrange
        var ledger = new RunLedger(new ConsumedQueues());
        var staged = Fact(MessageDeliveryKind.OutboxStaged);

        // act
        ledger.Account(staged);

        // assert
        Assert.False(ledger.IsIdle(s_now, true, []));
        Assert.False(ledger.IsIdle(s_now, false, []));
        Assert.Equal([(staged, Staged)], ledger.Pending(s_now, true, []));
        Assert.Equal([(staged, Staged)], ledger.Pending(s_now, false, []));
    }

    [Theory]
    [InlineData(MessageDeliveryKind.OutboxRolledBack)]
    [InlineData(MessageDeliveryKind.OutboxOutcomeUnknown)]
    public void IsIdle_Should_BeIdle_When_StagedMessageIsResolvedWithoutCommit(
        MessageDeliveryKind outcome)
    {
        // arrange
        var ledger = new RunLedger(new ConsumedQueues());
        ledger.Account(Fact(MessageDeliveryKind.OutboxStaged));

        // act
        ledger.Account(Fact(outcome));

        // assert
        Assert.True(ledger.IsIdle(s_now, true, []));
        Assert.Empty(ledger.Pending(s_now, true, []));
    }

    [Fact]
    public void IsIdle_Should_WaitForTheRelay_When_MessageIsCommitted()
    {
        // arrange
        var ledger = new RunLedger(new ConsumedQueues());
        var staged = Fact(MessageDeliveryKind.OutboxStaged);
        ledger.Account(staged);

        // act
        ledger.Account(Fact(MessageDeliveryKind.OutboxCommitted));

        // assert
        Assert.False(ledger.IsIdle(s_now, true, []));
        Assert.Equal([(staged, Committed)], ledger.Pending(s_now, true, []));
    }

    [Fact]
    public void IsIdle_Should_EndAtTheCommit_When_RelayWaitIsOff()
    {
        // arrange
        var ledger = new RunLedger(new ConsumedQueues());
        ledger.Account(Fact(MessageDeliveryKind.OutboxStaged));
        var idleWhileStaged = ledger.IsIdle(s_now, false, []);

        // act
        ledger.Account(Fact(MessageDeliveryKind.OutboxCommitted));

        // assert
        Assert.False(idleWhileStaged);
        Assert.True(ledger.IsIdle(s_now, false, []));
        Assert.Empty(ledger.Pending(s_now, false, []));
        Assert.False(ledger.IsIdle(s_now, true, []));
    }

    [Theory]
    [InlineData(MessageDeliveryKind.TransportSent)]
    [InlineData(MessageDeliveryKind.TransportFailed)]
    [InlineData(MessageDeliveryKind.Expired)]
    [InlineData(MessageDeliveryKind.Scheduled)]
    public void IsIdle_Should_BeIdle_When_CommittedMessageIsRelayed(MessageDeliveryKind relayed)
    {
        // arrange
        var ledger = new RunLedger(new ConsumedQueues());
        ledger.Account(Fact(MessageDeliveryKind.OutboxStaged));
        ledger.Account(Fact(MessageDeliveryKind.OutboxCommitted));

        // act
        ledger.Account(Relay(relayed));

        // assert
        Assert.True(ledger.IsIdle(s_now, true, []));
        Assert.Empty(ledger.Pending(s_now, true, []));
    }

    [Theory]
    [InlineData(MessageDeliveryKind.TransportSent)]
    [InlineData(MessageDeliveryKind.TransportFailed)]
    [InlineData(MessageDeliveryKind.Expired)]
    [InlineData(MessageDeliveryKind.Scheduled)]
    public void IsIdle_Should_StayIdle_When_RelayIsObservedBeforeTheCommit(MessageDeliveryKind relayed)
    {
        // arrange
        var ledger = new RunLedger(new ConsumedQueues());
        ledger.Account(Fact(MessageDeliveryKind.OutboxStaged));

        // act
        ledger.Account(Relay(relayed));
        var idleAfterRelay = ledger.IsIdle(s_now, true, []);
        ledger.Account(Fact(MessageDeliveryKind.OutboxCommitted));

        // assert
        Assert.True(idleAfterRelay);
        Assert.True(ledger.IsIdle(s_now, true, []));
        Assert.Empty(ledger.Pending(s_now, true, []));
    }

    [Fact]
    public void IsIdle_Should_BeIdle_When_CommitIsObservedForMessageThatWasNeverStaged()
    {
        // arrange
        var ledger = new RunLedger(new ConsumedQueues());

        // act
        ledger.Account(Fact(MessageDeliveryKind.OutboxCommitted));

        // assert
        Assert.True(ledger.IsIdle(s_now, true, []));
        Assert.Empty(ledger.Pending(s_now, true, []));
    }

    [Fact]
    public void IsIdle_Should_WaitAgain_When_RolledBackMessageIsStagedAgain()
    {
        // arrange
        var ledger = new RunLedger(new ConsumedQueues());
        ledger.Account(Fact(MessageDeliveryKind.OutboxStaged));
        ledger.Account(Fact(MessageDeliveryKind.OutboxRolledBack));
        var retried = Fact(MessageDeliveryKind.OutboxStaged);

        // act
        ledger.Account(retried);

        // assert
        Assert.False(ledger.IsIdle(s_now, true, []));
        Assert.Equal([(retried, Staged)], ledger.Pending(s_now, true, []));
    }

    [Fact]
    public void IsIdle_Should_WaitForTheSendAndItsCopy_When_RelaySendsMessageWithUnknownOutcome()
    {
        // arrange
        var ledger = Consuming(Orders);
        ledger.Account(Fact(MessageDeliveryKind.OutboxStaged));
        ledger.Account(Fact(MessageDeliveryKind.OutboxOutcomeUnknown));
        var sending = Relay(MessageDeliveryKind.TransportSending);
        var copy = Relay(MessageDeliveryKind.Enqueued) with { QueueAddress = Orders };

        // act
        ledger.Account(sending);
        var whileSending = ledger.Pending(s_now, true, []);
        ledger.Account(copy);
        ledger.Account(Relay(MessageDeliveryKind.TransportSent));
        var whileQueued = ledger.Pending(s_now, true, []);
        ledger.Account(Relay(MessageDeliveryKind.Acknowledged) with { QueueAddress = Orders });

        // assert
        Assert.Equal([(sending, Sending)], whileSending);
        Assert.Equal([(copy, $"queued on {Orders}, not yet acknowledged")], whileQueued);
        Assert.True(ledger.IsIdle(s_now, true, []));
    }

    [Fact]
    public void IsIdle_Should_WaitForTheSend_When_CopyIsAcknowledgedBeforeTheSendReturns()
    {
        // arrange
        var ledger = Consuming(Orders);
        var sending = Relay(MessageDeliveryKind.TransportSending);
        ledger.Account(sending);
        ledger.Account(Relay(MessageDeliveryKind.Enqueued) with { QueueAddress = Orders });

        // act
        ledger.Account(Relay(MessageDeliveryKind.Acknowledged) with { QueueAddress = Orders });
        var idleBeforeSent = ledger.IsIdle(s_now, true, []);
        var pending = ledger.Pending(s_now, true, []);
        ledger.Account(Relay(MessageDeliveryKind.TransportSent));

        // assert
        Assert.False(idleBeforeSent);
        Assert.Equal([(sending, Sending)], pending);
        Assert.True(ledger.IsIdle(s_now, true, []));
    }

    [Fact]
    public void IsIdle_Should_BeIdle_When_SendFails()
    {
        // arrange
        var ledger = Consuming(Orders);
        ledger.Account(Relay(MessageDeliveryKind.TransportSending));

        // act
        ledger.Account(Relay(MessageDeliveryKind.TransportFailed));

        // assert
        Assert.True(ledger.IsIdle(s_now, true, []));
        Assert.Empty(ledger.Pending(s_now, true, []));
    }

    private static RunLedger Consuming(string queue)
    {
        var consumed = new ConsumedQueues();
        consumed.Account(Fact(MessageDeliveryKind.ReceiverStarted) with
        {
            MessageId = null,
            QueueAddress = queue
        });
        return new RunLedger(consumed);
    }

    private static TrackedMessage Relay(MessageDeliveryKind kind)
        => Fact(kind) with
        {
            Token = kind == MessageDeliveryKind.Scheduled ? "t1" : null,
            ScheduledTime = kind == MessageDeliveryKind.Scheduled ? s_now.AddHours(1) : null
        };

    private static TrackedMessage Fact(MessageDeliveryKind kind)
        => new()
        {
            Host = "h",
            Bus = "b",
            Stage = MessageStage.Delivery,
            Delivery = kind,
            MessageId = "m1",
            ReportsDeliveries = true
        };
}
