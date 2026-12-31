using Mocha.Middlewares;

namespace Mocha.Testing.Tests.Harness;

public sealed class AttemptLogTests
{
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
}
