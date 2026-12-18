namespace Mocha.Testing.Tests;

public sealed class ScheduledCopyTests
{
    private const string Orders = "postgres://localhost:5432/q/orders";
    private const string Audit = "postgres://localhost:5432/q/audit";

    private static readonly DateTimeOffset s_now = new(2026, 12, 18, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset s_later = s_now.AddHours(1);
    private static readonly DateTimeOffset s_afterwards = s_now.AddHours(2);

    [Fact]
    public void IsIdle_Should_ParkTheCopyUntilItIsDue_When_TransportHoldsScheduledCopyInItsQueue()
    {
        // arrange
        var ledger = Consuming(Orders);
        var scheduled = Scheduled("t1", s_later);

        // act
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders, "t1", s_later));
        ledger.Account(scheduled);

        // assert
        Assert.True(ledger.IsIdle(s_now, true, []));
        Assert.False(ledger.IsIdle(s_afterwards, true, []));
        Assert.Equal([scheduled], ledger.Parked());
        Assert.True(ledger.HasParkedWork);
        Assert.Equal(
            [$"queued on {Orders}, not yet acknowledged"],
            ledger.Pending(s_afterwards, true, []).Select(p => p.State));
    }

    [Fact]
    public void IsIdle_Should_BeIdle_When_DueCopySettles()
    {
        // arrange
        var ledger = Consuming(Orders);
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders, "t1", s_later));
        ledger.Account(Scheduled("t1", s_later));

        // act
        ledger.Account(Copy(MessageDeliveryKind.Acknowledged, Orders, null, s_later));

        // assert
        Assert.True(ledger.IsIdle(s_afterwards, true, []));
        Assert.Empty(ledger.Parked());
        Assert.False(ledger.HasParkedWork);
    }

    [Fact]
    public void IsIdle_Should_BeIdle_When_CopySettlesBeforeScheduledIsObserved()
    {
        // arrange
        var ledger = Consuming(Orders);
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders, "t1", s_now));
        ledger.Account(Copy(MessageDeliveryKind.Acknowledged, Orders, null, s_now));

        // act
        ledger.Account(Scheduled("t1", s_now));

        // assert
        Assert.True(ledger.IsIdle(s_afterwards, true, []));
        Assert.Empty(ledger.Parked());
        Assert.False(ledger.HasParkedWork);
    }

    [Fact]
    public void IsIdle_Should_WaitForTheCopy_When_ScheduledIsObservedBeforeEnqueued()
    {
        // arrange
        var ledger = Consuming(Orders);
        var scheduled = Scheduled("t1", s_later);
        ledger.Account(scheduled);

        // act
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders, "t1", s_later));
        var parked = ledger.Parked();
        var due = ledger.Pending(s_afterwards, true, []).Select(p => p.State).ToArray();
        ledger.Account(Copy(MessageDeliveryKind.Acknowledged, Orders, null, s_later));

        // assert
        Assert.Equal([scheduled], parked);
        Assert.Equal([$"queued on {Orders}, not yet acknowledged"], due);
        Assert.True(ledger.IsIdle(s_afterwards, true, []));
        Assert.Empty(ledger.Parked());
    }

    [Fact]
    public void IsIdle_Should_DropEveryCopy_When_ScheduleIsCancelled()
    {
        // arrange
        var ledger = Consuming(Orders, Audit);
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders, "t1", s_later));
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Audit, "t1", s_later));
        ledger.Account(Scheduled("t1", s_later));
        var busyBefore = !ledger.IsIdle(s_afterwards, true, []);

        // act
        ledger.Account(Token(MessageDeliveryKind.ScheduleCancelled, "t1"));

        // assert
        Assert.True(busyBefore);
        Assert.True(ledger.IsIdle(s_afterwards, true, []));
        Assert.Empty(ledger.Parked());
        Assert.False(ledger.HasParkedWork);
    }

    [Fact]
    public void IsIdle_Should_KeepTheRedeliveryParked_When_FirstCopyIsAcknowledged()
    {
        // arrange
        var ledger = Consuming(Orders);
        var scheduled = Scheduled("t1", s_later);
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders, null, null));
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders, "t1", s_later));
        ledger.Account(scheduled);
        var busyBefore = !ledger.IsIdle(s_now, true, []);

        // act
        ledger.Account(Copy(MessageDeliveryKind.Acknowledged, Orders, null, null));
        var idleNow = ledger.IsIdle(s_now, true, []);
        var parked = ledger.Parked();
        var busyWhenDue = !ledger.IsIdle(s_afterwards, true, []);
        ledger.Account(Copy(MessageDeliveryKind.Acknowledged, Orders, null, s_later));

        // assert
        Assert.True(busyBefore);
        Assert.True(idleNow);
        Assert.Equal([scheduled], parked);
        Assert.True(busyWhenDue);
        Assert.True(ledger.IsIdle(s_afterwards, true, []));
    }

    [Fact]
    public void IsIdle_Should_KeepTheFirstCopyOpen_When_ClosingCarriesTheScheduledTime()
    {
        // arrange
        var ledger = Consuming(Orders);
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders, null, null));
        ledger.Account(Copy(MessageDeliveryKind.Enqueued, Orders, "t1", s_later));
        ledger.Account(Scheduled("t1", s_later));

        // act
        ledger.Account(Copy(MessageDeliveryKind.Acknowledged, Orders, null, s_later));

        // assert
        Assert.False(ledger.IsIdle(s_now, true, []));
        Assert.Empty(ledger.Parked());
        Assert.False(ledger.HasParkedWork);
    }

    [Fact]
    public void Account_Should_NoteUnrouted_When_ScheduledMessageReachedNoQueue()
    {
        // arrange
        var ledger = Consuming(Orders);

        // act
        var note = ledger.Account(Scheduled(string.Empty, s_now));

        // assert
        Assert.Equal(LedgerNote.Unrouted, note);
        Assert.True(ledger.IsIdle(s_afterwards, true, []));
        Assert.Empty(ledger.Parked());
        Assert.False(ledger.HasParkedWork);
    }

    [Fact]
    public void IsIdle_Should_NotParkTheToken_When_ReleaseIsObservedBeforeScheduled()
    {
        // arrange
        var ledger = Consuming(Orders);
        ledger.Account(Token(MessageDeliveryKind.ScheduleReleased, "t1"));
        var releasing = !ledger.IsIdle(s_now, true, []);
        ledger.Account(Token(MessageDeliveryKind.TransportSent, null));

        // act
        ledger.Account(Scheduled("t1", s_now));

        // assert
        Assert.True(releasing);
        Assert.True(ledger.IsIdle(s_afterwards, true, []));
        Assert.Empty(ledger.Parked());
        Assert.False(ledger.HasParkedWork);
    }

    [Fact]
    public void IsIdle_Should_WaitForTheRelease_When_SchedulerHoldsADueMessage()
    {
        // arrange
        var ledger = Consuming(Orders);
        var scheduled = Scheduled("t1", s_later);

        // act
        ledger.Account(scheduled);
        var parked = ledger.IsIdle(s_now, true, []);
        var due = ledger.Pending(s_afterwards, true, []).Select(p => p.State).ToArray();
        ledger.Account(Token(MessageDeliveryKind.ScheduleReleased, "t1"));
        ledger.Account(Token(MessageDeliveryKind.TransportSent, null));

        // assert
        Assert.True(parked);
        Assert.Equal([$"scheduled for {s_later:O}, due but not released"], due);
        Assert.True(ledger.IsIdle(s_afterwards, true, []));
        Assert.Empty(ledger.Parked());
    }

    private static RunLedger Consuming(params string[] queues)
    {
        var consumed = new ConsumedQueues();
        foreach (var queue in queues)
        {
            consumed.Account(Copy(MessageDeliveryKind.ReceiverStarted, queue, null, null) with
            {
                MessageId = null
            });
        }

        return new RunLedger(consumed);
    }

    private static TrackedMessage Scheduled(string token, DateTimeOffset time)
        => Token(MessageDeliveryKind.Scheduled, token) with { ScheduledTime = time };

    private static TrackedMessage Token(MessageDeliveryKind kind, string? token)
        => Copy(kind, null, token, null);

    private static TrackedMessage Copy(
        MessageDeliveryKind kind,
        string? address,
        string? token,
        DateTimeOffset? time)
        => new()
        {
            Host = "h",
            Bus = "b",
            Stage = MessageStage.Delivery,
            Delivery = kind,
            MessageId = "m1",
            QueueAddress = address,
            Token = token,
            ScheduledTime = time,
            ReportsDeliveries = true
        };
}
