using Microsoft.Extensions.DependencyInjection;
using Mocha.Testing;
using Xunit;

namespace Mocha.TestHelpers;

public abstract partial class HarnessContractTests
{
    [Fact]
    public async Task WaitUntilIdleAsync_Should_LeaveTheOtherHostIdle_When_OneHostIsBusy()
    {
        // arrange
        var gates = new Gates();
        var orders = await StartServiceAsync("orders", gates).ConfigureAwait(false);
        await using var ordersDisposal = orders.ConfigureAwait(false);
        var payments = await StartServiceAsync("payments", gates).ConfigureAwait(false);
        await using var paymentsDisposal = payments.ConfigureAwait(false);

        // act
        await PublishOrderAsync(orders, "o1").ConfigureAwait(false);
        await gates.Started("o1").WaitAsync(TestToken).ConfigureAwait(false);
        var other = payments.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.True(other.IsCompletedSuccessfully);
        Assert.Equal("Nothing was recorded.", payments.Harness.ToString());
        gates.Release("o1");
        await orders.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_WaitForTheSecondHost_When_ItsHandlerIsHeld()
    {
        // arrange
        var gates = new Gates();
        var orders = await StartServiceAsync("orders", gates).ConfigureAwait(false);
        await using var ordersDisposal = orders.ConfigureAwait(false);
        var payments = await StartServiceAsync("payments", gates).ConfigureAwait(false);
        await using var paymentsDisposal = payments.ConfigureAwait(false);
        await PublishOrderAsync(payments, "o1").ConfigureAwait(false);
        await gates.Started("o1").WaitAsync(TestToken).ConfigureAwait(false);

        // act
        var wait = MessageBusTestHarness.WaitUntilIdleAsync(
            [orders.Harness, payments.Harness],
            TestToken);
        var completedWhileHeld = wait.IsCompleted;
        gates.Release("o1");
        await wait.ConfigureAwait(false);

        // assert
        Assert.False(completedWhileHeld);
        Assert.Single(payments.Harness.Consumed<OrderPlaced>());
        Assert.Empty(orders.Harness.Consumed<OrderPlaced>());
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_NameTheBusyHost_When_AJointWaitIsCancelled()
    {
        // arrange
        var gates = new Gates();
        var orders = await StartServiceAsync("orders", gates).ConfigureAwait(false);
        await using var ordersDisposal = orders.ConfigureAwait(false);
        var payments = await StartServiceAsync("payments", gates).ConfigureAwait(false);
        await using var paymentsDisposal = payments.ConfigureAwait(false);
        await PublishOrderAsync(payments, "o1").ConfigureAwait(false);
        await gates.Started("o1").WaitAsync(TestToken).ConfigureAwait(false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var wait = MessageBusTestHarness.WaitUntilIdleAsync(
            [orders.Harness, payments.Harness],
            cancellation.Token);

        // act
        await cancellation.CancelAsync().ConfigureAwait(false);
        var error = await Assert
            .ThrowsAsync<OperationCanceledException>(() => wait)
            .ConfigureAwait(false);

        // assert
        Assert.Equal(
            "The wait was cancelled while the host was still busy.\n\n"
            + "  [payments] HarnessContractTests.OrderPlaced  published outside a handler\n"
            + "  └─ HeldOrderHandler  running for <time> s, attempt 1",
            RunningTime().Replace(error.Message, "<time> s"));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        gates.Release("o1");
        await payments.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
    }

    private Task<HarnessHost> StartServiceAsync(string name, Gates gates)
        => StartHostAsync(
            ContractTopology.Conventions,
            builder =>
            {
                builder.Host(info => info.ServiceName(name));
                builder.Services.AddSingleton(gates);
                builder.AddEventHandler<HeldOrderHandler>();
            });
}
