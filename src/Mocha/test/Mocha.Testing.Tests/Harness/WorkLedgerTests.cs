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
    [InlineData(MessageDeliveryKind.ScheduleReleased, false, false)]
    [InlineData(MessageDeliveryKind.ScheduleReleased, true, false)]
    [InlineData(MessageDeliveryKind.ScheduleReleased, false, true)]
    [InlineData(MessageDeliveryKind.ScheduleReleased, true, true)]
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
    [InlineData(MessageDeliveryKind.OutboxRolledBack)]
    [InlineData(MessageDeliveryKind.OutboxOutcomeUnknown)]
    [InlineData(MessageDeliveryKind.TransportSent)]
    [InlineData(MessageDeliveryKind.Scheduled)]
    [InlineData(MessageDeliveryKind.Expired)]
    public void Pending_Should_BeEmpty_When_TheOutboxMessageEnds(MessageDeliveryKind ending)
    {
        // arrange
        var afterCommit = new WorkLedger(TimeProvider.System);
        var beforeCommit = new WorkLedger(TimeProvider.System);
        afterCommit.Account(Outbox(MessageDeliveryKind.OutboxStaged));
        afterCommit.Account(Outbox(MessageDeliveryKind.OutboxCommitted));
        beforeCommit.Account(Outbox(MessageDeliveryKind.OutboxStaged));

        // act
        afterCommit.Account(Outbox(ending));
        beforeCommit.Account(Outbox(ending));
        beforeCommit.Account(Outbox(MessageDeliveryKind.OutboxCommitted));

        // assert
        Assert.Empty(Pending(afterCommit));
        Assert.Empty(Pending(beforeCommit));
    }

    [Fact]
    public void Pending_Should_KeepTheOutboxMessage_When_TheRelayFails()
    {
        // arrange
        var ledger = new WorkLedger(TimeProvider.System);
        var context = new object();
        ledger.Account(Outbox(MessageDeliveryKind.OutboxStaged));
        ledger.Account(Outbox(MessageDeliveryKind.OutboxCommitted));
        ledger.Account(Send(MessageDeliveryKind.TransportSending, context));

        // act
        ledger.Account(
            Send(MessageDeliveryKind.TransportFailed, context) with { MessageId = "m1" });

        // assert
        Assert.Equal([PendingWorkKind.Outbox], Kinds(ledger));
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
    public void Pending_Should_ListTheMessage_When_ItIsStagedAgainAfterARollback()
    {
        // arrange
        var ledger = new WorkLedger(TimeProvider.System);
        ledger.Account(Outbox(MessageDeliveryKind.OutboxStaged));
        ledger.Account(Outbox(MessageDeliveryKind.OutboxRolledBack));

        // act
        ledger.Account(Outbox(MessageDeliveryKind.OutboxStaged));
        ledger.Account(Outbox(MessageDeliveryKind.OutboxCommitted));

        // assert
        Assert.Equal([PendingWorkKind.Outbox], Kinds(ledger));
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
        var before = Kinds(ledger);

        // act
        ledger.Clear();

        // assert
        Assert.Equal(Enum.GetValues<PendingWorkKind>().Order(), before.Order());
        Assert.Empty(Pending(ledger));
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

    private static IReadOnlyList<PendingWork> Pending(params WorkLedger[] ledgers)
        => WorkLedger.Pending([.. ledgers.Distinct()]);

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

    private static HarnessEvent Outbox(MessageDeliveryKind kind)
        => new() { Stage = HarnessStage.Delivery, Delivery = kind, MessageId = "m1" };

    private sealed record Step(string Name, string[] After, bool IsReceived, HarnessEvent Event);
}
