using Demo.Catalog.Sagas;
using Demo.Contracts.Commands;
using Demo.Contracts.Saga;
using Microsoft.Extensions.DependencyInjection;
using Mocha;
using Mocha.Sagas;
using Mocha.Testing;
using Mocha.Transport.InMemory;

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
    public async Task RequestAsync_Should_ReturnTheRefund_When_TheRefundSucceeds()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var provider = await StartAsync(ct);
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        harness.On<ProcessRefundCommand>().Reply(CreateSuccessResponse());
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var response = await bus.RequestAsync(CreateRequest(), ct);
        await harness.WaitUntilIdleAsync(ct);

        // assert
        Assert.Equivalent(
            new QuickRefundResponse
            {
                OrderId = s_orderId,
                Success = true,
                RefundId = s_refundId,
                RefundedAmount = Amount,
                CompletedAt = response.CompletedAt
            },
            response,
            strict: true);
        var command = Assert.Single(harness.Requested<ProcessRefundCommand>()).Message;
        Assert.Equivalent(
            new ProcessRefundCommand
            {
                OrderId = s_orderId,
                Amount = Amount,
                Reason = Reason,
                CustomerId = CustomerId
            },
            command,
            strict: true);
        var steps = harness.Transitioned<RefundSagaState>();
        Assert.Equal(["AwaitingRefund", "Completed"], steps.Select(x => x.To));
        var state = steps[0].State;
        Assert.Equivalent(
            new RefundSagaState
            {
                // The saga chooses the ID and keeps the reply address in the metadata.
                Id = state.Id,
                Metadata = state.Metadata,
                State = "AwaitingRefund",
                OrderId = s_orderId,
                Amount = Amount,
                CustomerId = CustomerId,
                Reason = Reason
            },
            state,
            strict: true);
        harness.Verify();
    }

    [Fact]
    public async Task RequestAsync_Should_ReturnTheFailure_When_TheRefundFails()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var provider = await StartAsync(ct);
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        harness.On<ProcessRefundCommand>().Reply(CreateFailureResponse());
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var response = await bus.RequestAsync(CreateRequest(), ct);
        await harness.WaitUntilIdleAsync(ct);

        // assert
        Assert.Equivalent(
            new QuickRefundResponse
            {
                OrderId = s_orderId,
                Success = false,
                FailureReason = "Insufficient funds",
                CompletedAt = response.CompletedAt
            },
            response,
            strict: true);
        Assert.Single(harness.Requested<ProcessRefundCommand>());
        Assert.Equal(
            ["AwaitingRefund", "Completed"],
            harness.Transitioned<RefundSagaState>().Select(x => x.To));
        Assert.Equal(0, provider.GetRequiredService<InMemorySagaStateStorage>().Count);
        harness.Verify();
    }

    private static async Task<ServiceProvider> StartAsync(CancellationToken cancellationToken)
    {
        var services = new ServiceCollection();
        services
            .AddMessageBus()
            .AddSaga<QuickRefundSaga>()
            .AddInMemory();
        services.AddInMemorySagas();
        services.AddMessageBusTestHarness();

        var provider = services.BuildServiceProvider(validateScopes: true);
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await harness.StartAsync(cancellationToken);
        return provider;
    }
}
