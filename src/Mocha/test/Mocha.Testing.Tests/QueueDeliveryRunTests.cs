using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;
using Mocha.Transport.InMemory;

namespace Mocha.Testing.Tests;

public sealed class QueueDeliveryRunTests
{
    private static readonly TimeSpan s_deadline = TimeSpan.FromMinutes(1);
    private static readonly TestRunOptions s_options = new() { Timeout = s_deadline };
    private static readonly Uri s_orders = new("postgres://localhost:5432/q/orders");
    private static readonly Uri s_errors = new("postgres://localhost:5432/q/orders_error");

    [Fact]
    public async Task RunAsync_Should_NotCountReceiversAsWork_When_HostStartsAndStopsBetweenRuns()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var orders = await SessionHost.StartAsync(
            b => b.AddTestEventHandler<Placed>(_ => { }, "desk"),
            ct,
            tracker);
        await tracker.RunAsync(() => orders.Bus.PublishAsync(new Placed(1), ct), s_options, ct);
        await using var session = tracker.BeginSession(s_deadline);

        // act
        await using (await SessionHost.StartAsync(
            b => b.AddTestEventHandler<Placed>(_ => { }, "second"),
            ct,
            tracker))
        {
        }

        var between = session.Snapshot().Timeline.Select(m => m.Delivery).Distinct().Order();
        var next = await tracker.RunAsync(
            () => orders.Bus.PublishAsync(new Placed(2), ct),
            s_options,
            ct);

        // assert
        Assert.Equal(
            [MessageDeliveryKind.ReceiverStarted, MessageDeliveryKind.ReceiverStopped],
            between.Cast<MessageDeliveryKind>());
        Assert.Equal(["desk"], next.Consumed<Placed>().Select(m => m.ConsumerName));
        Assert.Null(Record.Exception(tracker.ShouldHaveNoWorkOutsideRuns));
    }

    [Fact]
    public async Task RunAsync_Should_FailPointingToSessions_When_TransportDoesNotReportQueueDeliveries()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        var observer = (IMessageDeliveryObserver)tracker.ForHost("orders");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = s_options with { AllowFailures = true, StopTimeout = TimeSpan.Zero };
        var sent = new MessageEnvelope { MessageId = "m1", MessageType = "urn:message:placed" };

        // act
        var error = await Record.ExceptionAsync(
            () => tracker.RunAsync(
                async () =>
                {
                    observer.OnDelivery(new(MessageDeliveryKind.TransportSending, Envelope: sent));
                    await release.Task;
                },
                options,
                ct));
        var actionWasRunning = !release.Task.IsCompleted;
        release.SetResult();

        // assert
        Assert.True(actionWasRunning);
        Assert.Equal(
            "The run sent urn:message:placed from host 'orders' over a transport that does not "
                + "report queue deliveries, so the run cannot tell when its queues are empty. "
                + "Open a session with MessageTracker.BeginSession before the action and wait "
                + "for the expected outcome with one of its WaitFor methods, for example "
                + "WaitForConsumedAsync.",
            Assert.IsType<MessageTrackingException>(error).Headline());
    }

    [Fact]
    public async Task RunAsync_Should_Complete_When_ReleaseIsObservedBeforeScheduled()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        var released = new ManualResetEventSlim();
        var services = new ServiceCollection();
        services.AddMessageBus()
            .AddDiagnosticEventListener(new HoldScheduled(released))
            .AddMessageTracking(tracker)
            .AddDiagnosticEventListener(new SignalReleased(released))
            .AddTestEventHandler<Placed>(_ => { }, "desk")
            .AddInMemory();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var running = await provider.StartMessageBusAsync(ct);
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var due = DateTimeOffset.UtcNow.AddMinutes(-1);

        // act
        var run = await tracker.RunAsync(
            async () => await bus.SchedulePublishAsync(new Placed(1), due, ct),
            s_options,
            ct);

        // assert
        var release = Assert.Single(run.Deliveries(MessageDeliveryKind.ScheduleReleased));
        var scheduled = Assert.Single(run.Deliveries(MessageDeliveryKind.Scheduled));
        Assert.True(release.Sequence < scheduled.Sequence);
        Assert.Equal(["desk"], run.Consumed<Placed>().Select(m => m.ConsumerName));
        Assert.Empty(run.Scheduled);
    }

    [Fact]
    public void Snapshot_Should_KeepTransportFacts_When_TheyCarryNoMessage()
    {
        // arrange
        var tracker = new MessageTracker();
        var observer = (IMessageDeliveryObserver)tracker.ForHost("orders");
        var moved = new MessageEnvelope { MessageId = "m1" };

        // act
        observer.OnDelivery(new(MessageDeliveryKind.ReceiverStarted, Address: s_orders));
        observer.OnDelivery(new(MessageDeliveryKind.DeadLettered, Envelope: moved, Address: s_errors));
        observer.OnDelivery(new(MessageDeliveryKind.Acknowledged, Envelope: moved, Address: s_orders));
        observer.OnDelivery(new(MessageDeliveryKind.ReceiverStopped, Address: s_orders));
        var snapshot = tracker.Snapshot();

        // assert
        Assert.Equal(
            [
                (MessageDeliveryKind.ReceiverStarted, null, s_orders.ToString()),
                (MessageDeliveryKind.DeadLettered, "m1", s_errors.ToString()),
                (MessageDeliveryKind.Acknowledged, "m1", s_orders.ToString()),
                (MessageDeliveryKind.ReceiverStopped, null, s_orders.ToString())
            ],
            snapshot.Timeline.Select(m => (m.Delivery!.Value, m.MessageId, m.Destination)));
        Assert.Equal(5, snapshot.ToDiagnosticString().Split(Environment.NewLine).Length - 1);
        Assert.Empty(snapshot.Consumed);
        Assert.Empty(snapshot.Dispatched);
    }

    public sealed record Placed(int Id);

    private sealed class HoldScheduled(ManualResetEventSlim released)
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.Scheduled && !released.Wait(s_deadline))
            {
                throw new TimeoutException("The scheduled message was not released.");
            }
        }
    }

    private sealed class SignalReleased(ManualResetEventSlim released)
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.ScheduleReleased)
            {
                released.Set();
            }
        }
    }
}
