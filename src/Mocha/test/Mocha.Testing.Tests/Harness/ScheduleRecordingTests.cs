using Microsoft.Extensions.Time.Testing;
using Mocha.Middlewares;

namespace Mocha.Testing.Tests.Harness;

public sealed class ScheduleRecordingTests
{
    private const string Token = "postgres-scheduler:t1";

    private static readonly Guid s_transaction = new("0199a000-0000-7000-8000-0000000000a1");
    private static readonly Guid s_otherTransaction = new("0199a000-0000-7000-8000-0000000000a2");
    private static readonly DateTimeOffset s_due = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken CT => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(MessageDeliveryKind.ScheduleCommitted)]
    [InlineData(MessageDeliveryKind.ScheduleRelayed)]
    [InlineData(
        MessageDeliveryKind.ScheduleRelayed,
        MessageDeliveryKind.ScheduleCommitted)]
    [InlineData(
        MessageDeliveryKind.ScheduleCommitted,
        MessageDeliveryKind.ScheduleRelayed)]
    [InlineData(
        MessageDeliveryKind.ScheduleOutcomeUnknown,
        MessageDeliveryKind.ScheduleRelayed)]
    [InlineData(
        MessageDeliveryKind.ScheduleRelayed,
        MessageDeliveryKind.ScheduleOutcomeUnknown)]
    public void Outgoing_Should_HoldOneEntry_When_TheSchedulingTookEffect(
        params MessageDeliveryKind[] events)
    {
        // arrange
        // Before the due time, so that the message is parked and not pending.
        var recorder = new HarnessRecorder(new FakeTimeProvider(s_due.AddHours(-1)));
        Schedule(recorder, new OrderPlaced("o1"), s_transaction);

        // act
        foreach (var kind in events)
        {
            recorder.Record(Outcome(kind));
        }

        // assert
        var entry = Assert.Single(recorder.Outgoing(OutgoingKind.Scheduled, "harness.Scheduled"));
        Assert.Equal(new OrderPlaced("o1"), entry.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(MessageDeliveryKind.ScheduleRolledBack)]
    public void Outgoing_Should_BeEmpty_When_TheSchedulingIsNotCommitted(
        MessageDeliveryKind? outcome)
    {
        // arrange
        var recorder = new HarnessRecorder(new FakeTimeProvider(s_due.AddHours(-1)));
        Schedule(recorder, new OrderPlaced("o1"), s_transaction);

        // act
        if (outcome is { } kind)
        {
            recorder.Record(Outcome(kind));
        }

        // assert
        Assert.Empty(recorder.Outgoing(OutgoingKind.Scheduled, "harness.Scheduled"));
    }

    // An application-owned transaction can report its outcome after a later one did.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Outgoing_Should_HoldOneEntry_When_ALaterCancellationIsRolledBack(
        bool rolledBackFirst)
    {
        // arrange
        var recorder = new HarnessRecorder(new FakeTimeProvider(s_due.AddHours(-1)));
        Schedule(recorder, new OrderPlaced("o1"), s_transaction);
        var commit = () => recorder.Record(Outcome(MessageDeliveryKind.ScheduleCommitted));
        var rollBack = () =>
        {
            recorder.Record(
                Outcome(MessageDeliveryKind.ScheduleCancelled) with
                {
                    TransactionId = s_otherTransaction
                });
            recorder.Record(
                Outcome(MessageDeliveryKind.ScheduleRolledBack) with
                {
                    TransactionId = s_otherTransaction
                });
        };
        var (first, second) = rolledBackFirst ? (rollBack, commit) : (commit, rollBack);
        first();

        // act
        second();

        // assert
        var entry = Assert.Single(recorder.Outgoing(OutgoingKind.Scheduled, "harness.Scheduled"));
        Assert.Equal(new OrderPlaced("o1"), entry.Message);
    }

    // A cancellation that took effect proves that the message was stored.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Outgoing_Should_HoldOneEntry_When_TheUnknownSchedulingIsCancelled(
        bool isCancelledInTransaction,
        bool cancelledFirst)
    {
        // arrange
        var recorder = new HarnessRecorder(new FakeTimeProvider(s_due.AddHours(-1)));
        Schedule(recorder, new OrderPlaced("o1"), s_transaction);
        var lose = () => recorder.Record(Outcome(MessageDeliveryKind.ScheduleOutcomeUnknown));
        var cancel = () =>
        {
            recorder.Record(
                Outcome(MessageDeliveryKind.ScheduleCancelled) with
                {
                    TransactionId = isCancelledInTransaction ? s_otherTransaction : null
                });
            if (isCancelledInTransaction)
            {
                recorder.Record(
                    Outcome(MessageDeliveryKind.ScheduleCommitted) with
                    {
                        TransactionId = s_otherTransaction
                    });
            }
        };
        var (first, second) = cancelledFirst ? (cancel, lose) : (lose, cancel);
        first();

        // act
        second();

        // assert
        var entry = Assert.Single(recorder.Outgoing(OutgoingKind.Scheduled, "harness.Scheduled"));
        Assert.Equal(new OrderPlaced("o1"), entry.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Verify_Should_SayScheduled_When_TheCancellationIsUnknownToo(
        bool cancellationFirst)
    {
        // arrange
        var recorder = new HarnessRecorder(new FakeTimeProvider(s_due));
        Schedule(recorder, new OrderPlaced("o1"), s_transaction);
        recorder.Record(
            Outcome(MessageDeliveryKind.ScheduleCancelled) with
            {
                TransactionId = s_otherTransaction
            });
        var loseScheduling = () => recorder.Record(
            Outcome(MessageDeliveryKind.ScheduleOutcomeUnknown) with
            {
                Exception = new InvalidOperationException("Timed out")
            });
        var loseCancellation = () => recorder.Record(
            Outcome(MessageDeliveryKind.ScheduleOutcomeUnknown) with
            {
                TransactionId = s_otherTransaction,
                Exception = new InvalidOperationException("The connection was lost.")
            });
        var (first, second) = cancellationFirst
            ? (loseCancellation, loseScheduling)
            : (loseScheduling, loseCancellation);
        first();
        second();

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(
            () => recorder.Verify(unreadFailuresAllowed: false));

        // assert
        Assert.Equal(
            "harness.Verify cannot tell whether the host is idle.\n"
            + "The transaction that scheduled OrderPlaced ended without a known outcome "
            + "(Timed out).",
            error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Outgoing_Should_BeEmpty_When_TheCancellationInATransactionIsNotCommitted(
        bool isRolledBack)
    {
        // arrange
        var recorder = new HarnessRecorder(new FakeTimeProvider(s_due.AddHours(-1)));
        Schedule(recorder, new OrderPlaced("o1"), s_transaction);

        // act
        recorder.Record(
            Outcome(MessageDeliveryKind.ScheduleCancelled) with
            {
                TransactionId = s_otherTransaction
            });
        if (isRolledBack)
        {
            recorder.Record(
                Outcome(MessageDeliveryKind.ScheduleRolledBack) with
                {
                    TransactionId = s_otherTransaction
                });
        }

        // assert
        Assert.Empty(recorder.Outgoing(OutgoingKind.Scheduled, "harness.Scheduled"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Verify_Should_SayScheduled_When_TheCancellationIsRolledBack(bool cancelledFirst)
    {
        // arrange
        var recorder = new HarnessRecorder(new FakeTimeProvider(s_due));
        Schedule(recorder, new OrderPlaced("o1"), s_transaction);
        var lose = () => recorder.Record(
            Outcome(MessageDeliveryKind.ScheduleOutcomeUnknown) with
            {
                Exception = new InvalidOperationException("Timed out")
            });
        var cancel = () =>
        {
            recorder.Record(
                Outcome(MessageDeliveryKind.ScheduleCancelled) with
                {
                    TransactionId = s_otherTransaction
                });
            recorder.Record(
                Outcome(MessageDeliveryKind.ScheduleRolledBack) with
                {
                    TransactionId = s_otherTransaction
                });
        };
        var (first, second) = cancelledFirst ? (cancel, lose) : (lose, cancel);
        first();
        second();

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(
            () => recorder.Verify(unreadFailuresAllowed: false));

        // assert
        Assert.Equal(
            "harness.Verify cannot tell whether the host is idle.\n"
            + "The transaction that scheduled OrderPlaced ended without a known outcome "
            + "(Timed out).",
            error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Verify_Should_SayCancelled_When_TheSchedulingTurnsOutCommitted(
        bool cancellationFirst)
    {
        // arrange
        var recorder = new HarnessRecorder(new FakeTimeProvider(s_due));
        Schedule(recorder, new OrderPlaced("o1"), s_transaction);
        recorder.Record(
            Outcome(MessageDeliveryKind.ScheduleCancelled) with
            {
                TransactionId = s_otherTransaction
            });
        var loseScheduling = () => recorder.Record(
            Outcome(MessageDeliveryKind.ScheduleOutcomeUnknown) with
            {
                Exception = new InvalidOperationException("Timed out")
            });
        var loseCancellation = () => recorder.Record(
            Outcome(MessageDeliveryKind.ScheduleOutcomeUnknown) with
            {
                TransactionId = s_otherTransaction,
                Exception = new InvalidOperationException("The connection was lost.")
            });
        var (first, second) = cancellationFirst
            ? (loseCancellation, loseScheduling)
            : (loseScheduling, loseCancellation);
        first();
        second();
        recorder.Record(Outcome(MessageDeliveryKind.ScheduleCommitted));

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(
            () => recorder.Verify(unreadFailuresAllowed: false));

        // assert
        Assert.Equal(
            "harness.Verify cannot tell whether the host is idle.\n"
            + "The transaction that cancelled OrderPlaced ended without a known outcome "
            + "(The connection was lost).",
            error.Message);
    }

    // One outcome covers both, and it is that of the scheduling.
    [Fact]
    public void Verify_Should_SayScheduled_When_TheUnknownTransactionAlsoCancelled()
    {
        // arrange
        var recorder = new HarnessRecorder(new FakeTimeProvider(s_due));
        Schedule(recorder, new OrderPlaced("o1"), s_transaction);
        recorder.Record(Outcome(MessageDeliveryKind.ScheduleCancelled));
        recorder.Record(
            Outcome(MessageDeliveryKind.ScheduleOutcomeUnknown) with
            {
                Exception = new InvalidOperationException("Timed out")
            });

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(
            () => recorder.Verify(unreadFailuresAllowed: false));

        // assert
        Assert.Equal(
            "harness.Verify cannot tell whether the host is idle.\n"
            + "The transaction that scheduled OrderPlaced ended without a known outcome "
            + "(Timed out).",
            error.Message);
    }

    [Fact]
    public void Outgoing_Should_KeepTheOrderOfTheBusCalls_When_ALaterSchedulingCountsFirst()
    {
        // arrange
        var recorder = new HarnessRecorder(new FakeTimeProvider());
        Schedule(recorder, new OrderPlaced("o1"), s_transaction);
        Schedule(recorder, new OrderPlaced("o2"), transaction: null, token: "t2");

        // act
        recorder.Record(Outcome(MessageDeliveryKind.ScheduleCommitted));

        // assert
        Assert.Equal(
            [new OrderPlaced("o1"), new OrderPlaced("o2")],
            recorder
                .Outgoing(OutgoingKind.Scheduled, "harness.Scheduled")
                .Select(m => m.Message));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WaitUntilIdleAsync_Should_FailTheRunningWait_When_AnOutcomeIsUnknown(
        bool isCancellation)
    {
        // arrange
        var recorder = new HarnessRecorder(new FakeTimeProvider(s_due));
        Schedule(recorder, new OrderPlaced("o1"), isCancellation ? null : s_transaction);
        if (isCancellation)
        {
            recorder.Record(Outcome(MessageDeliveryKind.ScheduleCancelled));
        }

        recorder.Record(
            new HarnessEvent { Stage = HarnessStage.DispatchStarted, Work = new object() });
        var wait = recorder.WaitUntilIdleAsync(CT);
        var cause = new InvalidOperationException("The connection was lost.");

        // act
        recorder.Record(
            Outcome(MessageDeliveryKind.ScheduleOutcomeUnknown) with { Exception = cause });

        // assert
        var error = await Assert.ThrowsAsync<MessageBusTestHarnessException>(() => wait);
        var verb = isCancellation ? "cancelled" : "scheduled";
        Assert.Equal(
            "harness.WaitUntilIdleAsync cannot tell whether the host is idle.\n"
            + $"The transaction that {verb} OrderPlaced ended without a known outcome "
            + "(The connection was lost).",
            error.Message);
        Assert.Same(cause, error.InnerException);
    }

    [Fact]
    public void Verify_Should_Fail_When_AnOutcomeIsUnknown()
    {
        // arrange
        var recorder = new HarnessRecorder(new FakeTimeProvider(s_due));
        Schedule(recorder, new OrderPlaced("o1"), s_transaction);
        recorder.Record(
            Outcome(MessageDeliveryKind.ScheduleOutcomeUnknown) with
            {
                Exception = new InvalidOperationException("Timed out")
            });

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(
            () => recorder.Verify(unreadFailuresAllowed: false));

        // assert
        Assert.Equal(
            "harness.Verify cannot tell whether the host is idle.\n"
            + "The transaction that scheduled OrderPlaced ended without a known outcome "
            + "(Timed out).",
            error.Message);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_NameTheFailure_When_TheScheduledMessageIsNotSent()
    {
        // arrange
        var recorder = new HarnessRecorder(new FakeTimeProvider(s_due));
        Schedule(recorder, new OrderPlaced("o1"), transaction: null);
        recorder.Record(Outcome(MessageDeliveryKind.ScheduleReleased));
        recorder.Record(
            Outcome(MessageDeliveryKind.ScheduleRelayFailed) with
            {
                Exception = new InvalidOperationException("The broker is unreachable.")
            });

        // act
        var error = await Assert.ThrowsAsync<OperationCanceledException>(
            () => recorder.WaitUntilIdleAsync(new CancellationToken(canceled: true)));

        // assert
        Assert.Equal(
            "The wait was cancelled while the host was still busy.\n\n"
            + "  OrderPlaced  scheduled outside a handler\n"
            + "  └─ due since 2027-01-01T00:00:00.0000000Z, not delivered; the send failed: "
            + "The broker is unreachable.",
            error.Message);
    }

    // Records what the bus reports for a scheduled publish that the scheduler stores.
    private static void Schedule(
        HarnessRecorder recorder,
        object message,
        Guid? transaction,
        string token = Token)
    {
        var call = new object();
        var messageId = token;
        var origin = new MessageOrigin(message, MessageKind.Publish, true, false);
        var started = new HarnessEvent
        {
            Stage = HarnessStage.DispatchStarted,
            Work = new object(),
            Call = call,
            MessageId = messageId,
            Origin = origin
        };

        recorder.Record(started);
        recorder.Record(
            new HarnessEvent
            {
                Stage = HarnessStage.Delivery,
                Delivery = MessageDeliveryKind.Scheduled,
                Call = call,
                MessageId = messageId,
                Envelope = new MessageEnvelope { MessageId = messageId, ScheduledTime = s_due },
                Origin = origin,
                Token = token,
                DueTime = s_due,
                TransactionId = transaction
            });
        recorder.Record(started with { Stage = HarnessStage.DispatchEnded });
    }

    private static HarnessEvent Outcome(MessageDeliveryKind kind)
        => new()
        {
            Stage = HarnessStage.Delivery,
            Delivery = kind,
            Token = Token,
            TransactionId = s_transaction
        };
}
