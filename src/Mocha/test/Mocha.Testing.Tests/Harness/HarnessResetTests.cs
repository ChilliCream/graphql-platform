using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Middlewares;
using Mocha.Transport.InMemory;

namespace Mocha.Testing.Tests.Harness;

public sealed class HarnessResetTests
{
    private const string Queue = "memory://h/q/orders";

    private static readonly Guid s_row = new("0199a000-0000-7000-8000-000000000001");

    private static CancellationToken CT => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ResetAsync_Should_DropWhatIsDueLater_When_TheClockPassesItsTime()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var services = new ServiceCollection().AddMessageBusTestHarness();
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton(new OrderPlacedScript { Failures = 1 });
        services
            .AddMessageBus()
            .AddResilience(
                policy => policy
                    .On<InvalidOperationException>()
                    .Redeliver([TimeSpan.FromHours(1)]))
            .AddEventHandler<OrderPlacedHandler>()
            .AddInMemory();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await harness.StartAsync(CT);
        await PublishAsync(provider, new OrderPlaced("parked"));
        await harness.WaitUntilIdleAsync(CT);
        await ScheduleAsync(provider, new OrderPlaced("scheduled"), clock.GetUtcNow().AddHours(1));

        // act
        await harness.ResetAsync(CT);

        // assert
        // The scheduler sends in the order of the due times, so anything left comes first.
        await ScheduleAsync(provider, new OrderPlaced("marker"), clock.GetUtcNow().AddHours(2));
        clock.Advance(TimeSpan.FromHours(3));
        await harness.WaitUntilIdleAsync(CT);
        Assert.Equal(["marker"], harness.Consumed<OrderPlaced>().Select(c => c.Message.Id));
        Assert.Empty(harness.Failed());
    }

    [Fact]
    public async Task ResetAsync_Should_LeaveTheHostUsable_When_TheBusWasNotStarted()
    {
        // arrange
        var services = new ServiceCollection().AddMessageBusTestHarness();
        services.AddSingleton<OrderPlacedScript>();
        services.AddMessageBus().AddEventHandler<OrderPlacedHandler>().AddInMemory();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await harness.ResetAsync(CT);

        // assert
        await harness.StartAsync(CT);
        await PublishAsync(provider, new OrderPlaced("first"));
        await harness.WaitUntilIdleAsync(CT);
        Assert.Equal(["first"], harness.Consumed<OrderPlaced>().Select(c => c.Message.Id));
    }

    [Fact]
    public async Task ResetAsync_Should_ListNoWork_When_OnlyAStoreDidNotFinish()
    {
        // arrange
        var store = new BlockedStore();
        var services = new ServiceCollection().AddMessageBusTestHarness();
        services.AddSingleton<IPendingMessageStore>(store);
        services.AddMessageBus().AddInMemory();
        await using var provider = services.BuildServiceProvider();
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await harness.StartAsync(CT);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(CT);
        var reset = harness.ResetAsync(cancellation.Token);
        await store.Entered.Task.WaitAsync(CT);

        // act
        await cancellation.CancelAsync();

        // assert
        var error = await Assert.ThrowsAsync<MessageBusTestHarnessException>(() => reset);
        Assert.Equal(
            "harness.ResetAsync was cancelled while work was still running. This host cannot be "
            + "used any more.\nBuild a new host.",
            error.Message);
    }

    [Fact]
    public async Task Clear_Should_CompleteTheRunningWait_When_TheHostIsStillBusy()
    {
        // arrange
        var recorder = new HarnessRecorder();
        recorder.Record(Event(MessageDeliveryKind.TransportSending) with { Work = new object() });
        var wait = recorder.WaitUntilIdleAsync(CT);
        var completedBefore = wait.IsCompleted;

        // act
        recorder.Clear();
        await wait;

        // assert
        Assert.False(completedBefore);
        Assert.Empty(recorder.Pending());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Clear_Should_ForgetTheRequest_When_NothingAnswersIt(bool hasCopy)
    {
        // arrange
        // A request with a copy is judged by the next wait, one without a copy right away.
        await using var host = await HarnessTestHost.StartAsync(CT);
        var recorder = new HarnessRecorder();
        var request = new MessageEnvelope { MessageId = "m1", Headers = new Headers() };
        request.Headers.SetMessageKind(MessageKind.Request);
        if (hasCopy)
        {
            recorder.Record(
                Event(MessageDeliveryKind.Enqueued) with { Address = Queue, DeliveryId = "d1" });
        }

        recorder.Record(
            Event(MessageDeliveryKind.TransportSent) with
            {
                Envelope = request,
                Host = host.Runtime.Host
            });

        // act
        recorder.Clear();

        // assert
        await recorder.WaitUntilIdleAsync(CT);
    }

    [Theory]
    [InlineData(MessageDeliveryKind.TransportSending, MessageDeliveryKind.TransportSent)]
    [InlineData(MessageDeliveryKind.OutboxStaged, MessageDeliveryKind.OutboxRelayed)]
    [InlineData(null, MessageDeliveryKind.Scheduled)]
    public void Clear_Should_ForgetTheMessage_When_ItLeavesTheHostAfterwards(
        MessageDeliveryKind? started,
        MessageDeliveryKind ended)
    {
        // arrange
        var recorder = new HarnessRecorder();
        var context = new object();
        var start = Event(started) with
        {
            // Without a kind the first event is the start of a bus call, which can schedule.
            Stage = started is null ? HarnessStage.DispatchStarted : HarnessStage.Delivery,
            Work = context,
            Call = context,
            OutboxRowId = started == MessageDeliveryKind.OutboxStaged ? s_row : null,
            Envelope = new MessageEnvelope { MessageId = "m1" },
            Origin = new MessageOrigin(new OrderPlaced("o1"), MessageKind.Publish, false, false)
        };
        recorder.Record(start);

        // act
        recorder.Clear();
        recorder.Record(start with { Stage = HarnessStage.Delivery, Delivery = ended });

        // assert
        Assert.Equal("Nothing was recorded.", recorder.Render());
    }

    [Fact]
    public async Task Clear_Should_ForgetTheHandlerFailure_When_ItsAttemptEndsAfterwards()
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(CT);
        var recorder = new HarnessRecorder();
        var context = new object();
        var handled = Event(MessageDeliveryKind.HandlerFailed) with
        {
            Work = context,
            Exception = new InvalidOperationException("declined")
        };
        recorder.Record(handled);

        // act
        recorder.Clear();
        recorder.Record(
            Event(MessageDeliveryKind.AttemptSucceeded) with
            {
                Work = context,
                Envelope = new MessageEnvelope { MessageId = "m1" },
                Consumer = host.Runtime.Consumers.First(c => c is not ReplyConsumer)
            });

        // assert
        Assert.Equal("Nothing was recorded.", recorder.Render());
    }

    [Fact]
    public void Clear_Should_ForgetTheDroppedMessage_When_NoHandlerFailed()
    {
        // arrange
        var recorder = new HarnessRecorder();
        recorder.Record(
            Event(MessageDeliveryKind.Discarded) with
            {
                Exception = new InvalidOperationException("broken")
            });
        var before = Record.Exception(() => recorder.Verify(unreadFailuresAllowed: false));

        // act
        recorder.Clear();

        // assert
        Assert.IsType<MessageBusTestHarnessException>(before);
        recorder.Verify(unreadFailuresAllowed: false);
    }

    [Fact]
    public void Clear_Should_ForgetTheDescription_When_TheMessageIdComesAgain()
    {
        // arrange
        var recorder = new HarnessRecorder();
        recorder.Record(
            Event(MessageDeliveryKind.TransportSending) with
            {
                Work = new object(),
                Origin = new MessageOrigin(
                    new OrderPlaced("o1"),
                    MessageKind.Publish,
                    false,
                    false)
            });

        // act
        recorder.Clear();
        recorder.Record(Event(MessageDeliveryKind.TransportSending) with { Work = new object() });

        // assert
        Assert.Equal(
            "  unknown message  sent outside a handler\n  └─ being sent",
            recorder.RenderPending());
    }

    private static HarnessEvent Event(MessageDeliveryKind? kind)
        => new() { Stage = HarnessStage.Delivery, Delivery = kind, MessageId = "m1" };

    private static async Task PublishAsync(IServiceProvider provider, OrderPlaced message)
    {
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(message, CT);
    }

    private static async Task ScheduleAsync(
        IServiceProvider provider,
        OrderPlaced message,
        DateTimeOffset due)
    {
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.SchedulePublishAsync(message, due, CT);
    }

    private sealed class BlockedStore : IPendingMessageStore
    {
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Order => 0;

        // Only the token ends this removal.
        public async ValueTask ClearAsync(CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await new TaskCompletionSource().Task.WaitAsync(cancellationToken);
        }
    }
}
