using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Events;
using Mocha.Testing;
using Xunit;

namespace Mocha.TestHelpers;

public abstract partial class HarnessContractTests
{
    [Fact]
    public async Task Reply_Should_AnswerTheRequest_When_TheReplyIsAValue()
    {
        // arrange
        var host = await StartHostAsync(ContractTopology.Conventions, static _ => { })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        host.Harness.On<ChargeCardRequest>().Reply(new ChargeCardResponse("charged"));

        // act
        var response = await RequestChargeAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(new ChargeCardResponse("charged"), response);
        Assert.Equal(
            [new ChargeCardRequest("o1")],
            host.Harness.Requested<ChargeCardRequest>().Select(r => r.Message));
        Assert.Equal([response], host.Harness.Replied().Select(r => r.Message));
        Assert.Empty(host.Harness.Consumed());
        host.Harness.Verify();
    }

    [Fact]
    public async Task Reply_Should_AnswerFromTheRequest_When_TheReplyIsAFunction()
    {
        // arrange
        var host = await StartHostAsync(ContractTopology.Conventions, static _ => { })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        host.Harness
            .On<ChargeCardRequest>()
            .Reply(request => new ChargeCardResponse($"charged {request.OrderId}"));

        // act
        var response = await RequestChargeAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(new ChargeCardResponse("charged o1"), response);
        Assert.Equal(
            [new ChargeCardRequest("o1")],
            host.Harness.Requested<ChargeCardRequest>().Select(r => r.Message));
        Assert.Equal([response], host.Harness.Replied().Select(r => r.Message));
        Assert.Empty(host.Harness.Consumed());
        host.Harness.Verify();
    }

    [Fact]
    public async Task Fail_Should_FailTheRequestOfTheCaller_When_TheRequestIsPlayed()
    {
        // arrange
        var host = await StartHostAsync(ContractTopology.Conventions, static _ => { })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        host.Harness.On<ChargeCardRequest>().Fail(new InvalidOperationException("down"));

        // act
        var error = await Record
            .ExceptionAsync(() => RequestChargeAsync(host, "o1"))
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.IsType<RemoteErrorException>(error);
        Assert.Single(host.Harness.Requested<ChargeCardRequest>());
        Assert.Empty(host.Harness.Failed());
        host.Harness.Verify();
    }

    [Fact]
    public async Task Fail_Should_MakeOneAttemptAndNoDeadLetter_When_TheMessageIsSent()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.AddDiagnosticEventListener(recorder);
                    builder.AddResilience(
                        policy => policy
                            .On<InvalidOperationException>()
                            .Retry(2, TimeSpan.Zero, RetryBackoffType.Constant));
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        host.Harness.On<OrderShipped>().Fail(new InvalidOperationException("down"));

        // act
        await host
            .RunAsync(bus => bus.SendAsync(new OrderShipped("o1"), TestToken))
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Single(recorder.Of(MessageDeliveryKind.AttemptStarted));
        Assert.Empty(recorder.Of(MessageDeliveryKind.DeadLettered));
        Assert.Empty(host.Harness.DeadLettered());
        Assert.Empty(host.Harness.Failed());
        host.Harness.Verify();
    }

    [Fact]
    public async Task Fail_Should_FailEveryRequest_When_MoreFailThanACircuitBreakerLetsThrough()
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder => builder.Services.AddSingleton<TimeProvider>(
                    new FakeTimeProvider(DateTimeOffset.UtcNow)))
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        host.Harness.On<ChargeCardRequest>().Fail(new InvalidOperationException("down"));
        var errors = new List<Exception?>();

        // act
        for (var i = 0; i < 2 * CircuitBreakerOptions.Defaults.MinimumThroughput; i++)
        {
            errors.Add(
                await Record
                    .ExceptionAsync(() => RequestChargeAsync(host, $"o{i}"))
                    .ConfigureAwait(false));
        }

        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.All(errors, error => Assert.IsType<RemoteErrorException>(error));
        host.Harness.Verify();
    }

    [Fact]
    public async Task Fail_Should_LeaveTheHostHandlerRunningOnce_When_TheEventIsPublished()
    {
        // arrange
        var gates = new Gates();
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.AddDiagnosticEventListener(recorder);
                    builder.AddEventHandler<BillingOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        host.Harness.On<OrderPlaced>().Fail(new InvalidOperationException("down"));

        // act
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(2, recorder.Of(MessageDeliveryKind.AttemptStarted).Count);
        Assert.Equal(["billed o1"], gates.Handled);
        Assert.Equal(
            [typeof(BillingOrderHandler)],
            host.Harness.Consumed().Select(c => c.Handler));
        Assert.Empty(host.Harness.Failed());
        host.Harness.Verify();
    }

    [Fact]
    public async Task NeverReply_Should_LetTheWaitReturn_When_TheRequestStaysOpen()
    {
        // arrange
        var host = await StartHostAsync(ContractTopology.Conventions, static _ => { })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        host.Harness.On<ChargeCardRequest>().NeverReply();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var request = RequestChargeAsync(host, "o1", cancellation.Token);

        // act
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.False(request.IsCompleted);
        Assert.Single(host.Harness.Requested<ChargeCardRequest>());
        Assert.Empty(host.Harness.Replied());
        await cancellation.CancelAsync().ConfigureAwait(false);
        await Assert
            .ThrowsAnyAsync<OperationCanceledException>(() => request)
            .ConfigureAwait(false);
    }

    [Fact]
    public async Task NeverReply_Should_ParkTheHandlerOfTheHost_When_TheClockIsATestClock()
    {
        // arrange
        var gates = new Gates();
        gates.Release("o1");
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.Services.AddSingleton<TimeProvider>(
                        new FakeTimeProvider(DateTimeOffset.UtcNow));
                    builder.AddEventHandler<ChargingOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        host.Harness.On<ChargeCardRequest>().NeverReply();
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);

        // act
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(["held o1"], gates.Handled);
        Assert.Single(host.Harness.Requested<ChargeCardRequest>());
        Assert.Empty(host.Harness.Consumed());
        host.Harness.Verify();
        await gates.CancelRequestsAsync().ConfigureAwait(false);
    }

    [Fact]
    public async Task NeverReply_Should_CountTheHandlerAsBusy_When_ItGivesUpOnTheReply()
    {
        // arrange
        var gates = new Gates();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.Services.AddSingleton<TimeProvider>(clock);
                    builder.AddEventHandler<GivingUpOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        host.Harness.On<ChargeCardRequest>().NeverReply();
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        clock.Advance(GivingUpOrderHandler.Timeout);
        var busy = Record.Exception(host.Harness.Verify);
        var wait = host.Harness.WaitUntilIdleAsync(TestToken);
        var completedWhileHeld = wait.IsCompleted;
        gates.Release("o1");
        await wait.ConfigureAwait(false);

        // assert
        Assert.Contains("GivingUpOrderHandler", busy?.Message);
        Assert.False(completedWhileHeld);
        Assert.Equal(["gave up o1"], gates.Handled);
        host.Harness.Verify();
    }

    [Fact]
    public async Task NeverReply_Should_CountTheHandlerAsBusy_When_ItsTokenIsBeingCancelled()
    {
        // arrange
        var gates = new Gates();
        gates.Release("o1");
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.Services.AddSingleton<TimeProvider>(
                        new FakeTimeProvider(DateTimeOffset.UtcNow));
                    builder.AddEventHandler<ChargingOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        host.Harness.On<ChargeCardRequest>().NeverReply();
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        Exception? busy = null;

        // Registered last, so it runs before the request of the handler hears of the cancel.
        using var registration = gates.RequestToken.Register(
            () => busy = Record.Exception(host.Harness.Verify));

        // act
        await gates.CancelRequestsAsync().ConfigureAwait(false);

        // assert
        Assert.Contains("ChargingOrderHandler", busy?.Message);
    }

    [Fact]
    public async Task Acknowledge_Should_CompleteTheRequest_When_ItDeclaresNoResponse()
    {
        // arrange
        var host = await StartHostAsync(ContractTopology.Conventions, static _ => { })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        host.Harness.On<CancelCardRequest>().Acknowledge();

        // act
        await host
            .RunAsync(
                async bus => await bus
                    .RequestAsync(new CancelCardRequest("o1"), TestToken)
                    .ConfigureAwait(false))
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Single(host.Harness.Requested<CancelCardRequest>());
        Assert.Empty(host.Harness.Replied());
        Assert.Empty(host.Harness.Consumed());
        host.Harness.Verify();
    }

    [Fact]
    public async Task Acknowledge_Should_Throw_When_TheRequestDeclaresAResponse()
    {
        // arrange
        var host = await StartHostAsync(ContractTopology.Conventions, static _ => { })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var on = host.Harness.On<ChargeCardRequest>();

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(() => on.Acknowledge());

        // assert
        Assert.Equal(
            "harness.On<HarnessContractTests.ChargeCardRequest>().Acknowledge() cannot answer "
            + "HarnessContractTests.ChargeCardRequest, which declares the response type "
            + "HarnessContractTests.ChargeCardResponse.\n"
            + "Answer it with harness.On<HarnessContractTests.ChargeCardRequest>().Reply(...).",
            error.Message);
    }

    [Fact]
    public async Task On_Should_NameTheHandler_When_TheHostHandlesTheRequest()
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(new Gates());
                    builder.AddRequestHandler<ChargeCardHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(
            host.Harness.On<ChargeCardRequest>);

        // assert
        Assert.Equal(
            "harness.On<HarnessContractTests.ChargeCardRequest>() cannot play "
            + "HarnessContractTests.ChargeCardRequest: the host handles it itself, with "
            + "ChargeCardHandler.\n"
            + "Assert on harness.Consumed<HarnessContractTests.ChargeCardRequest>() instead, or "
            + "leave the handler out of the host.",
            error.Message);
    }

    [Fact]
    public async Task On_Should_NameTheHandler_When_ASubscriberReadsTheQueueOfTheMessage()
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Host(info => info.ServiceName("orders"));
                    builder.Services.AddSingleton(new Gates());
                    builder.AddMessage<OrderShipped>(
                        message => message.Send(route => route.ToQueue("orders.order-shipped")));
                    builder.AddEventHandler<OrderShippedHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(
            host.Harness.On<OrderShipped>);

        // assert
        Assert.Equal(
            "harness.On<HarnessContractTests.OrderShipped>() cannot play "
            + "HarnessContractTests.OrderShipped: the host handles it itself, because its "
            + "receive endpoint 'orders.order-shipped' with OrderShippedHandler reads the queue "
            + "that HarnessContractTests.OrderShipped is sent to.\n"
            + "Assert on harness.Consumed<HarnessContractTests.OrderShipped>() instead, or send "
            + "HarnessContractTests.OrderShipped to a queue that the host does not read.",
            error.Message);
    }

    [Fact]
    public async Task On_Should_Throw_When_TheBusIsNotRunning()
    {
        // arrange
        var host = await CreateHostAsync(ContractTopology.Conventions, static _ => { })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(
            host.Harness.On<ChargeCardRequest>);

        // assert
        Assert.Equal(
            "harness.On<HarnessContractTests.ChargeCardRequest>() needs a running message bus.\n"
            + "Start the host before it, or await harness.StartAsync for a bare service "
            + "container.",
            error.Message);
    }

    [Fact]
    public async Task Reply_Should_ReplaceTheAnswer_When_CalledASecondTime()
    {
        // arrange
        var host = await StartHostAsync(ContractTopology.Conventions, static _ => { })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        host.Harness.On<ChargeCardRequest>().Reply(new ChargeCardResponse("first"));
        var first = await RequestChargeAsync(host, "o1").ConfigureAwait(false);

        // act
        host.Harness.On<ChargeCardRequest>().Reply(new ChargeCardResponse("second"));
        var second = await RequestChargeAsync(host, "o2").ConfigureAwait(false);

        // assert
        Assert.Equal(new ChargeCardResponse("first"), first);
        Assert.Equal(new ChargeCardResponse("second"), second);
    }

    [Fact]
    public async Task Reply_Should_AddOneEndpoint_When_TwoThreadsCallAtOnce()
    {
        // arrange
        var host = await StartHostAsync(ContractTopology.Conventions, static _ => { })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var on = host.Harness.On<ChargeCardRequest>();
        using var barrier = new Barrier(2);

        // act
        await Task
            .WhenAll(
                Array.ConvertAll(
                    ["first", "second"],
                    (string reply) => Task.Run(
                        () =>
                        {
                            barrier.SignalAndWait(TestToken);
                            on.Reply(new ChargeCardResponse(reply));
                        },
                        TestToken)))
            .ConfigureAwait(false);
        var response = await RequestChargeAsync(host, "o1").ConfigureAwait(false);

        // assert
        Assert.Contains(response.OrderId, (string[])["first", "second"]);
    }

    [Fact]
    public async Task Reply_Should_LeaveTheHarnessUsable_When_AFirstCallFails()
    {
        // arrange
        var convention = new ChargeEndpointConvention();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder => builder.AddConvention(convention))
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var on = host.Harness.On<ChargeCardRequest>();
        convention.Failure = new InvalidOperationException("broken");

        // act
        var error = Record.Exception(() => on.Reply(new ChargeCardResponse("first")));
        convention.Failure = null;
        on.Reply(new ChargeCardResponse("second"));
        var response = await RequestChargeAsync(host, "o1").ConfigureAwait(false);

        // assert
        Assert.Equal("broken", error?.Message);
        Assert.Equal(new ChargeCardResponse("second"), response);
    }

    [Fact]
    public async Task Reply_Should_NotReturnToTheContextOfTheCaller_When_ItAddsTheEndpoint()
    {
        // arrange
        var convention = new ChargeEndpointConvention();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder => builder.AddConvention(convention))
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var on = host.Harness.On<ChargeCardRequest>();
        var previous = SynchronizationContext.Current;
        var caller = new SynchronizationContext();

        // act
        SynchronizationContext.SetSynchronizationContext(caller);
        try
        {
            on.Reply(new ChargeCardResponse("charged"));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        // assert
        Assert.Equal([null], convention.Contexts);
    }

    [Fact]
    public async Task ResetAsync_Should_RemoveTheAnswer_When_ARequestWasPlayed()
    {
        // arrange
        var host = await StartOrdersHostAsync().ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        host.Harness.On<ChargeCardRequest>().Reply(new ChargeCardResponse("charged"));
        await RequestChargeAsync(host, "o1").ConfigureAwait(false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);

        // act
        await host.Harness.ResetAsync(TestToken).ConfigureAwait(false);
        var request = RequestChargeAsync(host, "o2", cancellation.Token);
        var error = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.WaitUntilIdleAsync(TestToken))
            .ConfigureAwait(false);

        // assert
        Assert.Equal(UnansweredOutsideAHandler, error.Message);
        await cancellation.CancelAsync().ConfigureAwait(false);
        await Assert
            .ThrowsAnyAsync<OperationCanceledException>(() => request)
            .ConfigureAwait(false);
    }

    [Fact]
    public async Task ResetAsync_Should_LeaveNoRequestForTheNextAnswer_When_NothingAnsweredIt()
    {
        // arrange
        var host = await StartOrdersHostAsync().ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        host.Harness.On<ChargeCardRequest>().NeverReply();
        await host.Harness.ResetAsync(TestToken).ConfigureAwait(false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var unanswered = RequestChargeAsync(host, "o1", cancellation.Token);
        await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.WaitUntilIdleAsync(TestToken))
            .ConfigureAwait(false);
        await cancellation.CancelAsync().ConfigureAwait(false);
        await Assert
            .ThrowsAnyAsync<OperationCanceledException>(() => unanswered)
            .ConfigureAwait(false);

        // act
        await host.Harness.ResetAsync(TestToken).ConfigureAwait(false);
        var received = new ConcurrentQueue<string>();
        host.Harness
            .On<ChargeCardRequest>()
            .Reply(
                request =>
                {
                    received.Enqueue(request.OrderId);
                    return new ChargeCardResponse("charged");
                });
        var response = await RequestChargeAsync(host, "o2").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(new ChargeCardResponse("charged"), response);
        Assert.Equal(["o2"], received);
        Assert.Single(host.Harness.Requested<ChargeCardRequest>());
        host.Harness.Verify();
    }

    public sealed record CancelCardRequest(string OrderId) : IEventRequest;

    // Cancels its charge after a timeout of its own, and is then held in its fallback.
    public sealed class GivingUpOrderHandler(Gates gates, IMessageBus bus, TimeProvider clock)
        : IEventHandler<OrderPlaced>
    {
        public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

        public async ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            using var timeout = new CancellationTokenSource(Timeout, clock);

            try
            {
                await bus
                    .RequestAsync(new ChargeCardRequest(message.OrderId), timeout.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                await gates
                    .HoldAsync(message.OrderId, $"gave up {message.OrderId}", cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    // One delivery at a time, so that a message that was left in a queue is handled first.
    private Task<HarnessHost> StartOrdersHostAsync()
        => StartHostAsync(
            ContractTopology.Conventions,
            builder =>
            {
                builder.Host(info => info.ServiceName("orders"));
                builder.AddConvention(new OneDeliveryAtATime());
            });

    private static async Task<ChargeCardResponse> RequestChargeAsync(
        HarnessHost host,
        string orderId,
        CancellationToken? cancellationToken = null)
    {
        ChargeCardResponse? response = null;
        await host
            .RunAsync(
                async bus => response = await bus
                    .RequestAsync(new ChargeCardRequest(orderId), cancellationToken ?? TestToken)
                    .ConfigureAwait(false))
            .ConfigureAwait(false);

        return response!;
    }

    // Sees the receive endpoint that is added to play the charge card request, and can fail it.
    private sealed class ChargeEndpointConvention : IReceiveEndpointConvention
    {
        public Exception? Failure { get; set; }

        public List<SynchronizationContext?> Contexts { get; } = [];

        public void Configure(
            IMessagingConfigurationContext context,
            ReceiveEndpointConfiguration configuration)
        {
            if (configuration.Name?.EndsWith("charge-card-request") is not true)
            {
                return;
            }

            Contexts.Add(SynchronizationContext.Current);

            if (Failure is { } failure)
            {
                throw failure;
            }
        }
    }
}
