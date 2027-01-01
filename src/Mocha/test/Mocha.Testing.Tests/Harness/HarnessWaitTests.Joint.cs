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
        var error = await Assert.ThrowsAsync<MessageBusTestHarnessException>(() => wait);
        Assert.Equal(
            "harness.WaitUntilIdleAsync cannot tell whether the host is idle.\n"
            + "The transaction that published OrderPlaced ended without a known outcome "
            + "(the transaction was still open when its DbContext was disposed).",
            error.Message);
        Assert.Equal((0, 0), (orders.WaiterCount, payments.WaiterCount));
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
