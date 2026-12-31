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
