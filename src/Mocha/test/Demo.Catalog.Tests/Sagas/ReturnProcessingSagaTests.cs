using Demo.Catalog.Sagas;
using Demo.Contracts.Commands;
using Demo.Contracts.Events;
using Microsoft.Extensions.DependencyInjection;
using Mocha;
using Mocha.Sagas;
using Mocha.Testing;
using Mocha.Transport.InMemory;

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
    public async Task PublishAsync_Should_WaitForTheInspection_When_ThePackageIsReceived()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var provider = await StartAsync(ct);
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        harness.On<InspectReturnCommand>().NeverReply();
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(CreatePackageReceivedEvent(), ct);
        await harness.WaitUntilIdleAsync(ct);

        // assert
        var step = Assert.Single(harness.Transitioned<RefundSagaState>());
        Assert.Equal((StateNames.Initial, "AwaitingInspection"), (step.From, step.To));
        Assert.Equivalent(
            CreateExpectedState("AwaitingInspection", step.State),
            step.State,
            strict: true);
        var command = Assert.Single(harness.Requested<InspectReturnCommand>()).Message;
        Assert.Equivalent(
            new InspectReturnCommand
            {
                OrderId = s_orderId,
                ProductId = s_productId,
                Quantity = Quantity,
                ReturnId = s_returnId
            },
            command,
            strict: true);
        harness.Verify();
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
    public async Task PublishAsync_Should_KeepWaitingForTheRestock_When_TheRefundFails()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var provider = await StartAsync(ct);
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        harness.On<InspectReturnCommand>().Reply(CreateInspectionResponse());
        harness.On<RestockInventoryCommand>().NeverReply();
        harness.On<ProcessRefundCommand>().Reply(CreateRefundFailureResponse());
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(CreatePackageReceivedEvent(), ct);
        await harness.WaitUntilIdleAsync(ct);

        // assert
        Assert.Equal(
            [
                typeof(InspectReturnCommand),
                typeof(RestockInventoryCommand),
                typeof(ProcessRefundCommand)
            ],
            harness.Requested().Select(x => x.Message.GetType()));
        var steps = harness.Transitioned<RefundSagaState>();
        Assert.Equal(
            ["AwaitingInspection", "AwaitingBothReplies", "RefundDoneAwaitingRestock"],
            steps.Select(x => x.To));
        var state = steps[^1].State;
        var expected = CreateExpectedState("RefundDoneAwaitingRestock", state);
        expected.InspectionResult = InspectionResult.Passed;
        expected.FailureReason = "Payment gateway unavailable";
        Assert.Equivalent(expected, state, strict: true);
        harness.Verify();
    }

    [Fact]
    public async Task PublishAsync_Should_RestockAndRefund_When_TheInspectionFindsADefect()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var provider = await StartAsync(ct);
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        harness.On<InspectReturnCommand>()
            .Reply(CreateInspectionResponse(InspectionResult.Defective));
        harness.On<RestockInventoryCommand>().NeverReply();
        harness.On<ProcessRefundCommand>().NeverReply();
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(CreatePackageReceivedEvent(), ct);
        await harness.WaitUntilIdleAsync(ct);

        // assert
        var restock = Assert.Single(harness.Requested<RestockInventoryCommand>()).Message;
        Assert.Equivalent(
            new RestockInventoryCommand
            {
                OrderId = s_orderId,
                ProductId = s_productId,
                Quantity = Quantity,
                ReturnId = s_returnId
            },
            restock,
            strict: true);
        var refund = Assert.Single(harness.Requested<ProcessRefundCommand>()).Message;
        Assert.Equivalent(
            new ProcessRefundCommand
            {
                OrderId = s_orderId,
                Amount = Amount,
                Reason = Reason,
                CustomerId = CustomerId
            },
            refund,
            strict: true);
        var state = harness.Transitioned<RefundSagaState>()[^1].State;
        var expected = CreateExpectedState("AwaitingBothReplies", state);
        expected.InspectionResult = InspectionResult.Defective;
        Assert.Equivalent(expected, state, strict: true);
        harness.Verify();
    }

    // The ID and the metadata are the saga's own bookkeeping, so they come from the actual state.
    private static RefundSagaState CreateExpectedState(string state, RefundSagaState actual)
        => new()
        {
            Id = actual.Id,
            Metadata = actual.Metadata,
            State = state,
            OrderId = s_orderId,
            Amount = Amount,
            CustomerId = CustomerId,
            Reason = Reason,
            ProductId = s_productId,
            Quantity = Quantity,
            ReturnId = s_returnId,
            ReturnTrackingNumber = TrackingNumber
        };

    private static async Task<ServiceProvider> StartAsync(CancellationToken cancellationToken)
    {
        var services = new ServiceCollection();
        services
            .AddMessageBus()
            .AddSaga<ReturnProcessingSaga>()
            .AddInMemory();
        services.AddInMemorySagas();
        services.AddMessageBusTestHarness();

        var provider = services.BuildServiceProvider(validateScopes: true);
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await harness.StartAsync(cancellationToken);
        return provider;
    }
}
