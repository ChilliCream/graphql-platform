using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;
using Mocha.Testing;
using Xunit;

namespace Mocha.TestHelpers;

public abstract partial class HarnessContractTests
{
    private const string UnknownMessageType = "urn:message:unknown";

    [Fact]
    public async Task Skipped_Should_HoldOneEntry_When_TheQueueHasNoHandlerForTheMessage()
    {
        // arrange
        var host = await StartShippingHostAsync().ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await SendToShippingAsync(host, new OrderPlaced("o1")).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(
            new OrderPlaced("o1"),
            Assert.Single(host.Harness.Skipped<OrderPlaced>()).Message);
        Assert.Equal([new OrderPlaced("o1")], host.Harness.Skipped().Select(s => s.Message));
        Assert.Equal(
            (0, 0, 0),
            (
                host.Harness.Consumed().Count,
                host.Harness.Failed().Count,
                host.Harness.DeadLettered().Count
            ));
    }

    [Theory]
    [InlineData(ContractTopology.UnhandledMessage)]
    [InlineData(ContractTopology.UnconsumedErrorQueue)]
    [InlineData(ContractTopology.NoErrorQueue)]
    public async Task Skipped_Should_HoldOneEntry_When_TheQueueHasASideQueueOrNone(
        ContractTopology topology)
    {
        // arrange
        var host = await StartHostAsync(
                topology,
                builder =>
                {
                    if (topology == ContractTopology.UnhandledMessage)
                    {
                        builder.AddEventHandler<TransportContractTests.FirstOrderHandler>();
                    }
                    else
                    {
                        builder.AddEventHandler<TransportContractTests.FailingOrderHandler>();
                    }
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var queue = topology == ContractTopology.UnhandledMessage
            ? QueueOf<TransportContractTests.FirstOrderHandler>(host)
            : QueueOf<TransportContractTests.FailingOrderHandler>(host);

        // act
        await host
            .RunAsync(
                bus => bus.SendAsync(
                    new ProcessPayment { OrderId = "o1", Amount = 1 },
                    new SendOptions { Endpoint = queue },
                    TestToken))
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal("o1", Assert.Single(host.Harness.Skipped<ProcessPayment>()).Message.OrderId);
        Assert.Empty(host.Harness.Failed());
        Assert.Empty(host.Harness.DeadLettered());
    }

    [Fact]
    public async Task Skipped_Should_HoldTheOtherDelivery_When_OnlyOneQueueHasAHandler()
    {
        // arrange
        var host = await StartUnhandledSubscriptionHostAsync().ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await PublishCreatedOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        var consumed = Assert.Single(host.Harness.Consumed<OrderCreated>());
        var skipped = Assert.Single(host.Harness.Skipped<OrderCreated>());
        Assert.Equal(consumed.Envelope.MessageId, skipped.Envelope.MessageId);
        Assert.Equal(typeof(TransportContractTests.FirstOrderHandler), consumed.Handler);
    }

    [Fact]
    public async Task Skipped_Should_MatchByAssignability_When_ReadAsABaseTypeOrAnInterface()
    {
        // arrange
        var host = await StartShippingHostAsync().ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await SendToShippingAsync(host, new OrderCancelled("o1")).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(
            [new OrderCancelled("o1")],
            host.Harness.Skipped<OrderEvent>().Select(s => s.Message));
        Assert.Equal(
            ["o1"],
            host.Harness.Skipped<IAuditedEvent>().Select(s => s.Message.OrderId));
        Assert.Empty(host.Harness.Skipped<OrderReturned>());
    }

    [Fact]
    public async Task Skipped_Should_HoldTheEnvelopeUntyped_When_TheMessageTypeIsUnknown()
    {
        // arrange
        var host = await StartShippingHostAsync(UseUnknownMessageType).ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await SendToShippingAsync(host, new OrderPlaced("o1")).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        var skipped = Assert.Single(host.Harness.Skipped());
        Assert.Same(skipped.Envelope, skipped.Message);
        Assert.Equal(UnknownMessageType, skipped.Envelope.MessageType);
        Assert.Empty(host.Harness.Skipped<OrderPlaced>());
        Assert.Empty(host.Harness.Skipped<object>());
    }

    [Fact]
    public async Task Skipped_Should_BeEmpty_When_AHandlerTookTheMessage()
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.AddEventHandler<ShipOrderHandler>();
                    builder.AddEventHandler<FailingCancelledOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await host
            .RunAsync(
                async bus =>
                {
                    await bus.PublishAsync(new ShipOrder("o1"), TestToken).ConfigureAwait(false);
                    await bus
                        .PublishAsync(new OrderCancelled("o2"), TestToken)
                        .ConfigureAwait(false);
                })
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Single(host.Harness.Consumed<ShipOrder>());
        Assert.Single(host.Harness.Failed<OrderCancelled>());
        Assert.Empty(host.Harness.Skipped());
    }

    [Fact]
    public async Task Skipped_Should_BeEmpty_When_TheHarnessPlayedTheMessage()
    {
        // arrange
        var host = await StartHostAsync(ContractTopology.Conventions, static _ => { })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        host.Harness.On<ShipOrder>().Fail(new InvalidOperationException("down"));

        // act
        await host
            .RunAsync(bus => bus.SendAsync(new ShipOrder("o1"), TestToken))
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Single(host.Harness.Sent<ShipOrder>());
        Assert.Empty(host.Harness.Skipped());
    }

    [Fact]
    public async Task Skipped_Should_BeEmpty_When_NothingInTheHostConsumesTheQueue()
    {
        // arrange
        var host = await StartHostAsync(ContractTopology.UnconsumedQueue, static _ => { })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await host
            .RunAsync(
                bus => bus.SendAsync(
                    new ProcessPayment { OrderId = "o1", Amount = 1 },
                    TestToken))
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Single(host.Harness.Sent<ProcessPayment>());
        Assert.Empty(host.Harness.Skipped());
    }

    [Theory]
    [InlineData("Skipped<OrderPlaced>", "Skipped<HarnessContractTests.OrderPlaced>")]
    [InlineData("Skipped", "Skipped")]
    public async Task Skipped_Should_Throw_When_TheHostIsBusy(string read, string call)
    {
        // arrange
        var gates = new Gates();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.AddEventHandler<HeldOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await gates.Started("o1").WaitAsync(TestToken).ConfigureAwait(false);

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(
            () => Read(host.Harness, read));

        // assert
        Assert.Equal(
            $"harness.{call}() was read while the host was still busy.\n"
            + "Await harness.WaitUntilIdleAsync first.\n\n"
            + "  HarnessContractTests.OrderPlaced  published outside a handler\n"
            + "  └─ HeldOrderHandler  running for <time> s, attempt 1",
            RunningTime().Replace(error.Message, "<time> s"));
        gates.Release("o1");
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
    }

    [Fact]
    public async Task ResetAsync_Should_ClearTheSkippedList_When_AMessageWasSkipped()
    {
        // arrange
        var host = await StartShippingHostAsync().ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await SendToShippingAsync(host, new OrderPlaced("o1")).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        Assert.Single(host.Harness.Skipped());

        // act
        await host.Harness.ResetAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Empty(host.Harness.Skipped());
    }

    /// <summary>
    /// Starts a host whose only queue takes <see cref="ShipOrder"/>.
    /// </summary>
    private Task<HarnessHost> StartShippingHostAsync(
        Action<IMessageBusHostBuilder>? configure = null)
        => StartHostAsync(
            ContractTopology.Conventions,
            builder =>
            {
                configure?.Invoke(builder);
                builder.AddEventHandler<ShipOrderHandler>();
            });

    private Task<HarnessHost> StartUnhandledSubscriptionHostAsync()
        => StartHostAsync(
            ContractTopology.UnhandledSubscription,
            builder =>
            {
                builder.AddEventHandler<TransportContractTests.FirstOrderHandler>();
                builder.AddRequestHandler<TransportContractTests.PaymentHandler>();
            });

    private static Task SendToShippingAsync<T>(HarnessHost host, T message)
        where T : notnull
        => host.RunAsync(
            bus => bus.SendAsync(
                message,
                new SendOptions { Endpoint = QueueOf<ShipOrderHandler>(host) },
                TestToken));

    private static Uri QueueOf<THandler>(HarnessHost host)
    {
        var runtime = host.Services.GetRequiredService<IMessagingRuntime>();

        return runtime
            .Transports
            .Single()
            .ReceiveEndpoints
            .Single(
                e => runtime.Router
                    .GetInboundByEndpoint(e)
                    .Any(r => r.Consumer?.Identity == typeof(THandler)))
            .Source
            .Address;
    }

    private static void UseUnknownMessageType(IMessageBusHostBuilder builder)
        => builder.UseDispatch(
            new DispatchMiddlewareConfiguration(
                static (_, next) => context =>
                {
                    context.Envelope = new MessageEnvelope(context.Envelope!)
                    {
                        MessageType = UnknownMessageType,
                        EnclosedMessageTypes = []
                    };
                    return next(context);
                },
                "UnknownMessageType"),
            after: "Serialization");
}
