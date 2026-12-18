using Demo.Catalog.Sagas;
using Demo.Contracts.Commands;
using Demo.Contracts.Events;
using Mocha.Testing;

namespace Demo.Catalog.Tests.Sagas;

public sealed class ReturnProcessingSagaTests
{
    private static readonly Guid s_orderId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid s_productId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid s_returnId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid s_refundId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private const int Quantity = 2;
    private const decimal Amount = 99.99m;
    private const string CustomerId = "CUST-002";
    private const string Reason = "Defective product";
    private const string TrackingNumber = "TRK-12345";

    private static ReturnPackageReceivedEvent CreatePackageReceivedEvent()
        => new()
        {
            ReturnId = s_returnId,
            OrderId = s_orderId,
            TrackingNumber = TrackingNumber,
            ReceivedAt = DateTimeOffset.UtcNow,
            ProductId = s_productId,
            Quantity = Quantity,
            Amount = Amount,
            CustomerId = CustomerId,
            Reason = Reason
        };

    private static InspectReturnResponse CreateInspectionResponse(InspectionResult result = InspectionResult.Passed)
        => new()
        {
            OrderId = s_orderId,
            ProductId = s_productId,
            ReturnId = s_returnId,
            Passed = result == InspectionResult.Passed,
            Result = result,
            InspectedAt = DateTimeOffset.UtcNow
        };

    private static RestockInventoryResponse CreateRestockResponse()
        => new()
        {
            OrderId = s_orderId,
            ProductId = s_productId,
            QuantityRestocked = Quantity,
            NewStockLevel = 50,
            Success = true,
            RestockedAt = DateTimeOffset.UtcNow
        };

    private static ProcessRefundResponse CreateRefundSuccessResponse()
        => new()
        {
            RefundId = s_refundId,
            OrderId = s_orderId,
            Amount = Amount,
            Success = true,
            ProcessedAt = DateTimeOffset.UtcNow
        };

    private static ProcessRefundResponse CreateRefundFailureResponse()
        => new()
        {
            RefundId = Guid.Empty,
            OrderId = s_orderId,
            Amount = 0,
            Success = false,
            FailureReason = "Payment gateway unavailable",
            ProcessedAt = DateTimeOffset.UtcNow
        };

    [Fact]
    public async Task Should_TransitionToAwaitingInspection_And_SendInspectCommand_When_PackageReceived()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new ReturnProcessingSaga());

        // act
        await tester.ExecuteAsync(CreatePackageReceivedEvent(), ct);

        // assert
        tester.ExpectState("AwaitingInspection");
        var command = tester.ExpectSentMessage<InspectReturnCommand>();
        Assert.Equal(s_orderId, command.OrderId);
        Assert.Equal(s_productId, command.ProductId);
        Assert.Equal(Quantity, command.Quantity);
        Assert.Equal(s_returnId, command.ReturnId);
    }

    [Fact]
    public async Task Should_SendRestockAndRefund_When_InspectionCompletes()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new ReturnProcessingSaga());
        await tester.ExecuteAsync(CreatePackageReceivedEvent(), ct);

        // act
        await tester.ExecuteAsync(CreateInspectionResponse(), ct);

        // assert
        tester.ExpectState("AwaitingBothReplies");
        var restock = tester.ExpectSentMessage<RestockInventoryCommand>();
        var refund = tester.ExpectSentMessage<ProcessRefundCommand>();
        Assert.Equal(
            (s_orderId, s_productId, Quantity, s_returnId),
            (restock.OrderId, restock.ProductId, restock.Quantity, restock.ReturnId));
        Assert.Equal(
            (s_orderId, Amount, CustomerId),
            (refund.OrderId, refund.Amount, refund.CustomerId));
    }

    [Theory]
    [InlineData(true, "RestockDoneAwaitingRefund")]
    [InlineData(false, "RefundDoneAwaitingRestock")]
    public async Task ReplyToAsync_Should_Complete_When_BothCommandsHaveReplied(
        bool restockFirst,
        string intermediateState)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var saga = SagaTester.Create(new ReturnProcessingSaga());
        var received = await saga.DeliverAsync(CreatePackageReceivedEvent(), new MessageInput(), ct);
        var inspection = Assert.Single(received.Sends<InspectReturnCommand>());
        var inspected = await saga.ReplyToAsync(inspection, CreateInspectionResponse(), ct);
        var refund = Assert.Single(inspected.Sends<ProcessRefundCommand>());
        var restock = Assert.Single(inspected.Sends<RestockInventoryCommand>());

        // act
        var first = restockFirst
            ? await saga.ReplyToAsync(restock, CreateRestockResponse(), ct)
            : await saga.ReplyToAsync(refund, CreateRefundSuccessResponse(), ct);
        var second = restockFirst
            ? await saga.ReplyToAsync(refund, CreateRefundSuccessResponse(), ct)
            : await saga.ReplyToAsync(restock, CreateRestockResponse(), ct);

        // assert
        Assert.Equal(s_orderId, refund.Message.OrderId);
        Assert.Equal(intermediateState, first.State?.State);
        Assert.Equal("Completed", second.State?.State);
        Assert.True(second.Removed);
    }

    [Fact]
    public async Task Should_PopulateStateFromEvent_When_StateFactoryCreates()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new ReturnProcessingSaga());

        // act
        await tester.ExecuteAsync(CreatePackageReceivedEvent(), ct);

        // assert
        var state = tester.State!;
        Assert.Equal(s_orderId, state.OrderId);
        Assert.Equal(s_productId, state.ProductId);
        Assert.Equal(Quantity, state.Quantity);
        Assert.Equal(s_returnId, state.ReturnId);
        Assert.Equal(TrackingNumber, state.ReturnTrackingNumber);
        Assert.Equal(CustomerId, state.CustomerId);
        Assert.Equal(Amount, state.Amount);
        Assert.Equal(Reason, state.Reason);
    }

    [Fact]
    public async Task Should_SetFailureReason_When_RefundFails_DuringParallelPhase()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new ReturnProcessingSaga());
        await tester.ExecuteAsync(CreatePackageReceivedEvent(), ct);
        await tester.ExecuteAsync(CreateInspectionResponse(), ct);

        // act
        await tester.ExecuteAsync(CreateRefundFailureResponse(), ct);

        // assert
        var state = tester.ExpectState("RefundDoneAwaitingRestock");
        Assert.Equal("Payment gateway unavailable", state.FailureReason);
    }

    [Fact]
    public async Task Should_StoreInspectionResult_When_InspectionResponds()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new ReturnProcessingSaga());
        await tester.ExecuteAsync(CreatePackageReceivedEvent(), ct);

        // act
        await tester.ExecuteAsync(CreateInspectionResponse(InspectionResult.Defective), ct);

        // assert
        Assert.Equal(InspectionResult.Defective, tester.State!.InspectionResult);
    }
}
