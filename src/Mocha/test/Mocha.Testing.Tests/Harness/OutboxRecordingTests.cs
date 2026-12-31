using Mocha.Middlewares;

namespace Mocha.Testing.Tests.Harness;

public sealed class OutboxRecordingTests
{
    private const string StillOpen =
        "the transaction was still open when its DbContext was disposed";

    private static readonly Guid s_row = new("0199a000-0000-7000-8000-000000000001");
    private static readonly Guid s_otherRow = new("0199a000-0000-7000-8000-000000000002");
    private static readonly DateTimeOffset s_due = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken CT => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(
        MessageDeliveryKind.OutboxCommitted,
        MessageDeliveryKind.OutboxRelayed,
        MessageDeliveryKind.OutboxRelayed)]
    [InlineData(
        MessageDeliveryKind.OutboxRelayed,
        MessageDeliveryKind.OutboxCommitted,
        MessageDeliveryKind.OutboxRelayed)]
    [InlineData(
        MessageDeliveryKind.OutboxOutcomeUnknown,
        MessageDeliveryKind.OutboxRelayed,
        MessageDeliveryKind.OutboxRelayed)]
    [InlineData(
        MessageDeliveryKind.OutboxRelayed,
        MessageDeliveryKind.OutboxOutcomeUnknown,
        MessageDeliveryKind.OutboxRelayed)]
    [InlineData(
        MessageDeliveryKind.OutboxOutcomeUnknown,
        MessageDeliveryKind.OutboxCommitted,
        MessageDeliveryKind.OutboxRelayed)]
    [InlineData(
        MessageDeliveryKind.OutboxCommitted,
        MessageDeliveryKind.OutboxRelayed,
        MessageDeliveryKind.OutboxRelayFailed,
        MessageDeliveryKind.OutboxRelayed)]
    public void Outgoing_Should_HoldOneEntry_When_TheRowIsSent(params MessageDeliveryKind[] events)
    {
        // arrange
        var recorder = new HarnessRecorder();
        recorder.Record(Staged("m1", new OrderPlaced("o1"), s_row));

        // act
        foreach (var kind in events)
        {
            recorder.Record(Row(kind, "m1", s_row));
        }

        // assert
        var entry = Assert.Single(recorder.Outgoing(OutgoingKind.Published, "harness.Published"));
        Assert.Equal((new OrderPlaced("o1"), true), (entry.Message, entry.ViaOutbox));
    }

    [Theory]
    [InlineData(MessageDeliveryKind.Scheduled, MessageDeliveryKind.OutboxRelayed)]
    [InlineData(MessageDeliveryKind.OutboxRelayed, null)]
    public void Outgoing_Should_HoldOnlyAScheduledEntry_When_TheRowHasAScheduledTime(
        MessageDeliveryKind relay,
        MessageDeliveryKind? after)
    {
        // arrange
        var recorder = new HarnessRecorder();
        recorder.Record(Staged("m1", new OrderPlaced("o1"), s_row, isScheduled: true));
        recorder.Record(Row(MessageDeliveryKind.OutboxCommitted, "m1", s_row));

        // act
        recorder.Record(Row(relay, "m1", s_row));
        if (after is { } last)
        {
            recorder.Record(Row(last, "m1", s_row));
        }

        // assert
        var published = recorder.Outgoing(OutgoingKind.Published, "harness.Published");
        var scheduled = recorder.Outgoing(OutgoingKind.Scheduled, "harness.Scheduled");
        Assert.Empty(published);
        Assert.Equal(new OrderPlaced("o1"), Assert.Single(scheduled).Message);
    }

    [Fact]
    public void Render_Should_LeaveOutTheScheduledMessage_When_TheRelayHasNotHandledItsRow()
    {
        // arrange
        var recorder = new HarnessRecorder();
        recorder.Record(Staged("m1", new OrderPlaced("o1"), s_row, isScheduled: true));
        recorder.Record(Row(MessageDeliveryKind.OutboxCommitted, "m1", s_row));

        // act
        var text = recorder.Render();

        // assert
        Assert.Equal("Nothing was recorded.", text);
    }

    [Fact]
    public void Outgoing_Should_KeepTheOrderOfTheBusCalls_When_ALaterRowCommitsFirst()
    {
        // arrange
        var recorder = new HarnessRecorder();
        recorder.Record(Staged("m1", new OrderPlaced("o1"), s_row));
        recorder.Record(Staged("m2", new OrderPlaced("o2"), s_otherRow));

        // act
        recorder.Record(Row(MessageDeliveryKind.OutboxRelayed, "m2", s_otherRow));
        recorder.Record(Row(MessageDeliveryKind.OutboxRelayed, "m1", s_row));

        // assert
        Assert.Equal(
            [new OrderPlaced("o1"), new OrderPlaced("o2")],
            recorder
                .Outgoing(OutgoingKind.Published, "harness.Published")
                .Select(m => m.Message));
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_FailTheRunningWait_When_AnOutcomeBecomesUnknown()
    {
        // arrange
        var recorder = new HarnessRecorder();
        recorder.Record(Staged("m1", new OrderPlaced("o1"), s_row));
        recorder.Record(Staged("m2", new OrderPlaced("o2"), s_otherRow));
        recorder.Record(Row(MessageDeliveryKind.OutboxCommitted, "m2", s_otherRow));
        var wait = recorder.WaitUntilIdleAsync(CT);
        var cause = new InvalidOperationException("The connection was lost.\nDETAIL: reset.");

        // act
        recorder.Record(
            Row(MessageDeliveryKind.OutboxOutcomeUnknown, "m1", s_row) with { Exception = cause });

        // assert
        var error = await Assert.ThrowsAsync<MessageBusTestHarnessException>(() => wait);
        Assert.Equal(
            "harness.WaitUntilIdleAsync cannot tell whether the host is idle.\n"
            + "The transaction that published OrderPlaced ended without a known outcome "
            + "(The connection was lost. DETAIL: reset).",
            error.Message);
        Assert.Same(cause, error.InnerException);
    }

    [Fact]
    public void Verify_Should_NameEveryRow_When_SeveralOutcomesAreUnknown()
    {
        // arrange
        var recorder = new HarnessRecorder();
        recorder.Record(Staged("m1", new OrderPlaced("o1"), s_row));
        recorder.Record(
            Staged("m2", new OrderPlaced("o2"), s_otherRow, kind: MessageKind.Send));
        recorder.Record(
            Row(MessageDeliveryKind.OutboxOutcomeUnknown, "m2", s_otherRow) with
            {
                Exception = new InvalidOperationException("Timed out")
            });
        recorder.Record(Row(MessageDeliveryKind.OutboxOutcomeUnknown, "m1", s_row));

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(
            () => recorder.Verify(unreadFailuresAllowed: false));

        // assert
        Assert.Equal(
            "harness.Verify cannot tell whether the host is idle.\n"
            + "The transaction that published OrderPlaced ended without a known outcome "
            + $"({StillOpen}).\n"
            + "The transaction that sent OrderPlaced ended without a known outcome (Timed out).",
            error.Message);
        Assert.Null(error.InnerException);
    }

    [Fact]
    public void Render_Should_NotThrow_When_AnOutcomeIsUnknown()
    {
        // arrange
        var recorder = new HarnessRecorder();
        recorder.Record(Staged("m1", new OrderPlaced("o1"), s_row));
        recorder.Record(Row(MessageDeliveryKind.OutboxOutcomeUnknown, "m1", s_row));

        // act
        var text = recorder.Render();

        // assert
        Assert.Equal("Nothing was recorded.", text);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_PrintTheRelayFailure_When_TheRowIsNotSent()
    {
        // arrange
        var recorder = new HarnessRecorder();
        recorder.Record(Staged("m1", new OrderPlaced("o1"), s_row));
        recorder.Record(Row(MessageDeliveryKind.OutboxCommitted, "m1", s_row));
        recorder.Record(
            Row(MessageDeliveryKind.OutboxRelayFailed, "m1", s_row) with
            {
                Exception = new InvalidOperationException("The broker is unreachable.")
            });

        // act
        var error = await Assert.ThrowsAsync<OperationCanceledException>(
            () => recorder.WaitUntilIdleAsync(new CancellationToken(canceled: true)));

        // assert
        Assert.Equal(
            "The wait was cancelled while the host was still busy.\n\n"
            + "  OrderPlaced  published outside a handler\n"
            + "  └─ committed to the outbox, not sent; the relay failed: "
            + "The broker is unreachable.",
            error.Message);
    }

    private static HarnessEvent Staged(
        string messageId,
        object message,
        Guid row,
        bool isScheduled = false,
        string kind = MessageKind.Publish)
        => Row(MessageDeliveryKind.OutboxStaged, messageId, row) with
        {
            Call = new object(),
            Origin = new MessageOrigin(message, kind, isScheduled, false)
        };

    private static HarnessEvent Row(MessageDeliveryKind kind, string messageId, Guid row)
        => new()
        {
            Stage = HarnessStage.Delivery,
            Delivery = kind,
            MessageId = messageId,
            Envelope = new MessageEnvelope { MessageId = messageId, ScheduledTime = s_due },
            OutboxRowId = row
        };
}
