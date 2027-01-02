using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;

namespace Mocha.Testing.Tests.Harness;

public sealed class HarnessRedeliveryTests
{
    private const string Failed =
        "harness.RedeliverAsync of HarnessRedeliveryTests.Order to OrderPlacedHandler failed. "
        + "The inner exception says why.";

    private static CancellationToken CT => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Verify_Should_Throw_When_NoWaitHasThrownAFailedRedelivery()
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(CT);
        var recorder = new HarnessRecorder();
        var redelivery = Redelivery(host);
        var failure = new InvalidOperationException("no transaction");
        var generation = recorder.StartRedelivery(redelivery);

        // act
        recorder.EndRedelivery(redelivery, generation, failure);

        // assert
        var verify = Assert.Throws<MessageBusTestHarnessException>(
            () => recorder.Verify(unreadFailuresAllowed: true));
        var list = Assert.Throws<MessageBusTestHarnessException>(
            () => recorder.Attempts(AttemptKind.Consumed, "harness.Consumed"));
        Assert.Equal((Failed, Failed), (verify.Message, list.Message));
        Assert.Same(failure, verify.InnerException);
    }

    [Fact]
    public async Task Verify_Should_Pass_When_AWaitHasThrownTheFailedRedelivery()
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(CT);
        var recorder = new HarnessRecorder();
        var redelivery = Redelivery(host);
        var failure = new InvalidOperationException("no transaction");
        recorder.EndRedelivery(redelivery, recorder.StartRedelivery(redelivery), failure);

        // act
        var error = await Assert.ThrowsAsync<MessageBusTestHarnessException>(
            () => recorder.WaitUntilIdleAsync(CT));

        // assert
        Assert.Equal(Failed, error.Message);
        Assert.Same(failure, error.InnerException);
        await recorder.WaitUntilIdleAsync(CT);
        recorder.Verify(unreadFailuresAllowed: false);
        Assert.Empty(recorder.Attempts(AttemptKind.Consumed, "harness.Consumed"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EndRedelivery_Should_KeepNothing_When_TheHarnessWasResetSinceItStarted(
        bool cleared)
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(CT);
        var recorder = new HarnessRecorder();
        var redelivery = Redelivery(host);
        var generation = recorder.StartRedelivery(redelivery);
        // A reset discards the redeliveries before it cancels them and clears the record last.
        if (cleared)
        {
            recorder.Clear();
        }
        else
        {
            recorder.DiscardRedeliveries();
        }

        // act
        recorder.EndRedelivery(redelivery, generation, new OperationCanceledException());

        // assert
        await recorder.WaitUntilIdleAsync(CT);
        recorder.Verify(unreadFailuresAllowed: false);
        Assert.Empty(recorder.Pending());
    }

    [Fact]
    public async Task Clear_Should_DropTheFailedRedelivery_When_NoWaitHasThrownIt()
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(CT);
        var recorder = new HarnessRecorder();
        var redelivery = Redelivery(host);
        recorder.EndRedelivery(
            redelivery,
            recorder.StartRedelivery(redelivery),
            new InvalidOperationException("no transaction"));

        // act
        recorder.Clear();

        // assert
        await recorder.WaitUntilIdleAsync(CT);
        recorder.Verify(unreadFailuresAllowed: false);
    }

    [Fact]
    public async Task RedeliverAsync_Should_Throw_When_TheEndpointCannotRedeliver()
    {
        // arrange
        await using var host = await HarnessTestHost.StartAsync(CT);
        var recorder = new HarnessRecorder();
        await using var services = new ServiceCollection()
            .AddSingleton(host.Runtime)
            .BuildServiceProvider();
        var harness = new MessageBusTestHarness(services, recorder);
        var transport = host.Runtime.Transports[0];
        var attempt = Redelivery(host) with
        {
            Delivery = MessageDeliveryKind.HandlerSucceeded,
            Work = new object(),
            Endpoint = new TakingEndpoint(transport),
            Message = new Order(),
            Attempt = 1
        };
        recorder.Record(attempt);
        recorder.Record(attempt with { Delivery = MessageDeliveryKind.AttemptSucceeded });
        var consumed = Assert.Single(harness.Consumed<Order>());

        // act
        var error = await Assert.ThrowsAsync<MessageBusTestHarnessException>(
            () => harness.RedeliverAsync(consumed, CT));

        // assert
        Assert.Equal(
            $"harness.RedeliverAsync is not supported on {transport.Name}: "
            + "the transport cannot deliver a message to one handler again.\n"
            + "Run this test on a transport that does (in-memory, PostgreSQL).",
            error.Message);
        Assert.Empty(recorder.Pending());
        recorder.Verify(unreadFailuresAllowed: false);
    }

    private static HarnessEvent Redelivery(HarnessTestHost host)
        => new()
        {
            Stage = HarnessStage.Delivery,
            MessageId = "m1",
            DeliveryId = "d1",
            Source = "memory://h/q/orders",
            Envelope = new MessageEnvelope
            {
                MessageId = "m1",
                MessageType = "HarnessRedeliveryTests.Order"
            },
            Consumer = host.Runtime.Consumers.First(c => c is not ReplyConsumer)
        };

    private sealed record Order;

    /// <summary>
    /// An endpoint that only takes messages from its source.
    /// </summary>
    private sealed class TakingEndpoint(MessagingTransport transport) : ReceiveEndpoint(transport)
    {
        protected override void OnInitialize(
            IMessagingConfigurationContext context,
            ReceiveEndpointConfiguration configuration)
        { }

        protected override ValueTask OnStartAsync(
            IMessagingRuntimeContext context,
            CancellationToken cancellationToken)
            => default;

        protected override ValueTask OnStopAsync(
            IMessagingRuntimeContext context,
            CancellationToken cancellationToken)
            => default;
    }
}
