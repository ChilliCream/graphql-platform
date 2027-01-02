using Microsoft.Extensions.Time.Testing;

namespace Mocha.Testing.Tests.Harness;

public sealed class HarnessListenerTests
{
    private static CancellationToken CT => TestContext.Current.CancellationToken;

    // The wait of a cancelled request can end after the cancellation has returned, and until
    // then the request is still open.
    [Fact]
    public void AwaitedBy_Should_BeFalse_When_TheTokenIsCancelledAndTheRequestIsStillOpen()
    {
        // arrange
        var responses = new DeferredResponseManager(TimeProvider.System);
        responses.AddPromise("r1", CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        var isAwaited = HarnessListener.AwaitedBy(responses, "r1", cancellation.Token);
        var before = isAwaited();

        // act
        cancellation.Cancel();

        // assert
        Assert.True(before);
        Assert.False(isAwaited());
    }

    [Fact]
    public async Task OnDelivery_Should_ReportWorkUntilAcknowledged_When_HandlerRuns()
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(CT);
        host.Script.Holds = true;

        // act
        await host.SendAsync(bus => bus.PublishAsync(new OrderPlaced("o1"), CT));
        await host.Script.EnteredAsync(CT);
        var running = host.Recorder.Pending();
        host.Script.Release();
        await host.Signals.SeenAsync(MessageDeliveryKind.Acknowledged, CT);

        // assert
        Assert.Equal(
            [PendingWorkKind.Receive, PendingWorkKind.QueuedCopy],
            running.Select(p => p.Kind));
        Assert.Equal(
            (running[1].Event.Address, running[1].Event.DeliveryId),
            (running[0].Event.Source, running[0].Event.DeliveryId));
        Assert.Empty(host.Recorder.Pending());
    }

    [Fact]
    public async Task OnDelivery_Should_KeepItsOwnEnvelope_When_DeliveryIsFinished()
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(CT);
        host.Script.Holds = true;
        await host.SendAsync(bus => bus.PublishAsync(new OrderPlaced("o1"), CT));
        await host.Script.EnteredAsync(CT);
        var copy = host.Recorder.Pending()
            .Single(p => p.Kind == PendingWorkKind.QueuedCopy)
            .Event;
        host.Script.Release();
        await host.Signals.SeenAsync(MessageDeliveryKind.Acknowledged, CT);
        // The buffer of the first delivery goes back to the pool and is rented again.
        host.Script.Holds = false;
        await host.SendAsync(bus => bus.PublishAsync(new OrderPlaced("o2"), CT));
        await host.Signals.SeenAsync(MessageDeliveryKind.Acknowledged, CT);

        // act
        var message = EnvelopeReader.Read(host.Runtime, copy.Envelope!);

        // assert
        Assert.Equal(new OrderPlaced("o1"), message);
        Assert.Equal(copy.MessageId, copy.Envelope!.MessageId);
    }

    [Fact]
    public async Task Dispatch_Should_ReportDispatchSendAndCopy_When_TransportIsSending()
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(CT);
        var sending = Array.Empty<PendingWorkKind>();
        var enqueued = Array.Empty<PendingWorkKind>();
        host.Signals.Observing = kind =>
        {
            if (kind == MessageDeliveryKind.TransportSending)
            {
                sending = host.PendingKinds();
            }
            else if (kind == MessageDeliveryKind.Enqueued)
            {
                enqueued = host.PendingKinds();
            }
        };

        // act
        await host.SendAsync(bus => bus.PublishAsync(new OrderPlaced("o1"), CT));
        await host.Signals.SeenAsync(MessageDeliveryKind.Acknowledged, CT);

        // assert
        Assert.Equal([PendingWorkKind.Dispatch, PendingWorkKind.Send], sending);
        Assert.Equal(
            [PendingWorkKind.Dispatch, PendingWorkKind.Send, PendingWorkKind.QueuedCopy],
            enqueued);
        Assert.Empty(host.Recorder.Pending());
    }

    [Fact]
    public async Task OnDelivery_Should_ParkTheDelivery_When_RetryWaitsOnTestClock()
    {
        // arrange
        var clock = new FakeTimeProvider();
        await using var host = await HarnessTestHost.StartAsync(CT, clock, RetryAfterOneHour);
        host.Script.Failures = 1;
        host.Script.Holds = true;

        // act
        await host.SendAsync(bus => bus.PublishAsync(new OrderPlaced("o1"), CT));
        await host.Signals.SeenAsync(MessageDeliveryKind.Retrying, CT);
        var waiting = host.PendingKinds();
        clock.Advance(TimeSpan.FromHours(2));
        await host.Script.EnteredAsync(CT);
        var retrying = host.PendingKinds();
        host.Script.Release();
        await host.Signals.SeenAsync(MessageDeliveryKind.Acknowledged, CT);

        // assert
        Assert.Empty(waiting);
        Assert.Equal([PendingWorkKind.Receive, PendingWorkKind.QueuedCopy], retrying);
        Assert.Empty(host.Recorder.Pending());
    }

    [Fact]
    public async Task OnDelivery_Should_KeepTheDelivery_When_RetryWaitsOnSystemClock()
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(CT, configure: RetryAfterOneHour);
        host.Script.Failures = 1;

        // act
        await host.SendAsync(bus => bus.PublishAsync(new OrderPlaced("o1"), CT));
        await host.Signals.SeenAsync(MessageDeliveryKind.Retrying, CT);

        // assert
        Assert.Equal([PendingWorkKind.Receive, PendingWorkKind.QueuedCopy], host.PendingKinds());
    }

    [Fact]
    public async Task OnDelivery_Should_ParkTheMessageUntilDue_When_ItIsScheduled()
    {
        // arrange
        var clock = new FakeTimeProvider();
        await using var host = await HarnessTestHost.StartAsync(CT, clock);
        host.Script.Holds = true;

        // act
        await host.SendAsync(
            async bus => await bus.SchedulePublishAsync(
                new OrderPlaced("o1"),
                clock.GetUtcNow().AddHours(1),
                CT));
        var parked = host.PendingKinds();
        clock.Advance(TimeSpan.FromHours(1));
        await host.Script.EnteredAsync(CT);
        var delivering = host.Recorder.Pending();
        host.Script.Release();
        await host.Signals.SeenAsync(MessageDeliveryKind.Acknowledged, CT);
        // The worker sends beside the test, so the delivery can finish before the send returns.
        await host.Signals.SeenAsync(MessageDeliveryKind.TransportSent, CT);

        // assert
        Assert.Empty(parked);
        Assert.NotEmpty(delivering);
        Assert.Empty(host.Recorder.Pending());
    }

    [Fact]
    public async Task OnDelivery_Should_CopyWhatTheBusReports_When_ItRecordsTheEvent()
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(CT);
        var runtime = (MessagingRuntime)host.Runtime;
        var consumers = runtime.Consumers.ToArray();
        var recorder = new HarnessRecorder();
        var reported = new MessageDeliveryEvent(
            MessageDeliveryKind.ScheduleRelayFailed,
            Exception: new InvalidOperationException("declined"),
            Token: "t1",
            TransactionId: Guid.NewGuid(),
            Delay: TimeSpan.FromSeconds(5))
        {
            Host = runtime.Host,
            Consumer = consumers[0],
            Sender = consumers[1],
            Attempt = 3
        };

        // act
        new HarnessListener(recorder).OnDelivery(reported);

        // assert
        var recorded = Assert.Single(recorder.Pending()).Event;
        Assert.Equal(
            (reported.Host, reported.Consumer, reported.Sender, reported.Attempt),
            (recorded.Host, recorded.Consumer, recorded.Sender, recorded.Attempt));
        Assert.Equal(
            (reported.Exception, reported.Delay, reported.TransactionId),
            (recorded.Exception, recorded.Delay, recorded.TransactionId));
    }

    private static void RetryAfterOneHour(IMessageBusHostBuilder builder)
        => builder.AddResilience(
            policy => policy
                .On<InvalidOperationException>()
                .Retry(1, TimeSpan.FromHours(1), RetryBackoffType.Constant));
}
