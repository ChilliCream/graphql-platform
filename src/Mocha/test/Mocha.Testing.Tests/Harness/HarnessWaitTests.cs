using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Middlewares;
using Mocha.Transport.InMemory;

namespace Mocha.Testing.Tests.Harness;

public sealed partial class HarnessWaitTests
{
    private const string Busy = "The wait was cancelled while the host was still busy.\n\n";

    private const string ChargeQueue = "postgres://h/q/charge";

    private static CancellationToken CT => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WaitUntilIdleAsync_Should_KeepWaiting_When_ScheduledMessageBecomesDue()
    {
        // arrange
        // The events are recorded by hand, so that no scheduler delivers the message once it is due.
        var clock = new FakeTimeProvider();
        var recorder = new HarnessRecorder(clock);
        var order = new OrderPlaced("o1");
        var scheduled = new MessageOrigin(order, MessageKind.Publish, true, false);
        recorder.Record(
            Event(MessageDeliveryKind.Scheduled, "m1", origin: scheduled) with
            {
                Token = "t1",
                DueTime = clock.GetUtcNow().AddHours(1)
            });
        var send = new object();
        recorder.Record(Event(MessageDeliveryKind.TransportSending, "m2") with { Work = send });
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(CT);
        var wait = recorder.WaitUntilIdleAsync(cancellation.Token);

        // act
        clock.Advance(TimeSpan.FromHours(2));
        recorder.Record(Event(MessageDeliveryKind.TransportSent, "m2") with { Work = send });
        await cancellation.CancelAsync();

        // assert
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => wait);
        Assert.Equal(
            Busy
            + "  OrderPlaced  scheduled outside a handler\n"
            + "  └─ due since 2000-01-01T01:00:00.0000000Z, not delivered",
            error.Message);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_ListRealTime_When_TheHostClockMovesOn()
    {
        // arrange
        var clock = new FakeTimeProvider();
        await using var host = await HarnessTestHost.StartAsync(CT, clock);
        host.Script.Holds = true;
        await host.SendAsync(bus => bus.PublishAsync(new OrderPlaced("o1"), CT));
        await host.Script.EnteredAsync(CT);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(CT);
        var wait = host.Recorder.WaitUntilIdleAsync(cancellation.Token);
        clock.Advance(TimeSpan.FromHours(1));

        // act
        await cancellation.CancelAsync();

        // assert
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => wait);
        // Less than a minute of real time passed.
        Assert.Matches(
            "^The wait was cancelled while the host was still busy\\.\n\n"
            + "  OrderPlaced  published outside a handler\n"
            + "  └─ OrderPlacedHandler  running for [1-5]?\\d\\.\\d s, attempt 1$",
            error.Message);
        host.Script.Release();
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_ListTheRetry_When_ItWaitsOnTheSystemClock()
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(
            CT,
            configure: bus => bus.AddResilience(
                policy => policy
                    .On<InvalidOperationException>()
                    .Retry(1, TimeSpan.FromHours(1), RetryBackoffType.Constant)));
        host.Script.Failures = 1;
        await host.SendAsync(bus => bus.PublishAsync(new OrderPlaced("o1"), CT));
        await host.Signals.SeenAsync(MessageDeliveryKind.Retrying, CT);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(CT);
        var wait = host.Recorder.WaitUntilIdleAsync(cancellation.Token);

        // act
        await cancellation.CancelAsync();

        // assert
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => wait);
        Assert.Equal(
            Busy + "  OrderPlaced  published outside a handler\n  └─ retry waiting",
            error.Message);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_NameTheSender_When_AHandlerMessageIsBeingSent()
    {
        // arrange
        var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await HarnessTestHost.StartAsync(
            CT,
            configure: bus => bus
                .AddEventHandler<ShipOrderHandler>()
                .UseDispatch(
                    new DispatchMiddlewareConfiguration(
                        (_, next) => async context =>
                        {
                            if (context.Message is OrderPlaced)
                            {
                                sending.TrySetResult();
                                await release.Task;
                            }

                            await next(context);
                        },
                        "Hold"),
                    after: "Instrumentation"));
        await host.SendAsync(bus => bus.PublishAsync(new ShipOrder("o1"), CT));
        await sending.Task.WaitAsync(CT);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(CT);
        var wait = host.Recorder.WaitUntilIdleAsync(cancellation.Token);

        // act
        await cancellation.CancelAsync();
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => wait);
        // Released before the assertions, so that a failing one does not leave the send held.
        release.SetResult();

        // assert
        Assert.Matches(
            "^The wait was cancelled while the host was still busy\\.\n\n"
            + "  HarnessWaitTests\\.ShipOrder  published outside a handler\n"
            + "  └─ ShipOrderHandler  running for \\d+\\.\\d s, attempt 1\n"
            + "  OrderPlaced  published by ShipOrderHandler\n"
            + "  └─ being sent$",
            error.Message);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_ListEveryMessageInOrder_When_WorkIsNotRunning()
    {
        // arrange
        var recorder = new HarnessRecorder();
        const string billing = "memory://h/q/billing";
        const string shipping = "memory://h/q/shipping";
        recorder.Record(Event(MessageDeliveryKind.ReceiverStarted, address: shipping));
        recorder.Record(Event(MessageDeliveryKind.ReceiverStarted, address: billing));
        var published = new MessageOrigin(new OrderPlaced("o1"), MessageKind.Publish, false, false);
        var sent = new MessageOrigin(new ShipOrder("o2"), MessageKind.Send, false, false);
        var row = Guid.NewGuid();
        recorder.Record(
            Event(MessageDeliveryKind.OutboxStaged, "m1", origin: published) with
            {
                OutboxRowId = row
            });
        recorder.Record(
            Event(MessageDeliveryKind.OutboxCommitted, "m1") with { OutboxRowId = row });
        recorder.Record(
            Event(MessageDeliveryKind.OutboxStaged, "m2", origin: sent) with
            {
                OutboxRowId = Guid.NewGuid()
            });
        recorder.Record(Event(MessageDeliveryKind.Enqueued, "m3", shipping, "d1", sent));
        recorder.Record(Event(MessageDeliveryKind.Enqueued, "m3", billing, "d2"));

        // act
        var error = await Assert.ThrowsAsync<OperationCanceledException>(
            () => recorder.WaitUntilIdleAsync(new CancellationToken(canceled: true)));

        // assert
        Assert.Equal(
            Busy
            + "  OrderPlaced  published outside a handler\n"
            + "  └─ committed to the outbox, not sent\n"
            + "  HarnessWaitTests.ShipOrder  sent outside a handler\n"
            + "  ├─ queued on 'billing'\n"
            + "  └─ queued on 'shipping'",
            error.Message);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Succeed_When_ACopyIsSettledBeforeItsEnqueueReport()
    {
        // arrange
        var request = new MessageEnvelope { MessageId = "m1", Headers = new Headers() };
        request.Headers.SetMessageKind(MessageKind.Request);
        var recorder = new HarnessRecorder();
        recorder.Record(Event(MessageDeliveryKind.ReceiverStarted, address: ChargeQueue));
        recorder.Record(Event(MessageDeliveryKind.Acknowledged, "m1", ChargeQueue, "d1"));
        recorder.Record(Event(MessageDeliveryKind.Enqueued, "m1", ChargeQueue, "d1"));

        // act
        recorder.Record(
            Event(MessageDeliveryKind.TransportSent, "m1") with { Envelope = request });

        // assert
        await recorder.WaitUntilIdleAsync(CT);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Fail_When_ARequestCreatesNoCopy()
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(
            CT,
            configure: bus => bus.Host(info => info.ServiceName("orders")));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(CT);
        var request = host.SendAsync(
            async bus => await bus.RequestAsync(
                new ShipOrder("o1"),
                new SendOptions { Endpoint = new Uri("memory:///t/unbound") },
                cancellation.Token));

        // act
        var error = await Assert.ThrowsAsync<MessageBusTestHarnessException>(
            () => host.Recorder.WaitUntilIdleAsync(CT));

        // assert
        Assert.Equal(
            "HarnessWaitTests.ShipOrder was sent outside a handler, but nothing answers it:\n"
            + "no handler in 'orders', and no harness.On<HarnessWaitTests.ShipOrder>() in "
            + "this test.",
            error.Message);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_WaitForTheCopy_When_ItsReceiverStartsAfterTheSend()
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(CT);
        var recorder = new HarnessRecorder();
        SendRequest(recorder, host.Runtime.Host);
        recorder.Record(Event(MessageDeliveryKind.ReceiverStarted, address: ChargeQueue));

        // act
        var wait = recorder.WaitUntilIdleAsync(CT);
        var completedWithTheCopyQueued = wait.IsCompleted;
        recorder.Record(Event(MessageDeliveryKind.Acknowledged, "m1", ChargeQueue, "d1"));
        await wait;

        // assert
        Assert.False(completedWithTheCopyQueued);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Fail_When_NoReceiverStartsForTheRequest()
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(
            CT,
            configure: bus => bus.Host(info => info.ServiceName("orders")));
        var recorder = new HarnessRecorder();
        SendRequest(recorder, host.Runtime.Host);

        // act
        var error = await Assert.ThrowsAsync<MessageBusTestHarnessException>(
            () => recorder.WaitUntilIdleAsync(CT));
        recorder.Record(Event(MessageDeliveryKind.ReceiverStarted, address: ChargeQueue));
        var later = await Assert.ThrowsAsync<MessageBusTestHarnessException>(
            () => recorder.WaitUntilIdleAsync(CT));

        // assert
        const string expected =
            "HarnessWaitTests.ShipOrder was sent outside a handler, but nothing answers it:\n"
            + "no handler in 'orders', and no harness.On<HarnessWaitTests.ShipOrder>() in "
            + "this test.";
        Assert.Equal(expected, error.Message);
        Assert.Equal(expected, later.Message);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Complete_When_TheLastEventArrivesDuringTheCall()
    {
        // arrange
        var clock = new HeldClock();
        var recorder = new HarnessRecorder(clock);
        var send = new object();
        recorder.Record(Event(MessageDeliveryKind.TransportSending, "m1") with { Work = send });
        // A message that is due later makes the wait read the clock.
        recorder.Record(
            Event(MessageDeliveryKind.Scheduled, "m2") with
            {
                Token = "t1",
                DueTime = DateTimeOffset.MaxValue
            });
        Task? wait = null;
        var waiting = new Thread(() => wait = recorder.WaitUntilIdleAsync(CT));
        var recording = new Thread(
            () => recorder.Record(
                Event(MessageDeliveryKind.TransportSent, "m1") with { Work = send }));
        clock.HoldNextRead();
        waiting.Start();
        clock.Reading.Wait(CT);

        // act
        recording.Start();
        // The event is recorded, or waits for the lock that the check holds. A check outside the
        // lock therefore never sees the event and fails every time.
        SpinWait.SpinUntil(
            () => (recording.ThreadState & (ThreadState.Stopped | ThreadState.WaitSleepJoin)) != 0);
        clock.Release();
        waiting.Join();
        recording.Join();

        // assert
        Assert.Equal(0, recorder.WaiterCount);
        await wait!;
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_LeaveNoWaiter_When_ItIsCancelled()
    {
        // arrange
        var recorder = new HarnessRecorder();
        recorder.Record(
            Event(MessageDeliveryKind.TransportSending, "m1") with { Work = new object() });
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(CT);
        var wait = recorder.WaitUntilIdleAsync(cancellation.Token);
        var waiting = recorder.WaiterCount;

        // act
        await cancellation.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => wait);

        // assert
        Assert.Equal((1, 0), (waiting, recorder.WaiterCount));
    }

    /// <summary>
    /// Records a request whose copy went to a queue that nothing consumes yet.
    /// </summary>
    private static void SendRequest(HarnessRecorder recorder, IHostInfo host)
    {
        var envelope = new MessageEnvelope { MessageId = "m1", Headers = new Headers() };
        envelope.Headers.SetMessageKind(MessageKind.Request);
        var origin = new MessageOrigin(new ShipOrder("o1"), MessageKind.Request, false, false);
        recorder.Record(
            Event(MessageDeliveryKind.Enqueued, "m1", ChargeQueue, "d1", origin));
        recorder.Record(
            Event(MessageDeliveryKind.TransportSent, "m1") with
            {
                Envelope = envelope,
                Host = host
            });
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task WaitUntilIdleAsync_Should_Return_When_AFailedRequestIsMovedToTheErrorQueue(
        bool consumesTheErrorQueue,
        int skipped)
    {
        // arrange
        var signals = new DeliverySignals();
        var builder = new ServiceCollection().AddMessageBusTestHarness().AddMessageBus();
        builder.AddDiagnosticEventListener(signals);
        builder.AddRequestHandler<FailingQuoteHandler>();
        builder.AddConsumer<QuoteErrorConsumer>();
        // The reply that tells the caller of the failure cannot be sent.
        builder.UseDispatch(
            new DispatchMiddlewareConfiguration(
                static (_, next) => context =>
                    context.Headers.GetMessageKind() == MessageKind.Fault
                        ? throw new InvalidOperationException("The reply cannot be sent.")
                        : next(context),
                "BrokenFaultReply"),
            before: "Serialization");
        builder.AddInMemory(
            transport =>
            {
                transport
                    .Queue("quotes")
                    .Handler<FailingQuoteHandler>()
                    .FaultEndpoint(new Uri("memory:///q/quotes_error"));

                if (consumesTheErrorQueue)
                {
                    transport
                        .Queue("quotes_error")
                        .Consumer<QuoteErrorConsumer>()
                        .Kind(ReceiveEndpointKind.Error);
                }
            });
        await using var provider = builder.Services.BuildServiceProvider();
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await harness.StartAsync(CT);
        await using var scope = provider.CreateAsyncScope();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(CT);
        var request = scope.ServiceProvider
            .GetRequiredService<IMessageBus>()
            .RequestAsync(
                new QuoteRequest("o1"),
                new SendOptions { Endpoint = new Uri("memory:///q/quotes") },
                cancellation.Token)
            .AsTask();
        await signals.SeenAsync(MessageDeliveryKind.Skipped, CT);

        // act
        await harness.WaitUntilIdleAsync(CT);

        // assert
        Assert.Single(harness.Failed<QuoteRequest>());
        Assert.Equal(skipped, harness.Skipped().Count);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
    }

    private static HarnessEvent Event(
        MessageDeliveryKind kind,
        string? messageId = null,
        string? address = null,
        string? deliveryId = null,
        MessageOrigin? origin = null)
        => new()
        {
            Stage = HarnessStage.Delivery,
            Delivery = kind,
            MessageId = messageId,
            Address = address,
            DeliveryId = deliveryId,
            Origin = origin
        };

    /// <summary>
    /// A clock whose next read blocks the reader until it is released.
    /// </summary>
    private sealed class HeldClock : TimeProvider
    {
        private readonly ManualResetEventSlim _released = new();
        private int _holds;

        public ManualResetEventSlim Reading { get; } = new();

        public void HoldNextRead() => Volatile.Write(ref _holds, 1);

        public void Release() => _released.Set();

        public override DateTimeOffset GetUtcNow()
        {
            if (Interlocked.Exchange(ref _holds, 0) == 1)
            {
                Reading.Set();
                _released.Wait(CT);
            }

            return base.GetUtcNow();
        }
    }

    public sealed record ShipOrder(string Id);

    public sealed record QuoteRequest(string Id) : IEventRequest<Quote>;

    public sealed record Quote(string Id);

    public sealed class FailingQuoteHandler : IEventRequestHandler<QuoteRequest, Quote>
    {
        public ValueTask<Quote> HandleAsync(
            QuoteRequest request,
            CancellationToken cancellationToken)
            => throw new InvalidOperationException("No quote.");
    }

    public sealed class QuoteErrorConsumer : IConsumer<OrderPlaced>
    {
        public ValueTask ConsumeAsync(IConsumeContext<OrderPlaced> context) => default;
    }

    public sealed class ShipOrderHandler(IMessageBus bus) : IEventHandler<ShipOrder>
    {
        public async ValueTask HandleAsync(ShipOrder message, CancellationToken cancellationToken)
            => await bus.PublishAsync(new OrderPlaced(message.Id), cancellationToken);
    }
}
