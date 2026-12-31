using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Mocha.TestHelpers;

public abstract partial class HarnessContractTests
{
    [Fact]
    public async Task ToString_Should_GiveTheSameText_When_TheScenarioRunsOnThisTransport()
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.UnconsumedErrorQueue,
                builder =>
                {
                    builder.Services.AddSingleton(new Gates());
                    builder.Services.AddSingleton<CallCounter>();
                    builder.AddResilience(
                        policy => policy
                            .On<InvalidOperationException>()
                            .Retry(1, TimeSpan.Zero, RetryBackoffType.Constant));
                    builder.AddEventHandler<InvoiceOrderHandler>();
                    builder.AddEventHandler<ShippingOrderHandler>();
                    builder.AddEventHandler<TransportContractTests.FailingOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        host.Services.GetRequiredService<Gates>().Release("o1");

        // act
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await PublishCreatedOrderAsync(host, "o2").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(
            "HarnessContractTests.OrderPlaced  published\n"
            + "  {\"OrderId\":\"o1\"}\n"
            + "├─ InvoiceOrderHandler  failed, attempt 1\n"
            + "│    System.InvalidOperationException: No address.\n"
            + "├─ InvoiceOrderHandler  consumed, attempt 2\n"
            + "└─ ShippingOrderHandler  consumed, attempt 1\n"
            + "   └─ HarnessContractTests.OrderShipped  published\n"
            + "        {\"OrderId\":\"o1\"}\n"
            + "OrderCreated  published\n"
            + "  {\"OrderId\":\"o2\"}\n"
            + "├─ FailingOrderHandler  failed, attempt 1\n"
            + "│    System.InvalidOperationException: The contract handler failed.\n"
            + "├─ FailingOrderHandler  failed, attempt 2\n"
            + "│    System.InvalidOperationException: The contract handler failed.\n"
            + "└─ moved to the error queue",
            host.Harness.ToString());
    }

    [Fact]
    public async Task ToString_Should_GiveTheSameText_When_SiblingHandlersEndInAnotherOrder()
    {
        // arrange
        const string expected =
            "HarnessContractTests.OrderPlaced  published\n"
            + "  {\"OrderId\":\"o1\"}\n"
            + "├─ FirstHeldHandler  consumed, attempt 1\n"
            + "└─ SecondHeldHandler  consumed, attempt 1";

        // act
        var firstEndsFirst = await RunSiblingsAsync("first", "second").ConfigureAwait(false);
        var secondEndsFirst = await RunSiblingsAsync("second", "first").ConfigureAwait(false);

        // assert
        Assert.Equal(expected, firstEndsFirst);
        Assert.Equal(expected, secondEndsFirst);
    }

    private async Task<string> RunSiblingsAsync(string endsFirst, string endsLast)
    {
        var gates = new Gates();
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.AddDiagnosticEventListener(recorder);
                    builder.AddEventHandler<FirstHeldHandler>();
                    builder.AddEventHandler<SecondHeldHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await gates.Started("first").WaitAsync(TestToken).ConfigureAwait(false);
        await gates.Started("second").WaitAsync(TestToken).ConfigureAwait(false);

        gates.Release(endsFirst);
        await recorder
            .WaitAsync(MessageDeliveryKind.AttemptSucceeded, 1, TestToken)
            .ConfigureAwait(false);
        gates.Release(endsLast);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        return host.Harness.ToString();
    }

    /// <summary>
    /// Counts the calls of a handler across its attempts.
    /// </summary>
    public sealed class CallCounter
    {
        private int _calls;

        public int Next() => Interlocked.Increment(ref _calls);
    }

    public sealed class InvoiceOrderHandler(CallCounter calls) : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
            => calls.Next() == 1
                ? throw new InvalidOperationException("No address.")
                : default;
    }

    public sealed class FirstHeldHandler(Gates gates) : IEventHandler<OrderPlaced>
    {
        public async ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
            => await gates
                .HoldAsync("first", "first", cancellationToken)
                .ConfigureAwait(false);
    }

    public sealed class SecondHeldHandler(Gates gates) : IEventHandler<OrderPlaced>
    {
        public async ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
            => await gates
                .HoldAsync("second", "second", cancellationToken)
                .ConfigureAwait(false);
    }
}
