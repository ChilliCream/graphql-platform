using Microsoft.Extensions.Time.Testing;

namespace Mocha.Testing.Tests.Harness;

public sealed class WorkLedgerTests
{
    private const string Broker = "broker";
    private const string Orders = "memory://shop/q/orders";
    private const string Audit = "memory://shop/q/audit";
    private const string Errors = "memory://shop/q/orders_error";

    private static readonly DateTimeOffset s_now = new(2026, 12, 18, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset s_later = s_now.AddHours(1);
    private static readonly Guid s_row = new("0199a000-0000-7000-8000-000000000001");
    private static readonly Guid s_otherRow = new("0199a000-0000-7000-8000-000000000002");
    private static readonly Guid s_transaction = new("0199a000-0000-7000-8000-0000000000a1");
    private static readonly Guid s_otherTransaction = new("0199a000-0000-7000-8000-0000000000a2");

    [Fact]
    public void Pending_Should_ListTheCopy_When_ItIsEnqueued()
    {
        // arrange
        var ledger = Consuming(Orders);
        var enqueued = Copy(MessageDeliveryKind.Enqueued, Orders);

        // act
        ledger.Account(enqueued);

        // assert
        Assert.Equal([new PendingWork(PendingWorkKind.QueuedCopy, enqueued)], Pending(ledger));
    }

    [Theory]
    [InlineData(MessageDeliveryKind.Acknowledged, false, false)]
    [InlineData(MessageDeliveryKind.Acknowledged, true, false)]
    [InlineData(MessageDeliveryKind.Acknowledged, false, true)]
    [InlineData(MessageDeliveryKind.Acknowledged, true, true)]
    [InlineData(MessageDeliveryKind.SettlementSkipped, false, false)]
    [InlineData(MessageDeliveryKind.SettlementSkipped, true, true)]
    [InlineData(MessageDeliveryKind.Discarded, false, false)]
    [InlineData(MessageDeliveryKind.Discarded, true, true)]
    [InlineData(MessageDeliveryKind.DeliveryLimitReached, false, false)]
    [InlineData(MessageDeliveryKind.DeliveryLimitReached, true, false)]
    [InlineData(MessageDeliveryKind.DeliveryLimitReached, true, true)]
    public void Pending_Should_BeEmpty_When_TheCopyIsClosed(
        MessageDeliveryKind closing,
        bool closeFirst,
        bool otherLedger)
    {
        // arrange
        var sender = Consuming(Orders);
        var receiver = otherLedger ? Consuming(Orders) : sender;
        var open = () => sender.Account(Copy(MessageDeliveryKind.Enqueued, Orders));
        var close = () => receiver.Account(Copy(closing, Orders));
        var (first, second) = closeFirst ? (close, open) : (open, close);
        first();

        // act
        second();

        // assert
        Assert.Empty(Pending(sender, receiver));
    }

    [Fact]
    public void HasCopy_Should_BeFalse_When_NeitherTheCopyNorTheMessageHasAnId()
    {
        // arrange
        var ledger = Consuming(Orders);

        // act
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders));

        // assert
        Assert.Equal((false, false), (ledger.HasCopy(null), ledger.HasConsumedCopy(null)));
    }

    // A removal of an added endpoint discards a delivery that a handler can still settle.
    [Fact]
    public void Pending_Should_BeEmpty_When_ADiscardedDeliveryIsAcknowledgedLater()
    {
        // arrange
        var ledger = Delivering(TimeProvider.System);
        ledger.Account(Copy(MessageDeliveryKind.Discarded, Orders));

        // act
        ledger.Account(Copy(MessageDeliveryKind.Acknowledged, Orders));

        // assert
        Assert.Equal([PendingWorkKind.Receive], Kinds(ledger));
    }

    [Theory]
    [InlineData(MessageDeliveryKind.Released)]
    [InlineData(MessageDeliveryKind.SettlementFailed)]
    public void Pending_Should_KeepTheCopy_When_TheSettlementLeavesItInTheQueue(
        MessageDeliveryKind settlement)
    {
        // arrange
        var ledger = Consuming(Orders);
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders));

        // act
        ledger.Account(Copy(settlement, Orders));

        // assert
        Assert.Equal([PendingWorkKind.QueuedCopy], Kinds(ledger));
    }

    [Fact]
    public void Pending_Should_KeepTheCopy_When_ThePipelineDiscardsWithoutAnAddress()
    {
        // arrange
        var ledger = Consuming(Orders);
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders));

        // act
        ledger.Account(Copy(MessageDeliveryKind.Discarded, address: null));

        // assert
        Assert.Equal([PendingWorkKind.QueuedCopy], Kinds(ledger));
    }

    [Fact]
    public void Pending_Should_KeepTheSecondCopy_When_OneMessageIsDeliveredTwiceAtOnce()
    {
        // arrange
        var ledger = Consuming(Orders);
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders, "d1"));
        var second = Copy(MessageDeliveryKind.Enqueued, Orders, "d2");
        ledger.Account(second);

        // act
        ledger.Account(Copy(MessageDeliveryKind.Acknowledged, Orders, "d1"));

        // assert
        Assert.Equal([second], Pending(ledger).Select(p => p.Event));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pending_Should_KeepTheMovedCopy_When_ItKeepsItsIdInTheErrorQueue(bool closeFirst)
    {
        // arrange
        var ledger = Consuming(Orders, Errors);
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders));
        var moved = Copy(MessageDeliveryKind.Enqueued, Errors);
        var enter = () => ledger.Account(moved);
        var leave = () => ledger.Account(Copy(MessageDeliveryKind.Acknowledged, Orders));
        var (first, second) = closeFirst ? (leave, enter) : (enter, leave);
        first();

        // act
        second();

        // assert
        Assert.Equal([moved], Pending(ledger).Select(p => p.Event));
    }

    [Fact]
    public void Pending_Should_KeepTheCopy_When_AnotherBrokerClosesTheSameAddressAndId()
    {
        // arrange
        var ledger = Consuming(Orders);
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders));

        // act
        ledger.Account(Copy(MessageDeliveryKind.Acknowledged, Orders) with { Broker = "other" });

        // assert
        Assert.Equal([PendingWorkKind.QueuedCopy], Kinds(ledger));
    }

    [Theory]
    [InlineData(Broker, Audit)]
    [InlineData("other", Orders)]
    public void Pending_Should_IgnoreTheCopy_When_NobodyConsumesItsQueue(
        string broker,
        string consumed)
    {
        // arrange
        var ledger = new WorkLedger(TimeProvider.System);
        ledger.Account(Receiver(MessageDeliveryKind.ReceiverStarted, consumed) with
        {
            Broker = broker
        });

        // act
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders));

        // assert
        Assert.Empty(Pending(ledger));
    }

    [Fact]
    public void Pending_Should_FollowTheReceivers_When_AQueueGainsAndLosesThem()
    {
        // arrange
        var ledger = new WorkLedger(TimeProvider.System);
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders));
        ledger.Account(Receiver(MessageDeliveryKind.ReceiverStarted, Orders));
        ledger.Account(Receiver(MessageDeliveryKind.ReceiverStarted, Orders));

        // act
        ledger.Account(Receiver(MessageDeliveryKind.ReceiverStopped, Orders));
        var withOne = Kinds(ledger);
        ledger.Account(Receiver(MessageDeliveryKind.ReceiverStopped, Orders));

        // assert
        Assert.Equal([PendingWorkKind.QueuedCopy], withOne);
        Assert.Empty(Pending(ledger));
    }

    [Fact]
    public void Pending_Should_ListTheCopy_When_OnlyAnotherLedgerConsumesItsQueue()
    {
        // arrange
        var sender = new WorkLedger(TimeProvider.System);
        var receiver = Consuming(Orders);

        // act
        sender.Account(Copy(MessageDeliveryKind.Enqueued, Orders));

        // assert
        Assert.Equal(
            [PendingWorkKind.QueuedCopy],
            Pending(sender, receiver).Select(p => p.Kind));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Pending_Should_ListTheScope_When_ItIsOpen(bool dispatch)
    {
        // arrange
        var (started, ended, kind) = dispatch
            ? (HarnessStage.DispatchStarted, HarnessStage.DispatchEnded, PendingWorkKind.Dispatch)
            : (HarnessStage.ReceiveStarted, HarnessStage.ReceiveEnded, PendingWorkKind.Receive);
        var ledger = new WorkLedger(TimeProvider.System);
        var work = new object();

        // act
        ledger.Account(new HarnessEvent { Stage = started, Work = work });
        var open = Kinds(ledger);
        ledger.Account(new HarnessEvent { Stage = ended, Work = work });

        // assert
        Assert.Equal([kind], open);
        Assert.Empty(Pending(ledger));
    }

    [Fact]
    public void Pending_Should_ListTheRedelivery_When_NoReceiveScopeOfItIsOpen()
    {
        // arrange
        var ledger = new WorkLedger(TimeProvider.System);
        var received = new HarnessEvent
        {
            Stage = HarnessStage.ReceiveStarted,
            Work = new object(),
            DeliveryId = "d1"
        };

        // act
        ledger.StartRedelivery(
            new HarnessEvent { Stage = HarnessStage.Delivery, DeliveryId = "d1" });
        var started = Kinds(ledger);
        ledger.Account(received);
        var open = Kinds(ledger);
        // An exception can still leave the pipeline after the scope.
        ledger.Account(received with { Stage = HarnessStage.ReceiveEnded });
        var closed = Kinds(ledger);
        ledger.EndRedelivery("d1");

        // assert
        Assert.Equal([PendingWorkKind.Redelivery], started);
        Assert.Equal([PendingWorkKind.Receive], open);
        Assert.Equal([PendingWorkKind.Redelivery], closed);
        Assert.Empty(Pending(ledger));
    }

    [Theory]
    [InlineData(MessageDeliveryKind.TransportSending, MessageDeliveryKind.TransportSent)]
    [InlineData(MessageDeliveryKind.TransportSending, MessageDeliveryKind.TransportFailed)]
    [InlineData(MessageDeliveryKind.ScheduleReleased, MessageDeliveryKind.TransportSent)]
    [InlineData(MessageDeliveryKind.ScheduleReleased, MessageDeliveryKind.TransportFailed)]
    public void Pending_Should_ListTheSend_When_TheTransportHasNotReturned(
        MessageDeliveryKind opening,
        MessageDeliveryKind closing)
    {
        // arrange
        var ledger = new WorkLedger(TimeProvider.System);
        var context = new object();

        // act
        ledger.Account(Send(opening, context));
        var sending = Kinds(ledger);
        ledger.Account(Send(closing, context));

        // assert
        Assert.Equal([PendingWorkKind.Send], sending);
        Assert.Empty(Pending(ledger));
    }

    [Fact]
    public void Pending_Should_ListOneSend_When_AReleasedMessageReachesTheTransport()
    {
        // arrange
        var ledger = new WorkLedger(TimeProvider.System);
        var context = new object();
        ledger.Account(Send(MessageDeliveryKind.ScheduleReleased, context));

        // act
        ledger.Account(Send(MessageDeliveryKind.TransportSending, context));
        var sending = Kinds(ledger);
        ledger.Account(Send(MessageDeliveryKind.TransportSent, context));

        // assert
        Assert.Equal([PendingWorkKind.Send], sending);
        Assert.Empty(Pending(ledger));
    }

    [Fact]
    public void Pending_Should_KeepTheSecondSend_When_OneMessageIsSentTwiceAtOnce()
    {
        // arrange
        var ledger = new WorkLedger(TimeProvider.System);
        var first = new object();
        ledger.Account(Send(MessageDeliveryKind.TransportSending, first));
        var second = Send(MessageDeliveryKind.TransportSending, new object());
        ledger.Account(second);

        // act
        ledger.Account(Send(MessageDeliveryKind.TransportSent, first));

        // assert
        Assert.Equal([second], Pending(ledger).Select(p => p.Event));
    }

    [Fact]
    public void Pending_Should_ListTheScheduledMessage_When_ItIsDueByTheClock()
    {
        // arrange
        var clock = new FakeTimeProvider(s_now);
        var ledger = new WorkLedger(clock);
        ledger.Account(Scheduled("t1", s_later));
        var parked = Kinds(ledger);

        // act
        clock.Advance(TimeSpan.FromHours(1));

        // assert
        Assert.Empty(parked);
        Assert.Equal([PendingWorkKind.Scheduled], Kinds(ledger));
    }

    [Theory]
    [InlineData(MessageDeliveryKind.ScheduleRelayed, false, false)]
    [InlineData(MessageDeliveryKind.ScheduleRelayed, true, false)]
    [InlineData(MessageDeliveryKind.ScheduleRelayed, false, true)]
    [InlineData(MessageDeliveryKind.ScheduleRelayed, true, true)]
    [InlineData(MessageDeliveryKind.ScheduleCancelled, false, false)]
    [InlineData(MessageDeliveryKind.ScheduleCancelled, true, false)]
    [InlineData(MessageDeliveryKind.ScheduleCancelled, false, true)]
    [InlineData(MessageDeliveryKind.Discarded, false, false)]
    [InlineData(MessageDeliveryKind.Discarded, true, true)]
    public void Pending_Should_BeEmpty_When_TheScheduleEnds(
        MessageDeliveryKind ending,
        bool scheduledLast,
        bool otherLedger)
    {
        // arrange
        var scheduler = new WorkLedger(new FakeTimeProvider(s_later));
        var releaser = otherLedger ? new WorkLedger(new FakeTimeProvider(s_later)) : scheduler;
        var context = new object();
        var schedule = () => scheduler.Account(Scheduled("t1", s_later));
        var end = () =>
        {
            releaser.Account(Send(ending, context) with { Token = "t1" });
            releaser.Account(Send(MessageDeliveryKind.TransportSent, context));
        };
        var (first, second) = scheduledLast ? (end, schedule) : (schedule, end);
        first();

        // act
        second();

        // assert
        Assert.Empty(Pending(scheduler, releaser));
    }

    [Fact]
    public void Pending_Should_BeEmpty_When_TheTransactionOfTheSchedulingIsStillOpen()
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_later));

        // act
        ledger.Account(ScheduledInTransaction("t1", s_later));

        // assert
        Assert.Empty(Pending(ledger));
        Assert.Empty(Parked(ledger));
    }

    [Fact]
    public void Pending_Should_ListTheMessageFromItsDueTime_When_TheSchedulingIsCommitted()
    {
        // arrange
        var clock = new FakeTimeProvider(s_now);
        var ledger = new WorkLedger(clock);
        var scheduled = ScheduledInTransaction("t1", s_later);
        ledger.Account(scheduled);

        // act
        ledger.Account(Outcome(MessageDeliveryKind.ScheduleCommitted, "t1"));
        var parked = Parked(ledger);
        var early = Pending(ledger);
        clock.Advance(TimeSpan.FromHours(1));

        // assert
        Assert.Equal([s_later], parked.Select(p => p.Due));
        Assert.Empty(early);
        Assert.Equal([new PendingWork(PendingWorkKind.Scheduled, scheduled)], Pending(ledger));
    }

    [Theory]
    [InlineData(
        MessageDeliveryKind.ScheduleCommitted,
        MessageDeliveryKind.ScheduleRelayed)]
    [InlineData(
        MessageDeliveryKind.ScheduleRelayed,
        MessageDeliveryKind.ScheduleCommitted)]
    [InlineData(
        MessageDeliveryKind.ScheduleReleased,
        MessageDeliveryKind.ScheduleCommitted,
        MessageDeliveryKind.ScheduleRelayed)]
    [InlineData(
        MessageDeliveryKind.ScheduleReleased,
        MessageDeliveryKind.ScheduleRelayed,
        MessageDeliveryKind.ScheduleCommitted)]
    public void Pending_Should_BeEmpty_When_TheCommittedMessageIsRelayed(
        params MessageDeliveryKind[] events)
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_now));
        ledger.Account(ScheduledInTransaction("t1", s_later));

        // act
        foreach (var kind in events)
        {
            ledger.Account(Outcome(kind, "t1"));
        }

        // assert
        Assert.Empty(Pending(ledger));
        Assert.Empty(Parked(ledger));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pending_Should_KeepTheReleasedMessage_When_ItIsNotRelayed(bool isInTransaction)
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_later));
        ledger.Account(
            isInTransaction
                ? ScheduledInTransaction("t1", s_later)
                : Scheduled("t1", s_later));

        // act
        ledger.Account(Outcome(MessageDeliveryKind.ScheduleReleased, "t1"));

        // assert
        Assert.Equal([PendingWorkKind.Scheduled], Kinds(ledger));
        Assert.Equal([s_later], Pending(ledger).Select(p => p.Event.DueTime));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pending_Should_KeepTheMessageWithItsLastFailure_When_TheSendFails(
        bool releasedAgain)
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_later));
        var failure = new InvalidOperationException("The broker is unreachable.");
        ledger.Account(Scheduled("t1", s_later));
        ledger.Account(Outcome(MessageDeliveryKind.ScheduleReleased, "t1"));

        // act
        ledger.Account(ScheduleRelayFailed("t1", failure));
        if (releasedAgain)
        {
            ledger.Account(Outcome(MessageDeliveryKind.ScheduleReleased, "t1"));
        }

        // assert
        var work = Assert.Single(Pending(ledger));
        Assert.Equal(PendingWorkKind.Scheduled, work.Kind);
        Assert.Same(failure, work.Event.Exception);
        Assert.Empty(Parked(ledger));
    }

    // A row that cannot be read or routed fails without having been released.
    [Fact]
    public void Pending_Should_ListTheMessage_When_OnlyItsFailureIsKnown()
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_now));
        var failed = ScheduleRelayFailed("t1", new InvalidOperationException("Unreadable."));

        // act
        ledger.Account(failed);

        // assert
        Assert.Equal([new PendingWork(PendingWorkKind.Scheduled, failed)], Pending(ledger));
    }

    [Theory]
    [InlineData(MessageDeliveryKind.ScheduleRelayed)]
    [InlineData(MessageDeliveryKind.ScheduleCancelled)]
    [InlineData(MessageDeliveryKind.Discarded)]
    public void Pending_Should_BeEmpty_When_AFailedMessageIsGivenUpOrSent(
        MessageDeliveryKind ending)
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_later));
        ledger.Account(Scheduled("t1", s_later));
        ledger.Account(ScheduleRelayFailed("t1", new InvalidOperationException("Failed.")));

        // act
        ledger.Account(Outcome(ending, "t1") with { TransactionId = null });

        // assert
        Assert.Empty(Pending(ledger));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pending_Should_ListTheMessageOnce_When_AnotherLedgerDispatchesIt(bool relayed)
    {
        // arrange
        var sender = new WorkLedger(new FakeTimeProvider(s_later));
        var dispatcher = new WorkLedger(new FakeTimeProvider(s_later));
        sender.Account(Scheduled("t1", s_later));
        dispatcher.Account(Outcome(MessageDeliveryKind.ScheduleReleased, "t1"));

        // act
        if (relayed)
        {
            dispatcher.Account(Outcome(MessageDeliveryKind.ScheduleRelayed, "t1"));
        }

        // assert
        Assert.Equal(relayed ? 0 : 1, Pending(sender, dispatcher).Count);
    }

    [Fact]
    public void Pending_Should_NotListTheMessage_When_TheSchedulingIsRolledBack()
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_later));
        ledger.Account(ScheduledInTransaction("t1", s_later));

        // act
        ledger.Account(Outcome(MessageDeliveryKind.ScheduleRolledBack, "t1"));

        // assert
        Assert.Empty(Pending(ledger));
        Assert.Empty(Parked(ledger));
    }

    // One outcome covers a scheduling and a cancellation of the same transaction.
    [Theory]
    [InlineData(MessageDeliveryKind.ScheduleCommitted, 1)]
    [InlineData(MessageDeliveryKind.ScheduleRolledBack, 0)]
    public void Pending_Should_FollowTheScheduling_When_TheTransactionAlsoCancels(
        MessageDeliveryKind outcome,
        int pending)
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_later));
        ledger.Account(ScheduledInTransaction("t1", s_later));
        ledger.Account(CancelledInTransaction("t1", s_transaction));

        // act
        ledger.Account(Outcome(outcome, "t1"));

        // assert
        Assert.Equal(pending, Pending(ledger).Count);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(MessageDeliveryKind.ScheduleCommitted, 0)]
    [InlineData(MessageDeliveryKind.ScheduleRolledBack, 1)]
    public void Pending_Should_KeepTheMessage_When_ItsCancellationIsNotCommitted(
        MessageDeliveryKind? outcome,
        int pending)
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_later));
        ledger.Account(Scheduled("t1", s_later));
        ledger.Account(CancelledInTransaction("t1", s_otherTransaction));

        // act
        if (outcome is { } kind)
        {
            ledger.Account(Outcome(kind, "t1") with { TransactionId = s_otherTransaction });
        }

        // assert
        Assert.Equal(pending, Pending(ledger).Count);
    }

    [Theory]
    [InlineData(
        MessageDeliveryKind.ScheduleRelayed,
        MessageDeliveryKind.ScheduleCommitted)]
    [InlineData(
        MessageDeliveryKind.ScheduleCommitted,
        MessageDeliveryKind.ScheduleRelayed)]
    [InlineData(
        MessageDeliveryKind.ScheduleRelayed,
        MessageDeliveryKind.ScheduleRolledBack)]
    public void Pending_Should_BeEmpty_When_TheCancelledMessageWasSent(
        MessageDeliveryKind first,
        MessageDeliveryKind second)
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_later));
        ledger.Account(Scheduled("t1", s_later));
        ledger.Account(CancelledInTransaction("t1", s_transaction));

        // act
        ledger.Account(Outcome(first, "t1"));
        ledger.Account(Outcome(second, "t1"));

        // assert
        Assert.Empty(Pending(ledger));
        Assert.Empty(Parked(ledger));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unknown_Should_ListTheScheduling_When_ItsOutcomeIsUnknown(bool isCancellation)
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_later));
        var scheduled = isCancellation
            ? Scheduled("t1", s_later)
            : ScheduledInTransaction("t1", s_later);
        var failure = new InvalidOperationException("The connection was lost.");
        ledger.Account(scheduled);
        if (isCancellation)
        {
            ledger.Account(CancelledInTransaction("t1", s_transaction));
        }

        // act
        ledger.Account(
            Outcome(MessageDeliveryKind.ScheduleOutcomeUnknown, "t1") with
            {
                Exception = failure
            });

        // assert
        var expected = scheduled with { Exception = failure };
        Assert.Equal(
            [
                isCancellation
                    ? expected with { Delivery = MessageDeliveryKind.ScheduleCancelled }
                    : expected
            ],
            Unknown(ledger));
    }

    // Only a cancellation that took the message back answers what became of the scheduling.
    [Theory]
    [InlineData(MessageDeliveryKind.ScheduleRolledBack, false, 1)]
    [InlineData(MessageDeliveryKind.ScheduleRolledBack, true, 1)]
    [InlineData(MessageDeliveryKind.ScheduleCommitted, false, 0)]
    [InlineData(MessageDeliveryKind.ScheduleCommitted, true, 0)]
    public void Unknown_Should_FollowTheOutcome_When_AnotherTransactionCancels(
        MessageDeliveryKind outcome,
        bool cancelledFirst,
        int unknown)
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_later));
        ledger.Account(ScheduledInTransaction("t1", s_later));
        var lose = () => ledger.Account(
            Outcome(MessageDeliveryKind.ScheduleOutcomeUnknown, "t1"));
        var cancel = () =>
        {
            ledger.Account(CancelledInTransaction("t1", s_otherTransaction));
            ledger.Account(Outcome(outcome, "t1") with { TransactionId = s_otherTransaction });
        };
        var (first, second) = cancelledFirst ? (cancel, lose) : (lose, cancel);
        first();

        // act
        second();

        // assert
        Assert.Equal(unknown, Unknown(ledger).Count);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Unknown_Should_BeEmpty_When_TheMessageIsCancelledWithoutATransaction(
        bool cancelledFirst,
        bool otherLedger)
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_later));
        var canceller = otherLedger ? new WorkLedger(TimeProvider.System) : ledger;
        ledger.Account(ScheduledInTransaction("t1", s_later));
        var lose = () => ledger.Account(
            Outcome(MessageDeliveryKind.ScheduleOutcomeUnknown, "t1"));
        var cancel = () => canceller.Account(Cancelled("t1"));
        var (first, second) = cancelledFirst ? (cancel, lose) : (lose, cancel);
        first();

        // act
        second();

        // assert
        Assert.Empty(Unknown(ledger, canceller));
        Assert.Empty(Pending(ledger, canceller));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unknown_Should_StayEmpty_When_TheLedgerThatEndedTheMessageIsCleared(
        bool isCancelled)
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_later));
        var other = new WorkLedger(TimeProvider.System);
        ledger.Account(ScheduledInTransaction("t1", s_later));
        ledger.Account(Outcome(MessageDeliveryKind.ScheduleOutcomeUnknown, "t1"));
        other.Account(
            isCancelled ? Cancelled("t1") : Outcome(MessageDeliveryKind.ScheduleRelayed, "t1"));
        WorkLedger.Settle([ledger, other]);

        // act
        other.Clear();

        // assert
        Assert.Empty(Unknown(ledger, other));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Unknown_Should_ListTheScheduling_When_ACancellationIsUnknownToo(
        bool cancellationFirst,
        bool otherLedger)
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_later));
        var canceller = otherLedger ? new WorkLedger(TimeProvider.System) : ledger;
        var scheduled = ScheduledInTransaction("t1", s_later);
        var failure = new InvalidOperationException("The scheduling was lost.");
        ledger.Account(scheduled);
        canceller.Account(CancelledInTransaction("t1", s_otherTransaction));
        var loseScheduling = () => ledger.Account(
            Outcome(MessageDeliveryKind.ScheduleOutcomeUnknown, "t1") with
            {
                Exception = failure
            });
        var loseCancellation = () => canceller.Account(
            Outcome(MessageDeliveryKind.ScheduleOutcomeUnknown, "t1") with
            {
                TransactionId = s_otherTransaction
            });
        var (first, second) = cancellationFirst
            ? (loseCancellation, loseScheduling)
            : (loseScheduling, loseCancellation);
        first();

        // act
        second();

        // assert
        Assert.Equal([scheduled with { Exception = failure }], Unknown(ledger, canceller));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unknown_Should_KeepTheCancellation_When_TheSchedulingTurnsOutCommitted(
        bool cancellationFirst)
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_later));
        ledger.Account(ScheduledInTransaction("t1", s_later));
        ledger.Account(CancelledInTransaction("t1", s_otherTransaction));
        var loseScheduling = () => ledger.Account(
            Outcome(MessageDeliveryKind.ScheduleOutcomeUnknown, "t1"));
        var loseCancellation = () => ledger.Account(
            Outcome(MessageDeliveryKind.ScheduleOutcomeUnknown, "t1") with
            {
                TransactionId = s_otherTransaction
            });
        var (first, second) = cancellationFirst
            ? (loseCancellation, loseScheduling)
            : (loseScheduling, loseCancellation);
        first();
        second();

        // act
        ledger.Account(Outcome(MessageDeliveryKind.ScheduleCommitted, "t1"));

        // assert
        var unknown = Assert.Single(Unknown(ledger));
        Assert.Equal(MessageDeliveryKind.ScheduleCancelled, unknown.Delivery);
    }

    [Theory]
    [InlineData(MessageDeliveryKind.ScheduleCommitted, 1)]
    [InlineData(MessageDeliveryKind.ScheduleRolledBack, 0)]
    public void Pending_Should_FollowTheScheduling_When_ItsOutcomeIsToldAfterAll(
        MessageDeliveryKind outcome,
        int pending)
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_later));
        ledger.Account(ScheduledInTransaction("t1", s_later));
        ledger.Account(Outcome(MessageDeliveryKind.ScheduleOutcomeUnknown, "t1"));

        // act
        ledger.Account(Outcome(outcome, "t1"));

        // assert
        Assert.Empty(Unknown(ledger));
        Assert.Equal(pending, Pending(ledger).Count);
    }

    [Theory]
    [InlineData(MessageDeliveryKind.ScheduleCommitted, 0)]
    [InlineData(MessageDeliveryKind.ScheduleRolledBack, 1)]
    public void Pending_Should_FollowTheCancellation_When_ItsOutcomeIsToldAfterAll(
        MessageDeliveryKind outcome,
        int pending)
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_later));
        ledger.Account(Scheduled("t1", s_later));
        ledger.Account(CancelledInTransaction("t1", s_transaction));
        ledger.Account(Outcome(MessageDeliveryKind.ScheduleOutcomeUnknown, "t1"));

        // act
        ledger.Account(Outcome(outcome, "t1"));

        // assert
        Assert.Empty(Unknown(ledger));
        Assert.Equal(pending, Pending(ledger).Count);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Unknown_Should_BeEmpty_When_TheScheduledMessageIsRelayed(
        bool relayedFirst,
        bool otherLedger)
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_later));
        var dispatcher = otherLedger ? new WorkLedger(TimeProvider.System) : ledger;
        ledger.Account(ScheduledInTransaction("t1", s_later));
        var lose = () => ledger.Account(
            Outcome(MessageDeliveryKind.ScheduleOutcomeUnknown, "t1"));
        var send = () => dispatcher.Account(
            Outcome(MessageDeliveryKind.ScheduleRelayed, "t1"));
        var (first, second) = relayedFirst ? (send, lose) : (lose, send);
        first();

        // act
        second();

        // assert
        Assert.Empty(Unknown(ledger, dispatcher));
        Assert.Empty(Pending(ledger, dispatcher));
    }

    [Fact]
    public void Clear_Should_ForgetTheSchedulings_When_TheyAreNotDone()
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_later));
        ledger.Account(ScheduledInTransaction("t1", s_later));
        ledger.Account(Outcome(MessageDeliveryKind.ScheduleOutcomeUnknown, "t1"));
        ledger.Account(Outcome(MessageDeliveryKind.ScheduleReleased, "t2"));
        ledger.Account(CancelledInTransaction("t3", s_transaction));

        // act
        ledger.Clear();
        ledger.Account(Scheduled("t3", s_later));
        ledger.Account(Outcome(MessageDeliveryKind.ScheduleCommitted, "t1"));
        ledger.Account(Outcome(MessageDeliveryKind.ScheduleCommitted, "t3"));

        // assert
        Assert.Equal([PendingWorkKind.Scheduled], Kinds(ledger));
        Assert.Empty(Unknown(ledger));
    }

    [Fact]
    public void Pending_Should_BeEmpty_When_TheScheduledMessageReachedNoQueue()
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_later));

        // act
        ledger.Account(Scheduled(string.Empty, s_now));

        // assert
        Assert.Empty(Pending(ledger));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pending_Should_ListOnlyTheDueCopy_When_TheTransportKeepsItInItsQueue(
        bool scheduledFirst)
    {
        // arrange
        var clock = new FakeTimeProvider(s_now);
        var ledger = Consuming(clock, Orders);
        var enqueue = () => ledger.Account(ScheduledCopy(Orders, "d1", "t1"));
        var schedule = () => ledger.Account(Scheduled("t1", s_later));
        var (first, second) = scheduledFirst ? (schedule, enqueue) : (enqueue, schedule);
        first();
        second();
        var parked = Kinds(ledger);

        // act
        clock.Advance(TimeSpan.FromHours(1));

        // assert
        Assert.Empty(parked);
        Assert.Equal([PendingWorkKind.QueuedCopy], Kinds(ledger));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pending_Should_BeEmpty_When_ScheduledArrivesAfterEveryCopyWasClosed(
        bool closeBeforeOpen)
    {
        // arrange
        var ledger = Consuming(new FakeTimeProvider(s_later), Orders);
        var open = () => ledger.Account(ScheduledCopy(Orders, "d1", "t1"));
        var close = () => ledger.Account(Copy(MessageDeliveryKind.Acknowledged, Orders, "d1"));
        var (first, second) = closeBeforeOpen ? (close, open) : (open, close);
        first();
        second();

        // act
        ledger.Account(Scheduled("t1", s_later));

        // assert
        Assert.Empty(Pending(ledger));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pending_Should_BeEmpty_When_TheScheduleOfQueuedCopiesIsCancelled(bool otherLedger)
    {
        // arrange
        var sender = Consuming(new FakeTimeProvider(s_later), Orders, Audit);
        var canceller = otherLedger ? new WorkLedger(TimeProvider.System) : sender;
        sender.Account(ScheduledCopy(Orders, "d1", "t1"));
        sender.Account(ScheduledCopy(Audit, "d2", "t1"));
        sender.Account(Scheduled("t1", s_later));

        // act
        canceller.Account(Cancelled("t1"));

        // assert
        Assert.Empty(Pending(sender, canceller));
    }

    [Theory]
    [InlineData(MessageDeliveryKind.Released, false)]
    [InlineData(MessageDeliveryKind.Released, true)]
    [InlineData(MessageDeliveryKind.SettlementFailed, false)]
    public void Pending_Should_KeepOnlyTheDeliveredCopy_When_TheScheduleIsCancelled(
        MessageDeliveryKind settlement,
        bool otherLedger)
    {
        // arrange
        var sender = Consuming(new FakeTimeProvider(s_later), Orders, Audit);
        var receiver = otherLedger ? new WorkLedger(TimeProvider.System) : sender;
        var delivered = ScheduledCopy(Orders, "d1", "t1");
        sender.Account(delivered);
        sender.Account(ScheduledCopy(Audit, "d2", "t1"));
        sender.Account(Scheduled("t1", s_later));
        receiver.Account(Copy(settlement, Orders, "d1"));

        // act
        sender.Account(Cancelled("t1"));

        // assert
        Assert.Equal(
            [new PendingWork(PendingWorkKind.QueuedCopy, delivered)],
            Pending(sender, receiver));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pending_Should_KeepTheCopy_When_TheScheduleIsCancelledWhileItIsHandled(
        bool otherLedger)
    {
        // arrange
        var sender = Consuming(new FakeTimeProvider(s_later), Orders);
        var receiver = otherLedger ? new WorkLedger(TimeProvider.System) : sender;
        var delivered = ScheduledCopy(Orders, "d1", "t1");
        var work = new object();
        sender.Account(delivered);
        sender.Account(Scheduled("t1", s_later));
        receiver.Account(Receive(HarnessStage.ReceiveStarted, work));

        // act
        sender.Account(Cancelled("t1"));
        var handling = Pending(sender, receiver).Select(p => p.Kind).Order().ToArray();
        receiver.Account(Copy(MessageDeliveryKind.Released, Orders));
        receiver.Account(Receive(HarnessStage.ReceiveEnded, work));

        // assert
        Assert.Equal([PendingWorkKind.Receive, PendingWorkKind.QueuedCopy], handling);
        Assert.Equal(
            [new PendingWork(PendingWorkKind.QueuedCopy, delivered)],
            Pending(sender, receiver));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pending_Should_ParkScopeAndCopy_When_ARetryWaitsOnATestClock(bool otherLedger)
    {
        // arrange
        var receiver = Consuming(new FakeTimeProvider(s_now), Orders);
        var sender = otherLedger ? new WorkLedger(TimeProvider.System) : receiver;
        sender.Account(Copy(MessageDeliveryKind.Enqueued, Orders));
        receiver.Account(Receive(HarnessStage.ReceiveStarted, new object()));

        // act
        receiver.Account(Retrying());

        // assert
        Assert.Empty(Pending(sender, receiver));
    }

    [Fact]
    public void Pending_Should_KeepTheDelivery_When_ARetryWaitsOnTheSystemClock()
    {
        // arrange
        var ledger = Delivering(TimeProvider.System);

        // act
        ledger.Account(Retrying());

        // assert
        Assert.Equal([PendingWorkKind.Receive, PendingWorkKind.QueuedCopy], Kinds(ledger));
    }

    [Fact]
    public void Pending_Should_KeepTheDelivery_When_TheRetryDoesNotWait()
    {
        // arrange
        var ledger = Delivering(new FakeTimeProvider(s_now));

        // act
        ledger.Account(Retrying() with { Parked = null, DueTime = null });

        // assert
        Assert.Equal([PendingWorkKind.Receive, PendingWorkKind.QueuedCopy], Kinds(ledger));
    }

    [Fact]
    public void Pending_Should_ListTheDeliveryAgain_When_TheNextAttemptStarts()
    {
        // arrange
        var ledger = Delivering(new FakeTimeProvider(s_now));
        ledger.Account(Retrying());

        // act
        ledger.Account(Retrying() with { Delivery = MessageDeliveryKind.AttemptStarted });

        // assert
        Assert.Equal([PendingWorkKind.Receive, PendingWorkKind.QueuedCopy], Kinds(ledger));
    }

    [Fact]
    public void Pending_Should_ListTheCopyAgain_When_TheReceiveScopeCloses()
    {
        // arrange
        var ledger = Consuming(new FakeTimeProvider(s_now), Orders);
        var work = new object();
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders));
        ledger.Account(Receive(HarnessStage.ReceiveStarted, work));
        ledger.Account(Retrying());

        // act
        ledger.Account(Receive(HarnessStage.ReceiveEnded, work));

        // assert
        Assert.Equal([PendingWorkKind.QueuedCopy], Kinds(ledger));
    }

    [Fact]
    public void Pending_Should_KeepTheOtherDelivery_When_OneWaitsForItsRetry()
    {
        // arrange
        var ledger = Delivering(new FakeTimeProvider(s_now));
        var other = Copy(MessageDeliveryKind.Enqueued, Orders, "d2");
        ledger.Account(other);

        // act
        ledger.Account(Retrying());

        // assert
        Assert.Equal([other], Pending(ledger).Select(p => p.Event));
    }

    [Fact]
    public void Pending_Should_ParkTheRequester_When_ItsRequestGetsNoAnswerBeforeItIsDue()
    {
        // arrange
        var clock = new FakeTimeProvider(s_now);
        var ledger = Delivering(clock);
        Request(ledger, "r1");
        ledger.LeaveUnanswered("r1", s_later);
        var parked = Kinds(ledger);

        // act
        clock.Advance(TimeSpan.FromHours(1));

        // assert
        Assert.Empty(parked);
        Assert.Equal([PendingWorkKind.Receive, PendingWorkKind.QueuedCopy], Kinds(ledger));
    }

    [Fact]
    public void Pending_Should_KeepTheRequester_When_ItNoLongerWaitsForTheReply()
    {
        // arrange
        var ledger = Delivering(new FakeTimeProvider(s_now));
        var isAwaited = true;
        Request(ledger, "r1", () => isAwaited);
        ledger.LeaveUnanswered("r1", s_later);

        // act
        isAwaited = false;

        // assert
        Assert.Equal([PendingWorkKind.Receive, PendingWorkKind.QueuedCopy], Kinds(ledger));
    }

    [Fact]
    public void Pending_Should_KeepTheRequester_When_NoAnswerIsAwaitedOnTheSystemClock()
    {
        // arrange
        var ledger = Delivering(TimeProvider.System);
        Request(ledger, "r1");

        // act
        ledger.LeaveUnanswered("r1", DateTimeOffset.MaxValue);

        // assert
        Assert.Equal([PendingWorkKind.Receive, PendingWorkKind.QueuedCopy], Kinds(ledger));
    }

    [Fact]
    public void Pending_Should_KeepTheRequester_When_ItsNextAttemptStarts()
    {
        // arrange
        var ledger = Delivering(new FakeTimeProvider(s_now));
        Request(ledger, "r1");
        ledger.LeaveUnanswered("r1", s_later);

        // act
        ledger.Account(Retrying() with { Delivery = MessageDeliveryKind.AttemptStarted });

        // assert
        Assert.Equal([PendingWorkKind.Receive, PendingWorkKind.QueuedCopy], Kinds(ledger));
    }

    [Fact]
    public void Pending_Should_BeEmpty_When_ASagaReportsAStep()
    {
        // arrange
        var ledger = Consuming(Orders);
        var step = Copy(MessageDeliveryKind.SagaTransitioned, Orders) with
        {
            Work = new object(),
            Source = Orders
        };

        // act
        ledger.Account(step);

        // assert
        Assert.Empty(Pending(ledger));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pending_Should_ParkTheDelivery_When_ItWaitsAtAnOpenCircuit(bool isDelivering)
    {
        // arrange
        // A message at the breaker of the transport has no receive scope yet.
        var clock = new FakeTimeProvider(s_now);
        var ledger = isDelivering ? Delivering(clock) : Consuming(clock, Orders);
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders));
        var before = Kinds(ledger);

        // act
        ledger.Account(CircuitOpen());
        var parked = Kinds(ledger);
        clock.Advance(TimeSpan.FromHours(1));

        // assert
        Assert.NotEmpty(before);
        Assert.Empty(parked);
        Assert.Equal(before, Kinds(ledger));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("d1", true)]
    public void Pending_Should_KeepTheDelivery_When_TheCircuitWaitCannotBeParked(
        string? deliveryId,
        bool systemClock)
    {
        // arrange
        var ledger = Delivering(systemClock ? TimeProvider.System : new FakeTimeProvider(s_now));

        // act
        ledger.Account(CircuitOpen() with { DeliveryId = deliveryId });

        // assert
        Assert.Equal([PendingWorkKind.Receive, PendingWorkKind.QueuedCopy], Kinds(ledger));
    }

    [Fact]
    public void Pending_Should_ParkTheDelivery_When_ItWaitsForItsBatchOnATestClock()
    {
        // arrange
        var clock = new FakeTimeProvider(s_now);
        var ledger = Delivering(clock);

        // act
        ledger.Account(BatchWaiting());
        var pending = Kinds(ledger);
        var parked = Parked(ledger).Select(p => (p.Kind, p.Due, p.Queue)).ToArray();
        clock.Advance(TimeSpan.FromHours(1));

        // assert
        Assert.Empty(pending);
        Assert.Equal([(ParkedDeliveryKind.Batch, s_later, Orders)], parked);
        Assert.Equal([PendingWorkKind.Receive, PendingWorkKind.QueuedCopy], Kinds(ledger));
    }

    [Fact]
    public void Pending_Should_KeepTheDelivery_When_ABatchCollectsOnTheSystemClock()
    {
        // arrange
        var ledger = Delivering(TimeProvider.System);

        // act
        ledger.Account(BatchWaiting());

        // assert
        Assert.Equal([PendingWorkKind.Receive, PendingWorkKind.QueuedCopy], Kinds(ledger));
    }

    [Fact]
    public void Pending_Should_ListTheDeliveryAgain_When_TheAttemptOfItsBatchStarts()
    {
        // arrange
        var ledger = Delivering(new FakeTimeProvider(s_now));
        ledger.Account(BatchWaiting());

        // act
        ledger.Account(BatchWaiting() with { Delivery = MessageDeliveryKind.AttemptStarted });

        // assert
        Assert.Equal([PendingWorkKind.Receive, PendingWorkKind.QueuedCopy], Kinds(ledger));
    }

    // A waiting message that is cancelled has no event of its own.
    [Theory]
    [InlineData(MessageDeliveryKind.Retrying, ParkedDeliveryKind.Retry)]
    [InlineData(MessageDeliveryKind.CircuitOpen, ParkedDeliveryKind.CircuitBreaker)]
    [InlineData(MessageDeliveryKind.BatchWaiting, ParkedDeliveryKind.Batch)]
    public void Parked_Should_BeEmpty_When_TheReceiveScopeOfAWaitingMessageCloses(
        MessageDeliveryKind waiting,
        ParkedDeliveryKind kind)
    {
        // arrange
        var ledger = Consuming(new FakeTimeProvider(s_now), Orders);
        var work = new object();
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders));
        ledger.Account(Receive(HarnessStage.ReceiveStarted, work));
        ledger.Account(Retrying() with { Delivery = waiting, Parked = kind });

        // act
        ledger.Account(Receive(HarnessStage.ReceiveEnded, work));

        // assert
        Assert.Empty(Parked(ledger));
        Assert.Equal([PendingWorkKind.QueuedCopy], Kinds(ledger));
    }

    [Fact]
    public void Parked_Should_ListEachWaitWithItsDueTime_When_WorkOfEveryKindWaits()
    {
        // arrange
        var clock = new FakeTimeProvider(s_now);
        var ledger = Delivering(clock);
        ledger.Account(Retrying());
        Request(ledger, "r1");
        ledger.LeaveUnanswered("r1", s_later.AddMinutes(1));
        ledger.Account(Scheduled("t1", s_later.AddMinutes(2)) with
        {
            Parked = ParkedDeliveryKind.Scheduled
        });
        ledger.Account(Outbox(MessageDeliveryKind.OutboxStaged));

        // act
        ledger.Account(ParkedRelayFailed(new InvalidOperationException()));

        // assert
        Assert.Equal(
            [
                (ParkedDeliveryKind.Retry, s_later, Orders),
                (null, s_later.AddMinutes(1), Orders),
                (ParkedDeliveryKind.Scheduled, s_later.AddMinutes(2), null),
                (ParkedDeliveryKind.OutboxRelay, s_later, null)
            ],
            Parked(ledger).Select(p => (p.Kind, p.Due, p.Queue)));
    }

    [Fact]
    public void Parked_Should_BeEmpty_When_TheDueTimesHaveCome()
    {
        // arrange
        var clock = new FakeTimeProvider(s_now);
        var ledger = Delivering(clock);
        ledger.Account(Retrying());
        ledger.Account(Scheduled("t1", s_later));
        ledger.Account(Outbox(MessageDeliveryKind.OutboxStaged));
        ledger.Account(ParkedRelayFailed(new InvalidOperationException()));

        // act
        clock.Advance(TimeSpan.FromHours(1));

        // assert
        Assert.Empty(Parked(ledger));
    }

    [Theory]
    [InlineData(MessageDeliveryKind.ScheduleCancelled)]
    [InlineData(MessageDeliveryKind.ScheduleReleased)]
    public void Parked_Should_BeEmpty_When_TheScheduleEnds(MessageDeliveryKind ending)
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_now));
        ledger.Account(Scheduled("t1", s_later));

        // act
        ledger.Account(Scheduled("t1", null) with { Delivery = ending });

        // assert
        Assert.Empty(Parked(ledger));
    }

    [Fact]
    public void Parked_Should_DescribeTheWaitByItsCopy_When_TheReportHasNoEnvelope()
    {
        // arrange
        var ledger = Consuming(new FakeTimeProvider(s_now), Orders);
        var copy = Copy(MessageDeliveryKind.Enqueued, Orders) with { MessageId = "m1" };
        ledger.Account(copy);

        // act
        ledger.Account(CircuitOpen());

        // assert
        Assert.Same(copy, Assert.Single(Parked(ledger)).Event);
    }

    [Fact]
    public void Parked_Should_BeEmpty_When_ARequestOutlivesItsDelivery()
    {
        // arrange
        // The handler sent the request without awaiting it, and its delivery has ended.
        var ledger = Consuming(new FakeTimeProvider(s_now), Orders);
        Request(ledger, "r1");

        // act
        ledger.LeaveUnanswered("r1", s_later);

        // assert
        Assert.Empty(Parked(ledger));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pending_Should_ParkTheLaterRows_When_AnEarlierRowOfTheirTransactionFailed(
        bool commitFirst)
    {
        // arrange
        var clock = new FakeTimeProvider(s_now);
        var ledger = new WorkLedger(clock);
        var transaction = Guid.NewGuid();
        var first = Outbox(MessageDeliveryKind.OutboxStaged) with
        {
            TransactionId = transaction
        };
        var second = first with { OutboxRowId = s_otherRow };
        ledger.Account(first);
        ledger.Account(second);
        var commit = () =>
        {
            ledger.Account(first with { Delivery = MessageDeliveryKind.OutboxCommitted });
            ledger.Account(second with { Delivery = MessageDeliveryKind.OutboxCommitted });
        };
        var fail = () => ledger.Account(ParkedRelayFailed(new InvalidOperationException()));
        var (earlier, later) = commitFirst ? (commit, fail) : (fail, commit);
        earlier();

        // act
        later();
        var parked = Kinds(ledger);
        var waits = Parked(ledger).Select(p => p.Due).ToArray();
        clock.Advance(TimeSpan.FromHours(1));

        // assert
        Assert.Empty(parked);
        Assert.Equal([s_later, s_later], waits);
        Assert.Equal([PendingWorkKind.Outbox, PendingWorkKind.Outbox], Kinds(ledger));
    }

    [Fact]
    public void Pending_Should_KeepTheRow_When_AnotherTransactionWaitsForTheRelay()
    {
        // arrange
        var ledger = new WorkLedger(new FakeTimeProvider(s_now));
        var failing = Outbox(MessageDeliveryKind.OutboxStaged) with
        {
            TransactionId = Guid.NewGuid()
        };
        var other = failing with { OutboxRowId = s_otherRow, TransactionId = Guid.NewGuid() };
        ledger.Account(failing);
        ledger.Account(other);
        ledger.Account(other with { Delivery = MessageDeliveryKind.OutboxCommitted });

        // act
        ledger.Account(ParkedRelayFailed(new InvalidOperationException()));

        // assert
        Assert.Equal([other], Pending(ledger).Select(p => p.Event));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pending_Should_StayTheSame_When_TheSystemClockRunsTheRelay(bool relayed)
    {
        // arrange
        var ledger = new WorkLedger(TimeProvider.System);
        var first = Outbox(MessageDeliveryKind.OutboxStaged) with
        {
            TransactionId = Guid.NewGuid()
        };
        var second = first with { OutboxRowId = s_otherRow };
        ledger.Account(first);
        ledger.Account(second);
        ledger.Account(second with { Delivery = MessageDeliveryKind.OutboxCommitted });
        ledger.Account(ParkedRelayFailed(new InvalidOperationException()));

        // act
        if (relayed)
        {
            ledger.Account(Outbox(MessageDeliveryKind.OutboxRelayed));
        }

        // assert
        Assert.Equal(relayed ? 1 : 2, Pending(ledger).Count);
    }

    [Fact]
    public void Pending_Should_BeEmpty_When_AMessageIsOnlyStaged()
    {
        // arrange
        var ledger = new WorkLedger(TimeProvider.System);

        // act
        ledger.Account(Outbox(MessageDeliveryKind.OutboxStaged));

        // assert
        Assert.Empty(Pending(ledger));
    }

    [Fact]
    public void Pending_Should_ListTheStagedMessage_When_ItsTransactionCommits()
    {
        // arrange
        var ledger = new WorkLedger(TimeProvider.System);
        var staged = Outbox(MessageDeliveryKind.OutboxStaged);
        ledger.Account(staged);

        // act
        ledger.Account(Outbox(MessageDeliveryKind.OutboxCommitted));

        // assert
        Assert.Equal([new PendingWork(PendingWorkKind.Outbox, staged)], Pending(ledger));
    }

    [Theory]
    [InlineData(MessageDeliveryKind.OutboxRelayed, false)]
    [InlineData(MessageDeliveryKind.OutboxRelayed, true)]
    [InlineData(MessageDeliveryKind.OutboxRolledBack, false)]
    public void Pending_Should_BeEmpty_When_TheOutboxRowIsDone(
        MessageDeliveryKind ending,
        bool endFirst)
    {
        // arrange
        var ledger = Staged(TimeProvider.System);
        var commit = () => ledger.Account(Outbox(MessageDeliveryKind.OutboxCommitted));
        var end = () => ledger.Account(Outbox(ending));
        var (first, second) = endFirst ? (end, commit) : (commit, end);
        first();

        // act
        second();

        // assert
        Assert.Empty(Pending(ledger));
    }

    [Fact]
    public void Pending_Should_BeEmpty_When_AnotherLedgerRelaysTheRow()
    {
        // arrange
        var sender = Committed(TimeProvider.System);
        var relay = new WorkLedger(TimeProvider.System);

        // act
        relay.Account(Outbox(MessageDeliveryKind.OutboxRelayed));

        // assert
        Assert.Empty(Pending(sender, relay));
    }

    [Fact]
    public void Pending_Should_KeepTheOtherRow_When_OneRowOfTheSameMessageIsDone()
    {
        // arrange
        var ledger = Committed(TimeProvider.System);
        var other = Outbox(MessageDeliveryKind.OutboxStaged) with { OutboxRowId = s_otherRow };
        ledger.Account(other);
        ledger.Account(other with { Delivery = MessageDeliveryKind.OutboxCommitted });

        // act
        ledger.Account(Outbox(MessageDeliveryKind.OutboxRelayed));

        // assert
        Assert.Equal([other], Pending(ledger).Select(p => p.Event));
    }

    [Theory]
    [InlineData(MessageDeliveryKind.TransportSent)]
    [InlineData(MessageDeliveryKind.TransportFailed)]
    [InlineData(MessageDeliveryKind.Scheduled)]
    [InlineData(MessageDeliveryKind.Expired)]
    public void Pending_Should_KeepTheOutboxRow_When_TheSendOfTheRelayEnds(
        MessageDeliveryKind ending)
    {
        // arrange
        var ledger = Committed(TimeProvider.System);

        // act
        ledger.Account(Outbox(ending));

        // assert
        Assert.Equal([PendingWorkKind.Outbox], Kinds(ledger));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Pending_Should_KeepTheRowWithTheFailure_When_TheRelayFailsOnAnyClock(
        bool testClock,
        bool failFirst)
    {
        // arrange
        // The system clock ignores what parks the row, and a test clock gets no parked kind.
        var ledger = Staged(testClock ? new FakeTimeProvider(s_now) : TimeProvider.System);
        var failure = new InvalidOperationException("The broker is unreachable.");
        var failed = RelayFailed(failure) with
        {
            Parked = testClock ? null : ParkedDeliveryKind.OutboxRelay,
            DueTime = DateTimeOffset.MaxValue
        };
        var commit = () => ledger.Account(Outbox(MessageDeliveryKind.OutboxCommitted));
        var fail = () => ledger.Account(failed);
        var (first, second) = failFirst ? (fail, commit) : (commit, fail);
        first();

        // act
        second();

        // assert
        var pending = Assert.Single(Pending(ledger));
        Assert.Same(failure, pending.Event.Exception);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pending_Should_ListTheRowFromItsDueTime_When_TheRelayIsParkedOnATestClock(
        bool failFirst)
    {
        // arrange
        var clock = new FakeTimeProvider(s_now);
        var ledger = Staged(clock);
        var commit = () => ledger.Account(Outbox(MessageDeliveryKind.OutboxCommitted));
        var fail = () => ledger.Account(ParkedRelayFailed(new InvalidOperationException()));
        var (first, second) = failFirst ? (fail, commit) : (commit, fail);
        first();
        second();
        var parked = Kinds(ledger);

        // act
        clock.Advance(TimeSpan.FromHours(1));
        var due = Kinds(ledger);
        ledger.Account(Outbox(MessageDeliveryKind.OutboxRelayed));

        // assert
        Assert.Empty(parked);
        Assert.Equal([PendingWorkKind.Outbox], due);
        Assert.Empty(Pending(ledger));
    }

    [Fact]
    public void Pending_Should_FollowTheRelay_When_ItFailsAfterItSentTheRow()
    {
        // arrange
        var ledger = Committed(TimeProvider.System);
        ledger.Account(Outbox(MessageDeliveryKind.OutboxRelayed));
        var sent = Kinds(ledger);

        // act
        ledger.Account(RelayFailed(new InvalidOperationException()));
        var failed = Kinds(ledger);
        ledger.Account(Outbox(MessageDeliveryKind.OutboxRelayed));

        // assert
        Assert.Empty(sent);
        Assert.Equal([PendingWorkKind.Outbox], failed);
        Assert.Empty(Pending(ledger));
    }

    [Fact]
    public void Unknown_Should_StayEmpty_When_TheRelayFailsAfterItSentTheRow()
    {
        // arrange
        var ledger = Staged(TimeProvider.System);
        ledger.Account(Outbox(MessageDeliveryKind.OutboxOutcomeUnknown));
        ledger.Account(Outbox(MessageDeliveryKind.OutboxRelayed));

        // act
        ledger.Account(RelayFailed(new InvalidOperationException()));

        // assert
        Assert.Empty(Unknown(ledger));
    }

    [Fact]
    public void Unknown_Should_ListTheRow_When_ItsOutcomeIsUnknown()
    {
        // arrange
        var ledger = Committed(TimeProvider.System);
        var unknown = Outbox(MessageDeliveryKind.OutboxOutcomeUnknown);

        // act
        ledger.Account(unknown);

        // assert
        Assert.Equal([unknown], Unknown(ledger));
        Assert.Empty(Pending(ledger));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Unknown_Should_BeEmpty_When_TheRelaySendsTheRow(
        bool relayedFirst,
        bool otherLedger)
    {
        // arrange
        var ledger = Staged(TimeProvider.System);
        var relay = otherLedger ? new WorkLedger(TimeProvider.System) : ledger;
        var lose = () => ledger.Account(Outbox(MessageDeliveryKind.OutboxOutcomeUnknown));
        var send = () => relay.Account(Outbox(MessageDeliveryKind.OutboxRelayed));
        var (first, second) = relayedFirst ? (send, lose) : (lose, send);
        first();

        // act
        second();

        // assert
        Assert.Empty(Unknown(ledger, relay));
        Assert.Empty(Pending(ledger, relay));
    }

    [Theory]
    [InlineData(MessageDeliveryKind.OutboxCommitted, 1)]
    [InlineData(MessageDeliveryKind.OutboxRolledBack, 0)]
    public void Pending_Should_FollowTheNewestOutcome_When_ItComesAfterAnUnknownOne(
        MessageDeliveryKind outcome,
        int pending)
    {
        // arrange
        var ledger = Staged(TimeProvider.System);
        ledger.Account(Outbox(MessageDeliveryKind.OutboxOutcomeUnknown));

        // act
        ledger.Account(Outbox(outcome));

        // assert
        Assert.Empty(Unknown(ledger));
        Assert.Equal(pending, Pending(ledger).Count);
    }

    [Fact]
    public void Unknown_Should_KeepTheRow_When_ItsRelayFails()
    {
        // arrange
        var ledger = Staged(TimeProvider.System);
        ledger.Account(Outbox(MessageDeliveryKind.OutboxOutcomeUnknown));

        // act
        ledger.Account(RelayFailed(new InvalidOperationException()));

        // assert
        Assert.Single(Unknown(ledger));
    }

    [Fact]
    public void Pending_Should_BeEmpty_When_ACommitHasNoStagedMessage()
    {
        // arrange
        var ledger = new WorkLedger(TimeProvider.System);

        // act
        ledger.Account(Outbox(MessageDeliveryKind.OutboxCommitted));

        // assert
        Assert.Empty(Pending(ledger));
    }

    [Fact]
    public void Clear_Should_ForgetAllWork_When_WorkOfEveryKindIsPending()
    {
        // arrange
        var ledger = Delivering(new FakeTimeProvider(s_later));
        ledger.Account(new HarnessEvent
        {
            Stage = HarnessStage.DispatchStarted,
            Work = new object()
        });
        ledger.Account(Send(MessageDeliveryKind.TransportSending, new object()));
        ledger.Account(Scheduled("t1", s_later));
        ledger.Account(Outbox(MessageDeliveryKind.OutboxStaged));
        ledger.Account(Outbox(MessageDeliveryKind.OutboxCommitted));
        ledger.Account(
            Outbox(MessageDeliveryKind.OutboxOutcomeUnknown) with { OutboxRowId = s_otherRow });
        ledger.StartRedelivery(
            new HarnessEvent { Stage = HarnessStage.Delivery, DeliveryId = "d2" });
        var before = Kinds(ledger);

        // act
        ledger.Clear();

        // assert
        Assert.Equal(Enum.GetValues<PendingWorkKind>().Order(), before.Order());
        Assert.Empty(Pending(ledger));
        Assert.Empty(Unknown(ledger));
    }

    [Fact]
    public void Clear_Should_KeepTheConsumedQueues_When_TheBusKeepsRunning()
    {
        // arrange
        var ledger = Consuming(new FakeTimeProvider(s_later), Orders);
        ledger.Account(Copy(MessageDeliveryKind.Acknowledged, Orders));
        ledger.Account(Retrying() with { DeliveryId = "d2" });
        ledger.Account(Cancelled("t1"));

        // act
        ledger.Clear();
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders));
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders, "d2"));
        ledger.Account(Scheduled("t1", s_now));

        // assert
        Assert.Equal(
            [PendingWorkKind.QueuedCopy, PendingWorkKind.QueuedCopy, PendingWorkKind.Scheduled],
            Kinds(ledger));
    }

    [Fact]
    public void Clear_Should_ForgetRelayedRows_When_ARowIdIsStagedAgain()
    {
        // arrange
        var ledger = Committed(TimeProvider.System);
        ledger.Account(Outbox(MessageDeliveryKind.OutboxRelayed));

        // act
        ledger.Clear();
        ledger.Account(Outbox(MessageDeliveryKind.OutboxStaged));
        ledger.Account(Outbox(MessageDeliveryKind.OutboxCommitted));

        // assert
        Assert.Equal([PendingWorkKind.Outbox], Kinds(ledger));
    }

    [Fact]
    public void Clear_Should_ForgetStartedDeliveries_When_TheDeliveryIdIsUsedAgain()
    {
        // arrange
        var ledger = Consuming(new FakeTimeProvider(s_later), Orders);
        ledger.Account(Copy(MessageDeliveryKind.Released, Orders));

        // act
        ledger.Clear();
        ledger.Account(ScheduledCopy(Orders, "d1", "t1"));
        ledger.Account(Cancelled("t1"));

        // assert
        Assert.Empty(Pending(ledger));
    }

    [Fact]
    public void Clear_Should_ForgetStagedMessages_When_TheirCommitArrivesLater()
    {
        // arrange
        var ledger = new WorkLedger(TimeProvider.System);
        ledger.Account(Outbox(MessageDeliveryKind.OutboxStaged));

        // act
        ledger.Clear();
        ledger.Account(Outbox(MessageDeliveryKind.OutboxCommitted));

        // assert
        Assert.Empty(Pending(ledger));
    }

    [Fact]
    public void Pending_Should_BeEmpty_When_ThousandsOfEndsArriveBeforeTheirStarts()
    {
        // arrange
        const int count = 10_000;
        var ledger = Consuming(new FakeTimeProvider(s_later), Orders);
        for (var i = 0; i < count; i++)
        {
            ledger.Account(Copy(MessageDeliveryKind.Acknowledged, Orders, $"d{i}"));
            ledger.Account(Cancelled($"t{i}"));
        }

        // act
        for (var i = 0; i < count; i++)
        {
            ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders, $"d{i}"));
            ledger.Account(Scheduled($"t{i}", s_later));
        }

        // assert
        Assert.Empty(Pending(ledger));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pending_Should_BeEmptyOnlyAfterTheLastEvent_When_AFanOutArrivesInAnyLegalOrder(
        bool twoHosts)
    {
        // arrange
        var dispatch = new object();
        var receiveA = new object();
        var receiveB = new object();
        var steps = new Step[]
        {
            Sent("dispatch", [], new() { Stage = HarnessStage.DispatchStarted, Work = dispatch }),
            Sent("sending", ["dispatch"], Send(MessageDeliveryKind.TransportSending, dispatch)),
            Sent("enqueue-a", ["sending"], Copy(MessageDeliveryKind.Enqueued, Orders, "a")),
            Sent("enqueue-b", ["enqueue-a"], Copy(MessageDeliveryKind.Enqueued, Audit, "b")),
            Sent("sent", ["enqueue-b"], Send(MessageDeliveryKind.TransportSent, dispatch)),
            Sent("dispatched", ["sent"], new()
            {
                Stage = HarnessStage.DispatchEnded,
                Work = dispatch
            }),
            Received("receive-a", ["sending"], new()
            {
                Stage = HarnessStage.ReceiveStarted,
                Work = receiveA
            }),
            Received("received-a", ["receive-a"], new()
            {
                Stage = HarnessStage.ReceiveEnded,
                Work = receiveA
            }),
            Received("ack-a", ["received-a"], Copy(MessageDeliveryKind.Acknowledged, Orders, "a")),
            Received("receive-b", ["sending"], new()
            {
                Stage = HarnessStage.ReceiveStarted,
                Work = receiveB
            }),
            Received("received-b", ["receive-b"], new()
            {
                Stage = HarnessStage.ReceiveEnded,
                Work = receiveB
            }),
            Received("ack-b", ["received-b"], Copy(MessageDeliveryKind.Acknowledged, Audit, "b"))
        };
        var orders = 0;
        var wrong = new List<string>();

        // act
        foreach (var order in LegalOrders(steps, []))
        {
            orders++;
            var sender = twoHosts
                ? new WorkLedger(TimeProvider.System)
                : Consuming(Orders, Audit);
            var receiver = twoHosts ? Consuming(Orders, Audit) : sender;
            for (var i = 0; i < order.Count; i++)
            {
                (order[i].IsReceived ? receiver : sender).Account(order[i].Event);
                var isIdle = Pending(sender, receiver).Count == 0;
                if (isIdle != (i == order.Count - 1))
                {
                    wrong.Add(string.Join(",", order.Take(i + 1).Select(s => s.Name)));
                }
            }
        }

        // assert
        // Two fixed steps, then chains of 4, 3 and 3 steps in every interleaving: 10! / (4! 3! 3!).
        Assert.Equal(4200, orders);
        Assert.Empty(wrong);
    }

    private static IEnumerable<List<Step>> LegalOrders(IReadOnlyList<Step> steps, List<Step> done)
    {
        if (done.Count == steps.Count)
        {
            yield return done;
            yield break;
        }

        foreach (var step in steps)
        {
            if (!done.Contains(step) && step.After.All(a => done.Any(d => d.Name == a)))
            {
                foreach (var order in LegalOrders(steps, [.. done, step]))
                {
                    yield return order;
                }
            }
        }
    }

    private static Step Sent(string name, string[] after, HarnessEvent item)
        => new(name, after, false, item);

    private static Step Received(string name, string[] after, HarnessEvent item)
        => new(name, after, true, item);

    private static WorkLedger Consuming(params string[] queues)
        => Consuming(TimeProvider.System, queues);

    private static WorkLedger Consuming(TimeProvider clock, params string[] queues)
    {
        var ledger = new WorkLedger(clock);
        foreach (var queue in queues)
        {
            ledger.Account(Receiver(MessageDeliveryKind.ReceiverStarted, queue));
        }

        return ledger;
    }

    private static WorkLedger Delivering(TimeProvider clock)
    {
        var ledger = Consuming(clock, Orders);
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders));
        ledger.Account(Receive(HarnessStage.ReceiveStarted, new object()));
        return ledger;
    }

    // The handler of the delivery "d1" sends a request, and the dispatch of it ends.
    private static void Request(
        WorkLedger ledger,
        string requestId,
        Func<bool>? isAwaited = null)
    {
        var work = new object();
        ledger.Account(
            new HarnessEvent
            {
                Stage = HarnessStage.DispatchStarted,
                Work = work,
                MessageId = requestId,
                Requester = (Orders, "d1", isAwaited ?? (static () => true))
            });
        ledger.Account(new HarnessEvent { Stage = HarnessStage.DispatchEnded, Work = work });
    }

    private static IReadOnlyList<PendingWork> Pending(params WorkLedger[] ledgers)
        => WorkLedger.Pending([.. ledgers.Distinct()]);

    private static IReadOnlyList<ParkedWork> Parked(WorkLedger ledger)
        => WorkLedger.Parked([ledger]);

    private static PendingWorkKind[] Kinds(WorkLedger ledger)
        => [.. Pending(ledger).Select(p => p.Kind)];

    private static HarnessEvent Receiver(MessageDeliveryKind kind, string address)
        => new()
        {
            Stage = HarnessStage.Delivery,
            Delivery = kind,
            Broker = Broker,
            Address = address
        };

    private static HarnessEvent Copy(
        MessageDeliveryKind kind,
        string? address,
        string deliveryId = "d1")
        => new()
        {
            Stage = HarnessStage.Delivery,
            Delivery = kind,
            Broker = Broker,
            Address = address,
            DeliveryId = deliveryId
        };

    private static HarnessEvent ScheduledCopy(string address, string deliveryId, string token)
        => Copy(MessageDeliveryKind.Enqueued, address, deliveryId) with
        {
            Token = token,
            DueTime = s_later
        };

    private static HarnessEvent Scheduled(string token, DateTimeOffset? due)
        => new()
        {
            Stage = HarnessStage.Delivery,
            Delivery = MessageDeliveryKind.Scheduled,
            Token = token,
            DueTime = due
        };

    private static HarnessEvent Cancelled(string token)
        => Scheduled(token, null) with { Delivery = MessageDeliveryKind.ScheduleCancelled };

    private static HarnessEvent ScheduledInTransaction(string token, DateTimeOffset due)
        => Scheduled(token, due) with { TransactionId = s_transaction };

    private static HarnessEvent CancelledInTransaction(string token, Guid transactionId)
        => Cancelled(token) with { TransactionId = transactionId };

    // What became of a token, as the bus reports it: without a message.
    private static HarnessEvent Outcome(MessageDeliveryKind kind, string token)
        => new()
        {
            Stage = HarnessStage.Delivery,
            Delivery = kind,
            Token = token,
            TransactionId = s_transaction
        };

    private static HarnessEvent ScheduleRelayFailed(string token, Exception exception)
        => Outcome(MessageDeliveryKind.ScheduleRelayFailed, token) with
        {
            TransactionId = null,
            Exception = exception
        };

    private static HarnessEvent Send(MessageDeliveryKind kind, object context)
        => new() { Stage = HarnessStage.Delivery, Delivery = kind, Work = context };

    private static HarnessEvent Receive(HarnessStage stage, object work)
        => new() { Stage = stage, Work = work, Source = Orders, DeliveryId = "d1" };

    // The runtime reports no broker on a retry, so the copy is found by address and delivery id.
    private static HarnessEvent Retrying()
        => new()
        {
            Stage = HarnessStage.Delivery,
            Delivery = MessageDeliveryKind.Retrying,
            Source = Orders,
            DeliveryId = "d1",
            Parked = ParkedDeliveryKind.Retry,
            DueTime = s_later
        };

    private static HarnessEvent BatchWaiting()
        => Retrying() with
        {
            Delivery = MessageDeliveryKind.BatchWaiting,
            Parked = ParkedDeliveryKind.Batch
        };

    private static HarnessEvent CircuitOpen()
        => Retrying() with
        {
            Delivery = MessageDeliveryKind.CircuitOpen,
            Parked = ParkedDeliveryKind.CircuitBreaker
        };

    private static HarnessEvent Outbox(MessageDeliveryKind kind)
        => new()
        {
            Stage = HarnessStage.Delivery,
            Delivery = kind,
            MessageId = "m1",
            OutboxRowId = s_row
        };

    private static HarnessEvent RelayFailed(Exception exception)
        => Outbox(MessageDeliveryKind.OutboxRelayFailed) with { Exception = exception };

    private static HarnessEvent ParkedRelayFailed(Exception exception)
        => RelayFailed(exception) with
        {
            Parked = ParkedDeliveryKind.OutboxRelay,
            DueTime = s_later
        };

    private static WorkLedger Staged(TimeProvider clock)
    {
        var ledger = new WorkLedger(clock);
        ledger.Account(Outbox(MessageDeliveryKind.OutboxStaged));
        return ledger;
    }

    private static WorkLedger Committed(TimeProvider clock)
    {
        var ledger = Staged(clock);
        ledger.Account(Outbox(MessageDeliveryKind.OutboxCommitted));
        return ledger;
    }

    private static IReadOnlyList<HarnessEvent> Unknown(params WorkLedger[] ledgers)
        => WorkLedger.Unknown([.. ledgers.Distinct()]);

    private sealed record Step(string Name, string[] After, bool IsReceived, HarnessEvent Event);
}
