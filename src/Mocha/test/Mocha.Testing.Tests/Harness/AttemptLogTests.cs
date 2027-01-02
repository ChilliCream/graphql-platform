using Mocha.Middlewares;
using Mocha.Sagas;

namespace Mocha.Testing.Tests.Harness;

public sealed class AttemptLogTests
{
    private const string Queue = "memory:///q/orders";
    private const string ErrorQueue = "memory:///q/orders_error";
    private const string DeliveryId = "delivery-1";

    private static CancellationToken CT => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DeadLettered_Should_TakeTheHandlerOfTheLastAttempt_When_TheTransportReportsIt()
    {
        // arrange
        // The middleware fails outside the fault handling, so the transport moves the message.
        await using var host = await HarnessTestHost.StartAsync(
            CT,
            configure: bus => bus.UseReceive(
                new ReceiveMiddlewareConfiguration(
                    (_, next) => async context =>
                    {
                        await next(context);
                        throw new InvalidOperationException("not settled");
                    },
                    "Settle"),
                before: "ReceiveInstrumentation"),
            withErrorQueue: true);

        // act
        await host.SendAsync(bus => bus.PublishAsync(new OrderPlaced("o1"), CT));
        await host.Signals.SeenAsync(MessageDeliveryKind.Acknowledged, CT);

        // assert
        var dead = Assert.Single(
            host.Recorder.Attempts(AttemptKind.DeadLettered, "harness.DeadLettered"));
        Assert.Equal(typeof(OrderPlacedHandler), dead.Handler);
        Assert.Equal(new OrderPlaced("o1"), dead.Message);
        Assert.Equal("not settled", dead.Exception?.Message);
    }

    [Theory]
    // The fault handling of the pipeline moves the message.
    [InlineData(null, "OrderPlaced { Id = o1 }")]
    // The transport moves it and reports no message object.
    [InlineData("ReceiveInstrumentation", null)]
    public async Task DeadLettered_Should_KeepTheFailureApart_When_NoHandlerCausedIt(
        string? before,
        string? message)
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(
            CT,
            configure: bus => bus.UseReceive(
                new ReceiveMiddlewareConfiguration(
                    static (_, _) => static _ => throw new InvalidOperationException("broken"),
                    "Broken"),
                before: before),
            withErrorQueue: true);

        // act
        await host.SendAsync(bus => bus.PublishAsync(new OrderPlaced("o1"), CT));
        await host.Signals.SeenAsync(MessageDeliveryKind.Acknowledged, CT);

        // assert
        var unhandled = Assert.Single(
            host.Recorder.Attempts(AttemptKind.UnhandledDeadLetter, "harness.DeadLettered"));
        Assert.Equal(message, unhandled.Message?.ToString());
        Assert.Equal("broken", unhandled.Exception?.Message);
        Assert.NotEqual(0, unhandled.Envelope?.Body.Length);
        Assert.Empty(host.Recorder.Attempts(AttemptKind.DeadLettered, "harness.DeadLettered"));
    }

    [Fact]
    public void DeadLettered_Should_TakeTheFailedHandler_When_TheErrorQueueAttemptEndsFirst()
    {
        // arrange
        var recorder = new HarnessRecorder();
        var envelope = new MessageEnvelope { MessageId = "m1" };
        var failure = new InvalidOperationException("declined");
        RecordFailedAttempt(recorder, envelope, failure);
        RecordErrorQueueAttempt(recorder, envelope);

        // act
        recorder.Record(Moved(envelope, failure));

        // assert
        var dead = Assert.Single(
            recorder.Attempts(AttemptKind.DeadLettered, "harness.DeadLettered"));
        Assert.Equal(typeof(OrderConsumer), dead.Handler);
        Assert.Empty(
            recorder.Attempts(AttemptKind.UnhandledDeadLetter, "harness.DeadLettered"));
    }

    [Fact]
    public void DeadLettered_Should_HaveNoEntry_When_OnlyTheErrorQueueAttemptIsKnown()
    {
        // arrange
        var recorder = new HarnessRecorder();
        var envelope = new MessageEnvelope { MessageId = "m1" };
        RecordErrorQueueAttempt(recorder, envelope);

        // act
        recorder.Record(Moved(envelope, new InvalidOperationException("broken")));

        // assert
        var unhandled = Assert.Single(
            recorder.Attempts(AttemptKind.UnhandledDeadLetter, "harness.DeadLettered"));
        Assert.Null(unhandled.Handler);
        Assert.Empty(recorder.Attempts(AttemptKind.DeadLettered, "harness.DeadLettered"));
    }

    [Fact]
    public void DeadLettered_Should_TakeTheEnvelopeOfTheAttempt_When_ASweepReportsIt()
    {
        // arrange
        var recorder = new HarnessRecorder();
        var envelope = new MessageEnvelope { MessageId = "m1", MessageType = "order-placed" };
        var failure = new InvalidOperationException("declined");
        RecordFailedAttempt(recorder, envelope, failure);

        // act
        // The sweep knows the id of the message only and has no exception.
        recorder.Record(Moved(new MessageEnvelope { MessageId = "m1" }, exception: null));

        // assert
        var dead = Assert.Single(
            recorder.Attempts(AttemptKind.DeadLettered, "harness.DeadLettered"));
        Assert.Same(envelope, dead.Envelope);
        Assert.Same(failure, dead.Exception);
    }

    [Fact]
    public void Attempts_Should_DropTheKey_When_TheContextServesAnotherAttempt()
    {
        // arrange
        var recorder = new HarnessRecorder();
        var context = new object();
        recorder.Record(Attempt(MessageDeliveryKind.HandlerSucceeded, context));
        recorder.Record(Attempt(MessageDeliveryKind.AttemptSucceeded, context));

        // act
        // The next attempt of the context ends without a handler event.
        recorder.Record(Attempt(MessageDeliveryKind.AttemptSucceeded, context));

        // assert
        Assert.Single(recorder.Attempts(AttemptKind.Consumed, "harness.Consumed"));
    }

    [Fact]
    public void Unread_Should_HoldTheDeadLetter_When_TheHandlerSucceededAfterTheReadFailure()
    {
        // arrange
        var log = new AttemptLog();
        var consumer = new OrderConsumer();
        ObserveAttempt(log, consumer, failure: new InvalidOperationException("declined"));
        log.MarkRead(AttemptKind.Failed, static _ => true);
        ObserveAttempt(log, consumer, failure: null);

        // act
        log.Observe(Lost(MessageDeliveryKind.DeadLettered, new InvalidOperationException()));

        // assert
        Assert.Equal([AttemptKind.DeadLettered], log.Unread().Select(e => e.Kind));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unread_Should_HoldTheFailureOnly_When_AnotherHandlerSucceededAfterIt(
        bool reportedBySweep)
    {
        // arrange
        var log = new AttemptLog();
        ObserveAttempt(log, new OrderConsumer(), new InvalidOperationException("declined"));
        ObserveAttempt(log, new ShippingConsumer(), failure: null);
        var report = Lost(MessageDeliveryKind.DeadLettered, new InvalidOperationException());
        // The sweep of an error queue has no context and no exception.
        var sweep = Moved(new MessageEnvelope(), exception: null);

        // act
        log.Observe(reportedBySweep ? sweep : report);

        // assert
        Assert.Equal([AttemptKind.Failed], log.Unread().Select(e => e.Kind));
    }

    [Theory]
    [InlineData(DeliveryId)]
    [InlineData(null)]
    public void Unread_Should_HoldTheDroppedMessage_When_ItIsDroppedWithAnException(string? id)
    {
        // arrange
        var log = new AttemptLog();
        ObserveAttempt(log, new OrderConsumer(), failure: null);

        // act
        log.Observe(
            Lost(MessageDeliveryKind.Discarded, new InvalidOperationException()) with
            {
                DeliveryId = id
            });

        // assert
        Assert.Equal([AttemptKind.Dropped], log.Unread().Select(e => e.Kind));
    }

    [Fact]
    public void Unread_Should_BeEmpty_When_AMessageIsDroppedWithoutAnException()
    {
        // arrange
        var log = new AttemptLog();

        // act
        log.Observe(Lost(MessageDeliveryKind.Discarded, exception: null));

        // assert
        Assert.Empty(log.Unread());
    }

    [Fact]
    public void Unread_Should_HoldTheFailureOnly_When_TheMessageIsDroppedAfterIt()
    {
        // arrange
        var log = new AttemptLog();
        var failure = new InvalidOperationException("declined");
        ObserveAttempt(log, new OrderConsumer(), failure);

        // act
        log.Observe(Lost(MessageDeliveryKind.Discarded, failure));

        // assert
        Assert.Equal([AttemptKind.Failed], log.Unread().Select(e => e.Kind));
    }

    [Fact]
    public void Transitions_Should_OrderEachInstanceInItsPlaces_When_AnInstanceHasNoFirstStep()
    {
        // arrange
        // The first instance was started before the last reset, and its reports are swapped.
        var log = new AttemptLog();
        var older = ("orders", Guid.NewGuid());
        var newer = ("orders", Guid.NewGuid());
        Observe(older, "Packing", "Sent");
        Observe(newer, StateNames.Initial, "Charging");
        Observe(older, "Charging", "Packing");

        // act
        var transitions = log.Transitions();

        // assert
        Assert.Equal(
            [(older, "Packing"), (newer, "Charging"), (older, "Sent")],
            transitions.Select(t => (t.Instance, t.To)));

        void Observe((string, Guid) instance, string from, string to)
            => log.Observe(
                Attempt(MessageDeliveryKind.SagaTransitioned, new object()) with
                {
                    Transition = new(instance, from, to, new SagaStateBase(), isCommitted: true)
                });
    }

    [Fact]
    public void Observe_Should_ForgetTheFailedHandler_When_TheAttemptEndsWithASagaConflict()
    {
        // arrange
        var log = new AttemptLog();
        var context = new object();
        log.Observe(
            Attempt(MessageDeliveryKind.HandlerFailed, context) with
            {
                Exception = new InvalidOperationException("stale")
            });

        // act
        // The context serves the repeat, which ends without a run of the handler.
        log.Observe(Attempt(MessageDeliveryKind.SagaConflict, context));
        log.Observe(Attempt(MessageDeliveryKind.AttemptSucceeded, context));

        // assert
        Assert.Empty(log.All());
        Assert.Empty(log.Unread());
    }

    /// <summary>
    /// The events of one attempt on the queue, which fails when it has a failure.
    /// </summary>
    private static void ObserveAttempt(AttemptLog log, Consumer consumer, Exception? failure)
    {
        var context = new object();

        foreach (var kind in failure is null
            ? (MessageDeliveryKind[])
                [MessageDeliveryKind.HandlerSucceeded, MessageDeliveryKind.AttemptSucceeded]
            : [MessageDeliveryKind.HandlerFailed, MessageDeliveryKind.AttemptFailed])
        {
            log.Observe(
                Attempt(kind, context) with
                {
                    Source = Queue,
                    DeliveryId = DeliveryId,
                    Consumer = consumer,
                    Exception = failure
                });
        }
    }

    /// <summary>
    /// The report of the receive pipeline that moved or dropped the message of the queue.
    /// </summary>
    private static HarnessEvent Lost(MessageDeliveryKind kind, Exception? exception)
        => new()
        {
            Stage = HarnessStage.Delivery,
            Delivery = kind,
            HasContext = true,
            Source = Queue,
            DeliveryId = DeliveryId,
            Envelope = new MessageEnvelope(),
            Exception = exception
        };

    private static void RecordFailedAttempt(
        HarnessRecorder recorder,
        MessageEnvelope envelope,
        Exception exception)
    {
        var context = new object();
        recorder.Record(
            Attempt(MessageDeliveryKind.AttemptFailed, context) with
            {
                Source = Queue,
                DeliveryId = DeliveryId,
                Envelope = envelope,
                Exception = exception
            });
    }

    /// <summary>
    /// The attempt of a handler of the error queue, which got the message with its delivery id.
    /// </summary>
    private static void RecordErrorQueueAttempt(
        HarnessRecorder recorder,
        MessageEnvelope envelope)
    {
        var context = new object();

        foreach (var kind in (MessageDeliveryKind[])
            [MessageDeliveryKind.HandlerSucceeded, MessageDeliveryKind.AttemptSucceeded])
        {
            recorder.Record(
                Attempt(kind, context) with
                {
                    Source = ErrorQueue,
                    DeliveryId = DeliveryId,
                    Envelope = envelope,
                    Consumer = new ErrorConsumer()
                });
        }
    }

    /// <summary>
    /// The report of a transport that moved a message to the error queue by itself.
    /// </summary>
    private static HarnessEvent Moved(MessageEnvelope envelope, Exception? exception)
        => new()
        {
            Stage = HarnessStage.Delivery,
            Delivery = MessageDeliveryKind.DeadLettered,
            Address = ErrorQueue,
            DeliveryId = DeliveryId,
            MessageId = envelope.MessageId,
            Envelope = envelope,
            Exception = exception
        };

    private static HarnessEvent Attempt(MessageDeliveryKind kind, object context)
        => new()
        {
            Stage = HarnessStage.Delivery,
            Delivery = kind,
            Work = context,
            Envelope = new MessageEnvelope(),
            Consumer = new OrderConsumer(),
            Attempt = 1
        };

    private sealed class OrderConsumer : Consumer
    {
        protected override ValueTask ConsumeAsync(IConsumeContext context) => default;
    }

    private sealed class ShippingConsumer : Consumer
    {
        protected override ValueTask ConsumeAsync(IConsumeContext context) => default;
    }

    private sealed class ErrorConsumer : Consumer
    {
        protected override ValueTask ConsumeAsync(IConsumeContext context) => default;
    }
}
