using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;

namespace Mocha.Testing.Tests.Harness;

public sealed partial class HarnessVerifyTests
{
    private const string LostWithoutFailure =
        "A message was moved to an error queue or dropped, although no failed handler attempt "
        + "was recorded.\n\n";

    private static CancellationToken CT => TestContext.Current.CancellationToken;

    [Fact]
    public void Verify_Should_Throw_When_ATransportDoesNotReportQueueDeliveries()
    {
        // arrange
        using var provider = new ServiceCollection()
            .AddSingleton(
                DispatchProxy
                    .Create<IMessagingRuntime, OutgoingListTests.UncountedRuntime>())
            .BuildServiceProvider();
        var harness = new MessageBusTestHarness(provider, new HarnessRecorder());

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(harness.Verify);

        // assert
        Assert.Equal(
            "harness.Verify is not supported on uncounted: "
            + "the transport does not report its queue deliveries.\n"
            + "Run this test on a transport that does (in-memory, PostgreSQL).",
            error.Message);
    }

    [Fact]
    public async Task Verify_Should_PrintTheException_When_TheTransportReportsAnUnhandledDeadLetter()
    {
        // arrange
        // The middleware fails outside the fault handling, so the transport moves the message.
        await using var host = await HarnessTestHost.StartAsync(
            CT,
            configure: bus => bus.UseReceive(
                new ReceiveMiddlewareConfiguration(
                    static (_, _) => static _ => throw new InvalidOperationException("broken"),
                    "Broken"),
                before: "ReceiveInstrumentation"),
            withErrorQueue: true);
        await host.SendAsync(bus => bus.PublishAsync(new OrderPlaced("o1"), CT));
        await host.Signals.SeenAsync(MessageDeliveryKind.Acknowledged, CT);
        await host.Recorder.WaitUntilIdleAsync(CT);

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(
            () => host.Recorder.Verify(unreadFailuresAllowed: false));

        // assert
        Assert.Equal(
            LostWithoutFailure
            + "  OrderPlaced  published outside a handler\n"
            + "     System.InvalidOperationException: broken",
            StackTraceLine().Replace(error.Message, ""));
    }

    [Fact]
    public void Verify_Should_PrintTheMessageOfTheEnvelope_When_TheDeadLetterHasNoException()
    {
        // arrange
        var recorder = new HarnessRecorder();
        // A sweep of the error queue, for a message that no bus call of this host sent.
        recorder.Record(
            new HarnessEvent
            {
                Stage = HarnessStage.Delivery,
                Delivery = MessageDeliveryKind.DeadLettered,
                MessageId = "m1",
                DeliveryId = "delivery-1",
                Envelope = new MessageEnvelope { MessageId = "m1", MessageType = "order-placed" }
            });

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(
            () => recorder.Verify(unreadFailuresAllowed: false));

        // assert
        Assert.Equal(LostWithoutFailure + "  order-placed  sent outside a handler", error.Message);
    }

    [GeneratedRegex(@"\n[ │]*(at |--- )[^\n]*")]
    private static partial Regex StackTraceLine();
}
