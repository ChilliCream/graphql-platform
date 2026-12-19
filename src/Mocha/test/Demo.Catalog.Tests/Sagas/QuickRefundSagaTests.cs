using Demo.Catalog.Sagas;
using Demo.Contracts.Commands;
using Demo.Contracts.Saga;
using Mocha.Testing;

namespace Demo.Catalog.Tests.Sagas;

public sealed class QuickRefundSagaTests
{
    private static readonly Guid s_orderId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid s_refundId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private const decimal Amount = 49.99m;
    private const string CustomerId = "CUST-001";
    private const string Reason = "Item not as described";

    private static RequestQuickRefundRequest CreateRequest()
        => new()
        {
            OrderId = s_orderId,
            Amount = Amount,
            CustomerId = CustomerId,
            Reason = Reason
        };

    private static ProcessRefundResponse CreateSuccessResponse()
        => new()
        {
            RefundId = s_refundId,
            OrderId = s_orderId,
            Amount = Amount,
            Success = true,
            ProcessedAt = DateTimeOffset.UtcNow
        };

    private static ProcessRefundResponse CreateFailureResponse()
        => new()
        {
            RefundId = Guid.Empty,
            OrderId = s_orderId,
            Amount = 0,
            Success = false,
            FailureReason = "Insufficient funds",
            ProcessedAt = DateTimeOffset.UtcNow
        };

    [Fact]
    public async Task Should_TransitionToAwaitingRefund_And_SendProcessRefund_When_RequestReceived()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new QuickRefundSaga());

        // act
        await tester.ExecuteAsync(CreateRequest(), ct);

        // assert
        tester.ExpectState("AwaitingRefund");
        var command = tester.ExpectSentMessage<ProcessRefundCommand>();
        Assert.Equal(s_orderId, command.OrderId);
        Assert.Equal(Amount, command.Amount);
        Assert.Equal(Reason, command.Reason);
        Assert.Equal(CustomerId, command.CustomerId);
    }

    [Fact]
    public async Task Should_SetRefundId_And_Respond_When_RefundSucceeds()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new QuickRefundSaga());
        await tester.ExecuteAsync(CreateRequest(), ct);

        // act
        await tester.ExecuteAsync(CreateSuccessResponse(), ct);

        // assert
        tester.ExpectCompleted();
        var response = tester.ExpectReplyMessage<QuickRefundResponse>();
        Assert.True(response.Success);
        Assert.Equal(s_refundId, response.RefundId);
        Assert.Equal(Amount, response.RefundedAmount);
        Assert.Equal(s_orderId, response.OrderId);
    }

    [Fact]
    public async Task Should_SetFailureReason_And_Respond_When_RefundFails()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new QuickRefundSaga());
        await tester.ExecuteAsync(CreateRequest(), ct);

        // act
        await tester.ExecuteAsync(CreateFailureResponse(), ct);

        // assert
        tester.ExpectCompleted();
        var response = tester.ExpectReplyMessage<QuickRefundResponse>();
        Assert.False(response.Success);
        Assert.Equal("Insufficient funds", response.FailureReason);
        Assert.Null(response.RefundId);
        Assert.Equal(s_orderId, response.OrderId);
    }

    [Fact]
    public async Task Should_PopulateStateFromRequest_When_StateFactoryCreates()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new QuickRefundSaga());

        // act
        await tester.ExecuteAsync(CreateRequest(), ct);

        // assert
        var state = tester.State!;
        Assert.Equal(s_orderId, state.OrderId);
        Assert.Equal(Amount, state.Amount);
        Assert.Equal(CustomerId, state.CustomerId);
        Assert.Equal(Reason, state.Reason);
    }

    [Fact]
    public async Task Should_SetSagaHeaders_InSendOptions_When_SendingCommand()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new QuickRefundSaga());

        // act
        await tester.ExecuteAsync(CreateRequest(), ct);

        // assert
        var options = tester.ExpectSendOptions(tester.ExpectSentMessage<ProcessRefundCommand>());
        Assert.NotNull(options.Headers);
    }
}
