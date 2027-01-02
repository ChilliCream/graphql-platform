using Microsoft.Extensions.Time.Testing;
using Mocha.Middlewares;

namespace Mocha.Testing.Tests.Harness;

public sealed partial class HarnessWaitTests
{
    private const string First = "postgres://first";

    private static readonly string[] s_names = ["orders", "payments"];

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Wait_When_AMessageTravelsBetweenTheHosts()
    {
        // arrange
        var (orders, payments) = (new HarnessRecorder(), new HarnessRecorder());
        payments.Record(Queue(MessageDeliveryKind.ReceiverStarted, First));
        Send(orders, First);

        // act
        var alone = (orders.WaitUntilIdleAsync(CT), payments.WaitUntilIdleAsync(CT));
        var together = HarnessRecorder.WaitUntilIdleAsync([orders, payments], s_names, CT);
        var completedWhileTravelling = together.IsCompleted;
        payments.Record(Queue(MessageDeliveryKind.Acknowledged, First));
        await together;

        // assert
        Assert.True(alone.Item1.IsCompletedSuccessfully);
        Assert.True(alone.Item2.IsCompletedSuccessfully);
        Assert.False(completedWhileTravelling);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Return_When_AnotherBrokerHasTheSameQueueAddress()
    {
        // arrange
        var (orders, payments) = (new HarnessRecorder(), new HarnessRecorder());
        payments.Record(Queue(MessageDeliveryKind.ReceiverStarted, "postgres://second"));
        Send(orders, First);

        // act
        var wait = HarnessRecorder.WaitUntilIdleAsync([orders, payments], s_names, CT);

        // assert
        Assert.True(wait.IsCompletedSuccessfully);
        await wait;
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Wait_When_TheHostsAreIdleOneAfterTheOther()
    {
        // arrange
        var (orders, payments) = (new HarnessRecorder(), new HarnessRecorder());
        var (first, second, third) = (new object(), new object(), new object());
        orders.Record(Sending(MessageDeliveryKind.TransportSending, first));
        payments.Record(Sending(MessageDeliveryKind.TransportSending, second));
        var wait = HarnessRecorder.WaitUntilIdleAsync([orders, payments], s_names, CT);

        // act
        orders.Record(Sending(MessageDeliveryKind.TransportSent, first));
        orders.Record(Sending(MessageDeliveryKind.TransportSending, third));
        payments.Record(Sending(MessageDeliveryKind.TransportSent, second));
        var waitingWhileOrdersIsBusy = (orders.WaiterCount, payments.WaiterCount);
        orders.Record(Sending(MessageDeliveryKind.TransportSent, third));
        await wait;

        // assert
        Assert.Equal((1, 1), waitingWhileOrdersIsBusy);
        Assert.Equal((0, 0), (orders.WaiterCount, payments.WaiterCount));
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_FailAtOnce_When_AnOutboxOutcomeOfOneHostIsUnknown()
    {
        // arrange
        var (orders, payments) = (new HarnessRecorder(), new HarnessRecorder());
        orders.Record(Sending(MessageDeliveryKind.TransportSending, new object()));
        var wait = HarnessRecorder.WaitUntilIdleAsync([orders, payments], s_names, CT);
        var origin = new MessageOrigin(new OrderPlaced("o1"), MessageKind.Publish, false, false);
        var row = Guid.NewGuid();
        payments.Record(
            Event(MessageDeliveryKind.OutboxStaged, "m2", origin: origin) with
            {
                OutboxRowId = row
            });

        // act
        payments.Record(
            Event(MessageDeliveryKind.OutboxOutcomeUnknown, "m2") with { OutboxRowId = row });

        // assert
        // The wait has ended with the event, so a missing failure does not leave the test waiting.
        Assert.Equal((0, 0), (orders.WaiterCount, payments.WaiterCount));
        var error = await Assert.ThrowsAsync<MessageBusTestHarnessException>(() => wait);
        Assert.Equal(
            "harness.WaitUntilIdleAsync cannot tell whether the host is idle.\n"
            + "The transaction that published OrderPlaced ended without a known outcome "
            + "(the transaction was still open when its DbContext was disposed).",
            error.Message);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_NameTheHostOfEachMessage_When_ItIsCancelled()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var (orders, payments) = (new HarnessRecorder(clock), new HarnessRecorder(clock));
        payments.Record(Queue(MessageDeliveryKind.ReceiverStarted, First));
        // A retry of the other host holds the place that the queued message waits for.
        payments.Record(
            Event(MessageDeliveryKind.Retrying, "m0", deliveryId: "d0") with
            {
                Source = ChargeQueue,
                Parked = ParkedDeliveryKind.Retry,
                DueTime = clock.GetUtcNow().AddMinutes(1),
                Envelope = new MessageEnvelope { MessageId = "m0", MessageType = "earlier" }
            });
        Send(orders, First);
        orders.Record(
            Sending(MessageDeliveryKind.TransportSending, new object()) with
            {
                MessageId = "m2",
                Origin = new MessageOrigin(
                    new OrderPlaced("o2"), MessageKind.Publish, false, false)
            });
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(CT);
        var wait = HarnessRecorder.WaitUntilIdleAsync(
            [orders, payments], s_names, cancellation.Token);

        // act
        await cancellation.CancelAsync();

        // assert
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => wait);
        Assert.Equal(
            Busy
            + "  [orders] OrderPlaced  published outside a handler\n"
            + "  └─ being sent\n"
            + "  [payments] HarnessWaitTests.ShipOrder  sent outside a handler\n"
            + "  └─ queued on 'charge'\n"
            + "  [payments] earlier  sent outside a handler\n"
            + "  └─ retry waiting, holds a place of 'charge'",
            error.Message);
        Assert.Equal((0, 0), (orders.WaiterCount, payments.WaiterCount));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WaitUntilIdleAsync_Should_TakeTheLocksInOneOrder_When_HostsAreReordered(
        bool reversed)
    {
        // arrange
        var clock = new HeldClock();
        var (orders, payments) = (new HarnessRecorder(), new HarnessRecorder(clock));
        // A message that is due later makes the read of the pending work read the clock.
        payments.Record(
            Event(MessageDeliveryKind.Scheduled, "m1") with
            {
                Token = "t1",
                DueTime = DateTimeOffset.MaxValue
            });
        HarnessRecorder[] hosts = reversed ? [payments, orders] : [orders, payments];
        var holding = new Thread(() => payments.Pending());
        clock.HoldNextRead();
        holding.Start();
        clock.Reading.Wait(CT);
        Task? wait = null;
        var waiting = new Thread(
            () => wait = HarnessRecorder.WaitUntilIdleAsync(hosts, s_names, CT));
        waiting.Start();
        SpinUntilBlocked(waiting);

        // act
        // The lock of the first recorder is taken first, so the wait holds it by now.
        var probe = new Thread(() => orders.Pending());
        probe.Start();
        SpinUntilBlocked(probe);
        var blocked = probe.IsAlive;
        clock.Release();
        holding.Join();
        waiting.Join();
        probe.Join();

        // assert
        Assert.True(blocked);
        await wait!;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WaitUntilIdleAsync_Should_Complete_When_AnEventArrivesWhileItRegisters(
        bool inSecondHost)
    {
        // arrange
        var clock = new HeldClock();
        var (orders, payments) = (new HarnessRecorder(clock), new HarnessRecorder());
        var busy = inSecondHost ? payments : orders;
        var send = new object();
        busy.Record(Sending(MessageDeliveryKind.TransportSending, send));
        // A message that is due later makes the wait read the clock.
        orders.Record(
            Event(MessageDeliveryKind.Scheduled, "m2") with
            {
                Token = "t1",
                DueTime = DateTimeOffset.MaxValue
            });
        Task? wait = null;
        var waiting = new Thread(
            () => wait = HarnessRecorder.WaitUntilIdleAsync([orders, payments], s_names, CT));
        var recording = new Thread(
            () => busy.Record(Sending(MessageDeliveryKind.TransportSent, send)));
        clock.HoldNextRead();
        waiting.Start();
        clock.Reading.Wait(CT);

        // act
        recording.Start();
        // The event is recorded, or waits for the lock that the check holds.
        SpinUntilBlocked(recording);
        clock.Release();
        waiting.Join();
        recording.Join();

        // assert
        Assert.Equal((0, 0), (orders.WaiterCount, payments.WaiterCount));
        await wait!;
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_CompleteBoth_When_TwoWaitsHaveOppositeOrder()
    {
        // arrange
        var (orders, payments) = (new HarnessRecorder(), new HarnessRecorder());
        var (first, second) = (new object(), new object());
        orders.Record(Sending(MessageDeliveryKind.TransportSending, first));
        payments.Record(Sending(MessageDeliveryKind.TransportSending, second));
        var forward = HarnessRecorder.WaitUntilIdleAsync([orders, payments], s_names, CT);
        var backward = HarnessRecorder.WaitUntilIdleAsync([payments, orders], s_names, CT);

        // act
        await Task.WhenAll(
            Task.Run(
                () => orders.Record(Sending(MessageDeliveryKind.TransportSent, first)), CT),
            Task.Run(
                () => payments.Record(Sending(MessageDeliveryKind.TransportSent, second)), CT));

        // assert
        await Task.WhenAll(forward, backward).WaitAsync(CT);
        Assert.Equal((0, 0), (orders.WaiterCount, payments.WaiterCount));
    }

    [Fact]
    public async Task Clear_Should_LeaveTheJointWaitRunning_When_TheOtherHostIsBusy()
    {
        // arrange
        var (orders, payments) = (new HarnessRecorder(), new HarnessRecorder());
        var send = new object();
        orders.Record(Sending(MessageDeliveryKind.TransportSending, send));
        payments.Record(Sending(MessageDeliveryKind.TransportSending, new object()));
        var wait = HarnessRecorder.WaitUntilIdleAsync([orders, payments], s_names, CT);

        // act
        payments.Clear();
        var waitingAfterTheClear = (orders.WaiterCount, payments.WaiterCount);
        orders.Record(Sending(MessageDeliveryKind.TransportSent, send));
        await wait;

        // assert
        Assert.Equal((1, 1), waitingAfterTheClear);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Return_When_TheReceiverAloneWasReset()
    {
        // arrange
        var (orders, payments) = (new HarnessRecorder(), new HarnessRecorder());
        payments.Record(Queue(MessageDeliveryKind.ReceiverStarted, First));
        Send(orders, First);
        payments.Record(Queue(MessageDeliveryKind.Acknowledged, First));
        await HarnessRecorder.WaitUntilIdleAsync([orders, payments], s_names, CT);

        // act
        payments.Clear();
        var next = HarnessRecorder.WaitUntilIdleAsync([orders, payments], s_names, CT);

        // assert
        Assert.True(next.IsCompletedSuccessfully);
        await next;
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_KeepTheCopy_When_NoHostConsumedItsQueue()
    {
        // arrange
        var (orders, payments) = (new HarnessRecorder(), new HarnessRecorder());
        Send(orders, First);
        await HarnessRecorder.WaitUntilIdleAsync([orders, payments], s_names, CT);
        payments.Record(Queue(MessageDeliveryKind.ReceiverStarted, First));

        // act
        var next = HarnessRecorder.WaitUntilIdleAsync([orders, payments], s_names, CT);
        var completedWithTheCopyQueued = next.IsCompleted;
        payments.Record(Queue(MessageDeliveryKind.Acknowledged, First));
        await next;

        // assert
        Assert.False(completedWithTheCopyQueued);
    }

    [Theory]
    [InlineData(MessageDeliveryKind.Acknowledged, false)]
    [InlineData(MessageDeliveryKind.Acknowledged, true)]
    [InlineData(MessageDeliveryKind.ScheduleReleased, false)]
    [InlineData(MessageDeliveryKind.ScheduleCancelled, false)]
    [InlineData(MessageDeliveryKind.ScheduleCancelled, true)]
    public async Task WaitUntilIdleAsync_Should_Return_When_TheHostThatEndedAScheduleWasReset(
        MessageDeliveryKind ending,
        bool hasCopy)
    {
        // arrange
        var (orders, payments) = (new HarnessRecorder(), new HarnessRecorder());
        payments.Record(Queue(MessageDeliveryKind.ReceiverStarted, First));
        orders.Record(
            Event(MessageDeliveryKind.Scheduled, "m1") with
            {
                Token = "t1",
                DueTime = DateTimeOffset.MinValue
            });
        if (hasCopy || ending == MessageDeliveryKind.Acknowledged)
        {
            orders.Record(Queue(MessageDeliveryKind.Enqueued, First) with { Token = "t1" });
        }

        payments.Record(Queue(ending, First) with { Token = "t1" });
        await HarnessRecorder.WaitUntilIdleAsync([orders, payments], s_names, CT);

        // act
        payments.Clear();
        var next = HarnessRecorder.WaitUntilIdleAsync([orders, payments], s_names, CT);

        // assert
        Assert.True(next.IsCompletedSuccessfully);
        await next;
    }

    [Theory]
    [InlineData(MessageDeliveryKind.OutboxCommitted)]
    [InlineData(MessageDeliveryKind.OutboxOutcomeUnknown)]
    public async Task WaitUntilIdleAsync_Should_Return_When_TheHostThatRelayedARowWasReset(
        MessageDeliveryKind outcome)
    {
        // arrange
        var (orders, payments) = (new HarnessRecorder(), new HarnessRecorder());
        var row = Guid.NewGuid();
        var origin = new MessageOrigin(new OrderPlaced("o1"), MessageKind.Publish, false, false);
        orders.Record(
            Event(MessageDeliveryKind.OutboxStaged, "m1", origin: origin) with
            {
                OutboxRowId = row
            });
        orders.Record(Event(outcome, "m1") with { OutboxRowId = row });
        payments.Record(
            Event(MessageDeliveryKind.OutboxRelayed, "m1") with { OutboxRowId = row });
        await HarnessRecorder.WaitUntilIdleAsync([orders, payments], s_names, CT);

        // act
        payments.Clear();
        var next = HarnessRecorder.WaitUntilIdleAsync([orders, payments], s_names, CT);

        // assert
        Assert.True(next.IsCompletedSuccessfully);
        await next;
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_LetTheRequesterBeRead_When_TheOtherHostNeverAnswers()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var (orders, payments) = (new HarnessRecorder(clock), new HarnessRecorder(clock));
        var receive = new HarnessEvent
        {
            Stage = HarnessStage.ReceiveStarted,
            Work = new object(),
            MessageId = "m0",
            Source = ChargeQueue,
            DeliveryId = "d0"
        };
        orders.Record(receive);
        var dispatch = new object();
        orders.Record(
            new HarnessEvent
            {
                Stage = HarnessStage.DispatchStarted,
                Work = dispatch,
                MessageId = "m1",
                Requester = (ChargeQueue, "d0", static () => true)
            });
        orders.Record(
            new HarnessEvent
            {
                Stage = HarnessStage.DispatchEnded,
                Work = dispatch,
                MessageId = "m1"
            });
        payments.LeaveUnanswered("m1", clock.GetUtcNow().AddMinutes(1));
        await HarnessRecorder.WaitUntilIdleAsync([orders, payments], s_names, CT);

        // act
        payments.Clear();

        // assert
        Assert.Empty(orders.Pending());
        var next = HarnessRecorder.WaitUntilIdleAsync([orders, payments], s_names, CT);
        Assert.True(next.IsCompletedSuccessfully);
        await next;
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_CoverTheRequest_When_TheOtherHostConsumesIt()
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(CT);
        var (orders, payments) = (new HarnessRecorder(), new HarnessRecorder());
        payments.Record(Event(MessageDeliveryKind.ReceiverStarted, address: ChargeQueue));
        SendRequest(orders, host.Runtime.Host);

        // act
        var wait = HarnessRecorder.WaitUntilIdleAsync([orders, payments], s_names, CT);
        var waiting = (orders.WaiterCount, payments.WaiterCount);
        payments.Record(Event(MessageDeliveryKind.Acknowledged, "m1", ChargeQueue, "d1"));
        await wait;

        // assert
        Assert.Equal((1, 1), waiting);
        // The wait has seen the answer, so the host of the requester does not miss it either.
        await orders.WaitUntilIdleAsync(CT);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_NameEveryHost_When_NoneConsumesTheRequest()
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(CT);
        var (orders, payments) = (new HarnessRecorder(), new HarnessRecorder());
        // The same queue address on another broker.
        payments.Record(
            Event(MessageDeliveryKind.ReceiverStarted, address: ChargeQueue) with
            {
                Broker = "postgres://second"
            });
        SendRequest(orders, host.Runtime.Host);

        // act
        var error = await Assert.ThrowsAsync<MessageBusTestHarnessException>(
            () => HarnessRecorder.WaitUntilIdleAsync(
                [orders, payments, new HarnessRecorder()],
                ["orders", "payments", "shipping"],
                CT));

        // assert
        Assert.Equal(
            "HarnessWaitTests.ShipOrder was sent outside a handler, but nothing answers it:\n"
            + "no handler in 'orders', 'payments' or 'shipping', and no "
            + "harness.On<HarnessWaitTests.ShipOrder>() in this test.",
            error.Message);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_FailTheRunningWait_When_TheOtherHostSkipsARequest()
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(CT);
        var (orders, payments) = (new HarnessRecorder(), new HarnessRecorder());
        payments.Record(Event(MessageDeliveryKind.ReceiverStarted, address: ChargeQueue));
        SendRequest(orders, host.Runtime.Host);
        var wait = HarnessRecorder.WaitUntilIdleAsync([orders, payments], s_names, CT);
        var envelope = new MessageEnvelope
        {
            MessageId = "m1",
            MessageType = "urn:message:ship-order",
            Headers = new Headers()
        };
        envelope.Headers.SetMessageKind(MessageKind.Request);

        // act
        payments.Record(
            Event(MessageDeliveryKind.NoConsumerMatched, "m1") with
            {
                Envelope = envelope,
                Host = host.Runtime.Host
            });

        // assert
        var error = await Assert.ThrowsAsync<MessageBusTestHarnessException>(() => wait);
        // The type and the sender are those that the host of the sender knows.
        Assert.Equal(
            "HarnessWaitTests.ShipOrder was sent outside a handler, but nothing answers it:\n"
            + "no handler in 'orders' or 'payments', and no "
            + "harness.On<HarnessWaitTests.ShipOrder>() in this test.",
            error.Message);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Fail_When_TheOtherHostSkipsARequestOfASaga()
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(CT);
        var (orders, payments) = (new HarnessRecorder(), new HarnessRecorder());
        payments.Record(Event(MessageDeliveryKind.ReceiverStarted, address: ChargeQueue));
        // A saga sends its request, so only the host of the sender knows that it is one.
        var envelope = new MessageEnvelope { MessageId = "m1", Headers = new Headers() };
        envelope.Headers.SetMessageKind(MessageKind.Send);
        var origin = new MessageOrigin(new ShipOrder("o1"), MessageKind.Request, false, false);
        orders.Record(Event(MessageDeliveryKind.Enqueued, "m1", ChargeQueue, "d1", origin));
        orders.Record(
            Event(MessageDeliveryKind.TransportSent, "m1") with
            {
                Envelope = envelope,
                Host = host.Runtime.Host
            });
        var wait = HarnessRecorder.WaitUntilIdleAsync([orders, payments], s_names, CT);

        // act
        payments.Record(
            Event(MessageDeliveryKind.NoConsumerMatched, "m1") with
            {
                Envelope = envelope,
                Host = host.Runtime.Host
            });

        // assert
        // The wait has ended with the event, so a missing verdict does not leave the test waiting.
        Assert.Equal((0, 0), (orders.WaiterCount, payments.WaiterCount));
        var error = await Assert.ThrowsAsync<MessageBusTestHarnessException>(() => wait);
        Assert.Equal(
            "HarnessWaitTests.ShipOrder was sent outside a handler, but nothing answers it:\n"
            + "no handler in 'orders' or 'payments', and no "
            + "harness.On<HarnessWaitTests.ShipOrder>() in this test.",
            error.Message);
    }

    /// <summary>
    /// Records a sent message whose copy went to the queue of the broker.
    /// </summary>
    private static void Send(HarnessRecorder recorder, string broker)
    {
        var send = new object();
        var origin = new MessageOrigin(new ShipOrder("o1"), MessageKind.Send, false, false);
        recorder.Record(
            Sending(MessageDeliveryKind.TransportSending, send) with { Origin = origin });
        recorder.Record(Queue(MessageDeliveryKind.Enqueued, broker));
        recorder.Record(Sending(MessageDeliveryKind.TransportSent, send));
    }

    private static HarnessEvent Queue(MessageDeliveryKind kind, string broker)
        => Event(kind, "m1", ChargeQueue, "d1") with { Broker = broker };

    private static HarnessEvent Sending(MessageDeliveryKind kind, object send)
        => Event(kind, "m1") with { Work = send };

    private static void SpinUntilBlocked(Thread thread)
        => SpinWait.SpinUntil(
            () => (thread.ThreadState & (ThreadState.Stopped | ThreadState.WaitSleepJoin)) != 0);
}
