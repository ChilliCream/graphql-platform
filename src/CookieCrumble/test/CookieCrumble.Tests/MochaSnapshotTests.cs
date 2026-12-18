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
            sales #1 Dispatched publish MochaSnapshotTests.Order
            sales #2 from #1 Dispatched send MochaSnapshotTests.Reserve
            """);
        Snapshot.Create().AddTimeline(tracker.Snapshot()).MatchInline(
            """
            sales #1 DispatchStarted publish MochaSnapshotTests.Order
            sales #1 Dispatched publish MochaSnapshotTests.Order
            sales #2 from #1 DispatchStarted send MochaSnapshotTests.Reserve
            sales #2 from #1 Dispatched send MochaSnapshotTests.Reserve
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
              Send MochaSnapshotTests.Reserve
            """);
        Snapshot.Create().AddSagaHistory(saga.History).MatchInline(
            """
            (new) -> Pending [Saved]
              Send MochaSnapshotTests.Reserve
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
        bus.MatchInlineSnapshot("ScheduleSend MochaSnapshotTests.Reserve (cancelled)");
    }

    [Fact]
    public async Task MatchInlineSnapshot_Should_PrintDeclaringTypes_When_RecordedContractsAreNested()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var bus = new TestMessageBus();

        // act
        await bus.PublishAsync(new OrderEvents.Created(), ct);
        await bus.PublishAsync(new InvoiceEvents.Created(), ct);
        await bus.ReplyAsync(new CheckoutResponse.Error.Declined(), new ReplyOptions(), ct);
        await bus.ReplyAsync(new RefundResponse.Error.Declined(), new ReplyOptions(), ct);
        await bus.SendAsync(new Shipment(), ct);

        // assert
        bus.MatchInlineSnapshot(
            """
            Publish OrderEvents.Created
            Publish InvoiceEvents.Created
            Reply CheckoutResponse.Error.Declined
            Reply RefundResponse.Error.Declined
            Send Shipment
            """);
    }

    [Fact]
    public async Task MatchInlineSnapshot_Should_PrintDeclaringTypes_When_SagaSendsNestedContract()
    {
        // arrange
        await using var saga = SagaTester.Create(new CheckoutSaga());

        // act
        await saga.ExecuteAsync(new OrderEvents.Created(), TestContext.Current.CancellationToken);

        // assert
        saga.History.MatchInlineSnapshot(
            """
            (new) -> Declined [Removed]
              Publish InvoiceEvents.Created
              Send CheckoutResponse.Error.Declined
            """);
    }

    [Fact]
    public void MatchInlineSnapshot_Should_PrintDeclaringTypes_When_TrackedContractsAreNested()
    {
        // arrange
        var tracker = new MessageTracker();
        var listener = tracker.ForHost("sales");
        var context = new DispatchContext
        {
            Message = new OrderEvents.Created(),
            MessageId = Guid.NewGuid().ToString()
        };
        context.Headers.SetMessageKind(MessageKind.Publish);
        listener.Dispatch(context).Dispose();
        context.MessageId = Guid.NewGuid().ToString();
        context.Message = new CheckoutResponse.Error.Declined();

        // act
        listener.Dispatch(context).Dispose();

        // assert
        tracker.Snapshot().MatchInlineSnapshot(
            """
            sales #1 Dispatched publish CheckoutResponse.Error.Declined
            sales #2 Dispatched publish OrderEvents.Created
            """);
        Snapshot.Create().AddTimeline(tracker.Snapshot()).MatchInline(
            """
            sales #1 DispatchStarted publish OrderEvents.Created
            sales #1 Dispatched publish OrderEvents.Created
            sales #2 DispatchStarted publish CheckoutResponse.Error.Declined
            sales #2 Dispatched publish CheckoutResponse.Error.Declined
            """);
    }

    [Fact]
    public async Task MatchInlineSnapshot_Should_PrintFailure_When_OuterMiddlewareFailedAfterTheHandler()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartWithAuditAsync(
            () => throw new InvalidOperationException("audit failed"),
            ct);

        // act
        var run = await host.RunAsync(
            bus => bus.PublishAsync(new Shipment(), ct),
            new TestRunOptions { AllowFailures = true, Timeout = TimeSpan.FromMinutes(1) },
            ct);

        // assert
        run.MatchInlineSnapshot(
            """
            default #1 Dispatched publish Shipment
            default #1 Discarded publish Shipment -> Warehouse retry 1/0 ! InvalidOperationException
            """);
    }

    [Fact]
    public async Task MatchInlineSnapshot_Should_PrintConsumed_When_OuterMiddlewareSucceeded()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartWithAuditAsync(() => Task.CompletedTask, ct);

        // act
        var run = await host.RunAsync(
            bus => bus.PublishAsync(new Shipment(), ct),
            new TestRunOptions { Timeout = TimeSpan.FromMinutes(1) },
            ct);

        // assert
        run.MatchInlineSnapshot(
            """
            default #1 Dispatched publish Shipment
            default #1 Consumed publish Shipment -> Warehouse
            """);
    }

    [Fact]
    public async Task MatchInlineSnapshot_Should_PrintFailureOnce_When_HandlerThrows()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddResilience(p => p.On<InvalidOperationException>().Discard())
                .AddEventHandler<Rejecting>(),
            ct);

        // act
        var run = await host.RunAsync(
            bus => bus.PublishAsync(new Shipment(), ct),
            new TestRunOptions { AllowFailures = true, Timeout = TimeSpan.FromMinutes(1) },
            ct);

        // assert
        run.MatchInlineSnapshot(
            """
            default #1 Dispatched publish Shipment
            default #1 Failed publish Shipment -> Rejecting ! InvalidOperationException
            """);
    }

    private static Task<InMemoryTestHost> StartWithAuditAsync(
        Func<Task> audit,
        CancellationToken ct)
        => InMemoryTestHost.StartAsync(
            b => b.AddResilience(p => p.On<InvalidOperationException>().Discard())
                .AddEventHandler<Warehouse>()
                .UseConsume(
                    new ConsumerMiddlewareConfiguration(
                        (_, next) => async context =>
                        {
                            await next(context);
                            await audit();
                        },
                        "Audit"),
                    before: "Instrumentation"),
            ct);

    public sealed class Warehouse : IEventHandler<Shipment>
    {
        public ValueTask HandleAsync(Shipment message, CancellationToken cancellationToken)
            => default;
    }

    public sealed class Rejecting : IEventHandler<Shipment>
    {
        public ValueTask HandleAsync(Shipment message, CancellationToken cancellationToken)
            => throw new InvalidOperationException("rejected");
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

    public sealed class CheckoutSaga : Saga<State>
    {
        protected override void Configure(ISagaDescriptor<State> descriptor)
        {
            descriptor.Initially().OnEvent<OrderEvents.Created>()
                .StateFactory(_ => new State())
                .Publish(_ => new InvoiceEvents.Created())
                .Send(_ => new CheckoutResponse.Error.Declined())
                .TransitionTo("Declined");
            descriptor.Finally("Declined");
        }
    }
}

public static class OrderEvents
{
    public sealed record Created;
}

public static class InvoiceEvents
{
    public sealed record Created;
}

public abstract record CheckoutResponse
{
    private CheckoutResponse() { }

    public abstract record Error : CheckoutResponse
    {
        private Error() { }

        public sealed record Declined : Error;
    }
}

public abstract record RefundResponse
{
    private RefundResponse() { }

    public abstract record Error : RefundResponse
    {
        private Error() { }

        public sealed record Declined : Error;
    }
}

public sealed record Shipment;
