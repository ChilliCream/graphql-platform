using Microsoft.Extensions.DependencyInjection;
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

    public sealed record CancelCardRequest(string OrderId) : IEventRequest;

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
}
