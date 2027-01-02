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
    [Fact]
    public void Outgoing_Should_HoldOneEntry_When_ALaterCancellationRollsBackBeforeTheCommit()
    {
        // arrange
        var recorder = new HarnessRecorder(new FakeTimeProvider(s_due.AddHours(-1)));
        Schedule(recorder, new OrderPlaced("o1"), s_transaction);
        recorder.Record(
            Outcome(MessageDeliveryKind.ScheduleCancelled) with
            {
                TransactionId = s_otherTransaction
            });

        // act
        recorder.Record(
            Outcome(MessageDeliveryKind.ScheduleRolledBack) with
            {
                TransactionId = s_otherTransaction
            });
        recorder.Record(Outcome(MessageDeliveryKind.ScheduleCommitted));

        // assert
        var entry = Assert.Single(recorder.Outgoing(OutgoingKind.Scheduled, "harness.Scheduled"));
        Assert.Equal(new OrderPlaced("o1"), entry.Message);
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
        Assert.Equal(
            "harness.WaitUntilIdleAsync cannot tell whether the host is idle.\n"
            + "The transaction that scheduled OrderPlaced ended without a known outcome "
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
