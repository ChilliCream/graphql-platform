using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;
using Mocha.Testing;
using Xunit;

namespace Mocha.TestHelpers;

public abstract partial class HarnessContractTests
{
    private const string UnknownMessageType = "urn:message:unknown";

    private const string SkippedNotRead =
        "No handler matched a message and the test never read harness.Skipped<T>().\n\n";

    private const string SkippedPlacedOrder =
        SkippedNotRead
        + "  HarnessContractTests.OrderPlaced  sent outside a handler\n"
        + "  └─ skipped, no handler matched";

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
        // Nothing but the skipped message, which was read, can fail the check.
        Assert.Null(Record.Exception(host.Harness.Verify));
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
    public async Task WaitUntilIdleAsync_Should_Fail_When_ARequestMatchesNoHandlerOfItsQueue()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var host = await StartShippingHostAsync(
                builder =>
                {
                    builder.Host(info => info.ServiceName("orders"));
                    builder.AddDiagnosticEventListener(recorder);
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var request = host.RunAsync(
            async bus => await bus
                .RequestAsync(
                    new ChargeCardRequest("o1"),
                    new SendOptions { Endpoint = QueueOf<ShipOrderHandler>(host) },
                    cancellation.Token)
                .ConfigureAwait(false));

        // act
        var error = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.WaitUntilIdleAsync(TestToken))
            .ConfigureAwait(false);

        // assert
        Assert.Equal(UnansweredOutsideAHandler, error.Message);
        // The list waits for the send of the request, which has ended with the request, and for
        // the delivery.
        await cancellation.CancelAsync().ConfigureAwait(false);
        await Assert
            .ThrowsAnyAsync<OperationCanceledException>(() => request)
            .ConfigureAwait(false);
        await recorder
            .WaitAsync(MessageDeliveryKind.Acknowledged, 1, TestToken)
            .ConfigureAwait(false);
        Assert.Equal(
            [new ChargeCardRequest("o1")],
            host.Harness.Skipped<ChargeCardRequest>().Select(s => s.Message));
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

    [Fact]
    public async Task Verify_Should_PrintTheSkippedMessage_When_NobodyReadIt()
    {
        // arrange
        var host = await StartShippingHostAsync().ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await SendToShippingAsync(host, new OrderPlaced("o1")).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        var unread = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);
        Assert.Single(host.Harness.Skipped<OrderPlaced>());
        var read = Record.Exception(host.Harness.Verify);

        // assert
        Assert.Equal(SkippedPlacedOrder, unread.Message);
        Assert.Null(read);
    }

    [Fact]
    public async Task Verify_Should_PrintThePublishedMessage_When_OneQueueHasNoHandler()
    {
        // arrange
        var host = await StartUnhandledSubscriptionHostAsync().ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishCreatedOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);

        // assert
        Assert.Equal(
            SkippedNotRead
            + "  OrderCreated  published outside a handler\n"
            + "  └─ skipped, no handler matched",
            error.Message);
    }

    [Theory]
    [InlineData("Skipped")]
    [InlineData("Skipped<object>")]
    public async Task Verify_Should_Pass_When_TheSkippedMessageWasRead(string read)
    {
        // arrange
        var host = await StartShippingHostAsync().ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await SendToShippingAsync(host, new OrderPlaced("o1")).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        Read(host.Harness, read);

        // act
        var error = Record.Exception(host.Harness.Verify);

        // assert
        Assert.Null(error);
    }

    [Theory]
    [InlineData("Skipped<OrderShipped>")]
    [InlineData("Failed<OrderPlaced>")]
    [InlineData("Failed")]
    [InlineData("DeadLettered")]
    [InlineData("Consumed")]
    public async Task Verify_Should_Throw_When_TheReadDoesNotCoverTheSkippedMessage(string read)
    {
        // arrange
        var host = await StartShippingHostAsync().ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await SendToShippingAsync(host, new OrderPlaced("o1")).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        Read(host.Harness, read);

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);

        // assert
        Assert.Equal(SkippedPlacedOrder, error.Message);
    }

    [Fact]
    public async Task Verify_Should_PrintTheLaterSkippedMessageOnly_When_TheListWasReadBeforeIt()
    {
        // arrange
        var host = await StartShippingHostAsync().ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await SendToShippingAsync(host, new OrderCancelled("o1")).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        Assert.Single(host.Harness.Skipped());
        await SendToShippingAsync(host, new OrderPlaced("o2")).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);

        // assert
        Assert.Equal(SkippedPlacedOrder, error.Message);
    }

    [Theory]
    [InlineData(null, true, true)]
    [InlineData("Failed", false, true)]
    [InlineData("Skipped", true, false)]
    public async Task Verify_Should_PrintTheUnreadBlocks_When_AFailureAndASkippedMessageExist(
        string? read,
        bool printsFailure,
        bool printsSkipped)
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(new Gates());
                    builder.AddEventHandler<FailingPlacedOrderHandler>();
                    builder.AddEventHandler<ShipOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        // The skipped message comes first, but the failures are printed first.
        await SendToShippingAsync(host, new OrderCancelled("o2")).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        if (read is not null)
        {
            Read(host.Harness, read);
        }

        const string skipped =
            SkippedNotRead
            + "  HarnessContractTests.OrderCancelled  sent outside a handler\n"
            + "  └─ skipped, no handler matched";
        string?[] blocks =
            [printsFailure ? FailedPlacedOrder : null, printsSkipped ? skipped : null];

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);

        // assert
        Assert.Equal(
            string.Join("\n\n", blocks.OfType<string>()),
            WithoutStackTraces(error.Message));
    }

    [Fact]
    public async Task Verify_Should_Pass_When_UnreadSkippedMessagesAreAllowed()
    {
        // arrange
        var host = await StartShippingHostAsync(
                builder => builder.Services.AddMessageBusTestHarness(o => o.AllowUnreadFailures()))
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await SendToShippingAsync(host, new OrderPlaced("o1")).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        var error = Record.Exception(host.Harness.Verify);

        // assert
        Assert.Null(error);
    }

    [Fact]
    public async Task Verify_Should_PrintTheTypeOfTheEnvelope_When_TheSkippedMessageIsUnreadable()
    {
        // arrange
        var host = await StartShippingHostAsync(UseUnknownMessageType).ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await SendToShippingAsync(host, new OrderPlaced("o1")).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        // A read with a type argument does not cover a message that has no type.
        Assert.Empty(host.Harness.Skipped<object>());
        var unread = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);
        Assert.Single(host.Harness.Skipped());
        var read = Record.Exception(host.Harness.Verify);

        // assert
        Assert.Equal(
            SkippedNotRead
            + "  urn:message:unknown  sent outside a handler\n"
            + "  └─ skipped, no handler matched",
            unread.Message);
        Assert.Null(read);
    }

    [Fact]
    public async Task Verify_Should_Pass_When_TheSkippedMessageWasReset()
    {
        // arrange
        var host = await StartShippingHostAsync().ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await SendToShippingAsync(host, new OrderPlaced("o1")).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        await host.Harness.ResetAsync(TestToken).ConfigureAwait(false);

        // act
        var error = Record.Exception(host.Harness.Verify);

        // assert
        Assert.Null(error);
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
