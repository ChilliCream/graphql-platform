using CookieCrumble.Mocha;
using global::Mocha;
using global::Mocha.Middlewares;
using global::Mocha.Sagas;
using global::Mocha.Testing;

namespace CookieCrumble;

public sealed class MochaSnapshotTests
{
    [Fact]
    public void MatchInlineSnapshot_Should_NormalizeIds_When_DispatchesAreRelated()
    {
        // arrange
        var tracker = new MessageTracker();
        var listener = tracker.ForHost("sales");
        var context = new DispatchContext { Message = new Order(), MessageId = Guid.NewGuid().ToString() };
        context.Headers.SetMessageKind(MessageKind.Publish);
        listener.Dispatch(context).Dispose();
        context.CausationId = context.MessageId;
        context.MessageId = Guid.NewGuid().ToString();
        context.Message = new Reserve();
        context.Headers.SetMessageKind(MessageKind.Send);

        // act
        listener.Dispatch(context).Dispose();

        // assert
        tracker.Snapshot().MatchInlineSnapshot(
            """
            sales #1 Dispatched publish Order
            sales #2 from #1 Dispatched send Reserve
            """);
        Snapshot.Create().AddTimeline(tracker.Snapshot()).MatchInline(
            """
            sales #1 DispatchStarted publish Order
            sales #1 Dispatched publish Order
            sales #2 from #1 DispatchStarted send Reserve
            sales #2 from #1 Dispatched send Reserve
            """);
    }

    [Fact]
    public async Task MatchInlineSnapshot_Should_SummarizeOperations_When_SagaProcessesEvent()
    {
        // arrange
        await using var saga = SagaTester.Create(new OrderSaga());

        // act
        var step = await saga.DeliverAsync(new Order(), new MessageInput(), TestContext.Current.CancellationToken);

        // assert
        step.MatchInlineSnapshot(
            """
            (new) -> Pending [Saved]
              Send Reserve
            """);
        Snapshot.Create().AddSagaHistory(saga.History).MatchInline(
            """
            (new) -> Pending [Saved]
              Send Reserve
            """);
    }

    [Fact]
    public async Task MatchInlineSnapshot_Should_OmitToken_When_RecordIsCancelled()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var bus = new TestMessageBus();
        var scheduled = await bus.ScheduleSendAsync(new Reserve(), DateTimeOffset.UtcNow.AddDays(1), ct);

        // act
        await bus.CancelScheduledMessageAsync(scheduled.Token!, ct);

        // assert
        bus.MatchInlineSnapshot("ScheduleSend Reserve (cancelled)");
    }

    public sealed record Order;
    public sealed record Reserve;
    public sealed record Reserved;
    public sealed class State : SagaStateBase;

    public sealed class OrderSaga : Saga<State>
    {
        protected override void Configure(ISagaDescriptor<State> descriptor)
        {
            descriptor.Initially().OnEvent<Order>()
                .StateFactory(_ => new State())
                .Send(_ => new Reserve())
                .TransitionTo("Pending");
            descriptor.During("Pending").OnEvent<Reserved>().TransitionTo("Done");
            descriptor.Finally("Done");
        }
    }
}
