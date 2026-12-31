using Microsoft.Extensions.DependencyInjection;
using Mocha.Events;
using Mocha.Middlewares;
using Mocha.Sagas;
using Xunit;

namespace Mocha.TestHelpers;

public abstract partial class HarnessContractTests
{
    [Fact]
    public async Task Consumed_Should_HoldOneEntry_When_OneHandlerSucceeds()
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(new Gates());
                    builder.AddEventHandler<BillingOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        var consumed = Assert.Single(host.Harness.Consumed<OrderPlaced>());
        Assert.Equal(
            (new OrderPlaced("o1"), typeof(BillingOrderHandler), 1),
            (consumed.Message, consumed.Handler, consumed.Attempt));
        Assert.Equal("o1", OrderIdOf(consumed.Envelope));
        Assert.Empty(host.Harness.Failed());
        Assert.Empty(host.Harness.DeadLettered());
    }

    [Fact]
    public async Task Consumed_Should_HoldOneEntryPerHandler_When_TwoHandlersSucceed()
    {
        // arrange
        var gates = new Gates();
        gates.Release("o1");
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.AddEventHandler<BillingOrderHandler>();
                    builder.AddEventHandler<HeldOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(
            [(typeof(BillingOrderHandler), 1), (typeof(HeldOrderHandler), 1)],
            host.Harness
                .Consumed()
                .Select(c => (c.Handler, c.Attempt))
                .OrderBy(c => c.Handler.Name, StringComparer.Ordinal));
    }

    [Fact]
    public async Task Consumed_Should_KeepItsOwnEnvelope_When_MoreIsConsumed()
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(new Gates());
                    builder.AddEventHandler<BillingOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        foreach (var orderId in (string[])["o1", "o2", "o3"])
        {
            await PublishOrderAsync(host, orderId).ConfigureAwait(false);
            await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        }

        // assert
        Assert.Equal(
            ["o1", "o2", "o3"],
            host.Harness.Consumed().Select(c => OrderIdOf(c.Envelope)));
    }

    [Fact]
    public async Task Consumed_Should_MatchByAssignability_When_ReadAsABaseTypeOrAnInterface()
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.AddEventHandler<CancelledOrderHandler>();
                    builder.AddEventHandler<ReturnedOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await host
            .RunAsync(bus => bus.PublishAsync(new OrderCancelled("o1"), TestToken))
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        await host
            .RunAsync(bus => bus.PublishAsync(new OrderReturned("o2"), TestToken))
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(
            ["o1", "o2"],
            host.Harness.Consumed<OrderEvent>().Select(c => c.Message.OrderId));
        Assert.Equal(
            ["o1"],
            host.Harness.Consumed<IAuditedEvent>().Select(c => c.Message.OrderId));
    }

    [Fact]
    public async Task Failed_Should_NumberTheAttempts_When_AHandlerFailsTwiceAndThenSucceeds()
    {
        // arrange
        var gates = new Gates();
        gates.Release("o1");
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.AddResilience(
                        policy => policy
                            .On<InvalidOperationException>()
                            .Retry(2, TimeSpan.Zero, RetryBackoffType.Constant));
                    builder.AddEventHandler<TwiceFailingOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        var failed = host.Harness.Failed<OrderPlaced>();
        var consumed = Assert.Single(host.Harness.Consumed<OrderPlaced>());
        Assert.Equal([1, 2], failed.Select(f => f.Attempt));
        Assert.Equal(["declined", "declined"], failed.Select(f => f.Exception.Message));
        Assert.Equal(3, consumed.Attempt);
        Assert.Empty(host.Harness.DeadLettered());
    }

    [Fact]
    public async Task DeadLettered_Should_HoldOneEntry_When_RetryAndRedeliveryAreUsedUp()
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.UnconsumedErrorQueue,
                builder =>
                {
                    builder.AddResilience(
                        policy => policy
                            .On<InvalidOperationException>()
                            .Retry(1, TimeSpan.Zero, RetryBackoffType.Constant)
                            .ThenRedeliver([TimeSpan.Zero]));
                    builder.AddEventHandler<TransportContractTests.FailingOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await PublishCreatedOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        var dead = Assert.Single(host.Harness.DeadLettered<OrderCreated>());
        Assert.Equal([1, 2, 3, 4], host.Harness.Failed().Select(f => f.Attempt));
        Assert.Equal(
            (
                "o1",
                typeof(TransportContractTests.FailingOrderHandler),
                "The contract handler failed."
            ),
            (dead.Message.OrderId, dead.Handler, dead.Exception.Message));
        Assert.Equal("o1", OrderIdOf(dead.Envelope));
        Assert.Empty(host.Harness.Consumed());
    }

    [Fact]
    public async Task Failed_Should_HoldTheAttempt_When_AMiddlewareThrowsAfterTheHandler()
    {
        // arrange
        var gates = new Gates();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.AddEventHandler<BillingOrderHandler>();
                    UseAroundHandler(
                        builder,
                        async (context, next) =>
                        {
                            await next(context).ConfigureAwait(false);
                            throw new InvalidOperationException("commit failed");
                        });
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        var failed = Assert.Single(host.Harness.Failed<OrderPlaced>());
        Assert.Equal(
            (typeof(BillingOrderHandler), "commit failed"),
            (failed.Handler, failed.Exception.Message));
        Assert.Empty(host.Harness.Consumed());
        Assert.Equal(["billed o1"], gates.Handled);
    }

    [Fact]
    public async Task Failed_Should_HoldTheHandlerException_When_AMiddlewareSwallowsIt()
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(new Gates());
                    builder.AddEventHandler<FailingPlacedOrderHandler>();
                    UseAroundHandler(
                        builder,
                        async (context, next) =>
                        {
                            try
                            {
                                await next(context).ConfigureAwait(false);
                            }
                            catch (InvalidOperationException)
                            {
                                // The attempt succeeds although the handler failed.
                            }
                        });
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        var failed = Assert.Single(host.Harness.Failed<OrderPlaced>());
        Assert.Equal(
            (typeof(FailingPlacedOrderHandler), 1, "declined"),
            (failed.Handler, failed.Attempt, failed.Exception.Message));
        Assert.Empty(host.Harness.Consumed());
        Assert.Empty(host.Harness.DeadLettered());
    }

    [Fact]
    public async Task Failed_Should_HoldTheMessage_When_AMiddlewareThrowsBeforeTheHandler()
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.UnconsumedErrorQueue,
                builder =>
                {
                    builder.AddEventHandler<TransportContractTests.FailingOrderHandler>();
                    UseAroundHandler(
                        builder,
                        static (_, _) => throw new InvalidOperationException("no transaction"));
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await PublishCreatedOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        var failed = Assert.Single(host.Harness.Failed<OrderCreated>());
        var dead = Assert.Single(host.Harness.DeadLettered<OrderCreated>());
        Assert.Equal("o1", failed.Message.OrderId);
        // The exception is the one of the middleware, so the handler did not run.
        Assert.Equal("no transaction", failed.Exception.Message);
        Assert.Equal(typeof(TransportContractTests.FailingOrderHandler), dead.Handler);
    }

    [Fact]
    public async Task Consumed_Should_BeEmpty_When_AMiddlewareSkipsTheHandler()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(new Gates());
                    builder.AddDiagnosticEventListener(recorder);
                    builder.AddEventHandler<BillingOrderHandler>();
                    // An inbox that finds a duplicate does not call the handler.
                    UseAroundHandler(builder, static (_, _) => default);
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Single(recorder.Of(MessageDeliveryKind.AttemptSucceeded));
        Assert.Empty(host.Harness.Consumed());
        Assert.Empty(host.Harness.Failed());
        Assert.Empty(host.Harness.DeadLettered());
    }

    [Fact]
    public async Task Failed_Should_HoldTheRequest_When_TheRequestHandlerFails()
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder => builder.AddRequestHandler<FailingCancelOrderHandler>())
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await Assert
            .ThrowsAsync<RemoteErrorException>(
                () => host.RunAsync(
                    async bus => await bus
                        .RequestAsync(new CancelOrder("o1"), TestToken)
                        .ConfigureAwait(false)))
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        var failed = Assert.Single(host.Harness.Failed());
        Assert.Equal(typeof(FailingCancelOrderHandler), failed.Handler);
        Assert.Empty(host.Harness.DeadLettered());
        Assert.Empty(host.Harness.Consumed());
    }

    [Fact]
    public async Task Consumed_Should_HoldOnlyTheRequest_When_AHandlerAnswersIt()
    {
        // arrange
        var gates = new Gates();
        gates.Release("charge o1");
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.AddDiagnosticEventListener(recorder);
                    builder.AddRequestHandler<ChargeCardHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await host
            .RunAsync(
                async bus => await bus
                    .RequestAsync(new ChargeCardRequest("o1"), TestToken)
                    .ConfigureAwait(false))
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        // The consumer of the reply ran an attempt of its own.
        Assert.Equal(2, recorder.Of(MessageDeliveryKind.AttemptSucceeded).Count);
        var consumed = Assert.Single(host.Harness.Consumed());
        Assert.Equal(typeof(ChargeCardHandler), consumed.Handler);
        Assert.Equal(new ChargeCardRequest("o1"), consumed.Message);
    }

    [Fact]
    public async Task Consumed_Should_KeepItsAttempt_When_ADeliveryWithTheSameIdFailsMeanwhile()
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
                    builder.UseDispatch(
                        new DispatchMiddlewareConfiguration(
                            (_, next) => context =>
                            {
                                context.MessageId = "fixed-wire-id";
                                return next(context);
                            },
                            "Ids"),
                        before: "Instrumentation");
                    builder.AddEventHandler<RejectingOrderHandler>();
                    // Holds the attempt of "o1" after its handler has returned.
                    UseAroundHandler(
                        builder,
                        async (context, next) =>
                        {
                            await next(context).ConfigureAwait(false);
                            if (context.GetMessage() is OrderPlaced { OrderId: "o1" })
                            {
                                await gates
                                    .HoldAsync("commit o1", "o1", context.CancellationToken)
                                    .ConfigureAwait(false);
                            }
                        });
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        // PostgreSQL reads in batches, so "o1" and "o2" wait behind "o0" to be read together.
        await PublishOrderAsync(host, "o0").ConfigureAwait(false);
        await gates.Started("o0").WaitAsync(TestToken).ConfigureAwait(false);
        gates.Release("o1");
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await PublishOrderAsync(host, "o2").ConfigureAwait(false);
        gates.Release("o0");
        // The other attempts are held, so the first one to succeed is the one of "o0".
        await recorder
            .WaitAsync(MessageDeliveryKind.AttemptSucceeded, 1, TestToken)
            .ConfigureAwait(false);
        await gates.Started("commit o1").WaitAsync(TestToken).ConfigureAwait(false);
        await gates.Started("o2").WaitAsync(TestToken).ConfigureAwait(false);

        // act
        // "o2" fails while the attempt of "o1" is between its handler and its end.
        gates.Release("o2");
        await recorder
            .WaitAsync(MessageDeliveryKind.AttemptFailed, 1, TestToken)
            .ConfigureAwait(false);
        gates.Release("commit o1");
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        var consumed = host.Harness.Consumed<OrderPlaced>();
        var failed = Assert.Single(host.Harness.Failed<OrderPlaced>());
        Assert.Equal(["o0", "o1"], consumed.Select(c => c.Message.OrderId));
        Assert.Equal("o2", failed.Message.OrderId);
        Assert.Equal(
            ("fixed-wire-id", "fixed-wire-id"),
            (consumed[1].Envelope.MessageId, failed.Envelope.MessageId));
    }

    [Fact]
    public async Task Consumed_Should_NameTheSaga_When_ItsStepsSucceedAndThrow()
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddInMemorySagas();
                    builder.AddSaga<OrderSaga>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await PublishOrderAsync(host, OrderSaga.Declined).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        var consumed = Assert.Single(host.Harness.Consumed<OrderPlaced>());
        var failed = Assert.Single(host.Harness.Failed<OrderPlaced>());
        Assert.Equal(("o1", typeof(OrderSaga)), (consumed.Message.OrderId, consumed.Handler));
        Assert.Equal(
            (OrderSaga.Declined, typeof(OrderSaga)),
            (failed.Message.OrderId, failed.Handler));
    }

    [Fact]
    public async Task Consumed_Should_HoldTheErrorHandler_When_ItConsumesTheErrorQueue()
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.ConsumedErrorQueue,
                builder => builder
                    .AddEventHandler<TransportContractTests.FailingOrderHandler>()
                    .AddConsumer<TransportContractTests.OrderErrorConsumer>())
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await host
            .RunAsync(
                bus => bus.PublishAsync(new OrderCreated { OrderId = "o1" }, TestToken))
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(
            [typeof(TransportContractTests.OrderErrorConsumer)],
            host.Harness.Consumed().Select(c => c.Handler));
        Assert.Equal(
            [typeof(TransportContractTests.FailingOrderHandler)],
            host.Harness.Failed().Select(f => f.Handler));
        Assert.Equal(
            [typeof(TransportContractTests.FailingOrderHandler)],
            host.Harness.DeadLettered().Select(d => d.Handler));
    }

    [Fact]
    public async Task DeadLettered_Should_BeEmpty_When_AReceiveMiddlewareFailsBeforeAHandler()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
                ContractTopology.UnconsumedErrorQueue,
                builder =>
                {
                    builder.AddDiagnosticEventListener(recorder);
                    builder.AddEventHandler<TransportContractTests.FailingOrderHandler>();
                    builder.UseReceive(
                        new ReceiveMiddlewareConfiguration(
                            static (_, _) => static _
                                => throw new InvalidOperationException("broken"),
                            "Broken"));
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await PublishCreatedOrderAsync(host, "o1").ConfigureAwait(false);
        await recorder
            .WaitAsync(MessageDeliveryKind.DeadLettered, 1, TestToken)
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Empty(host.Harness.DeadLettered());
        Assert.Empty(host.Harness.Failed());
        Assert.Empty(recorder.Of(MessageDeliveryKind.HandlerStarted));
    }

    [Fact]
    public async Task Failed_Should_HoldTheEnvelopeAsTheMessage_When_TheBodyCannotBeRead()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
                ContractTopology.UnconsumedErrorQueue,
                builder =>
                {
                    builder.AddDiagnosticEventListener(recorder);
                    builder.AddEventHandler<TransportContractTests.FailingOrderHandler>();
                    builder.UseDispatch(
                        new DispatchMiddlewareConfiguration(
                            static (_, next) => context =>
                            {
                                context.Envelope = new MessageEnvelope(context.Envelope!)
                                {
                                    Body = "{"u8.ToArray()
                                };
                                return next(context);
                            },
                            "Corrupt"),
                        after: "Serialization");
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await PublishCreatedOrderAsync(host, "o1").ConfigureAwait(false);
        await recorder
            .WaitAsync(MessageDeliveryKind.DeadLettered, 1, TestToken)
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        var failed = Assert.Single(host.Harness.Failed());
        Assert.Same(failed.Envelope, failed.Message);
        Assert.Empty(host.Harness.Failed<OrderCreated>());
        Assert.Equal(
            (0, 0, 0),
            (
                host.Harness.Failed<object>().Count,
                host.Harness.Failed<MessageEnvelope>().Count,
                host.Harness.Consumed().Count
            ));
        Assert.Empty(host.Harness.DeadLettered());
    }

    private static Task PublishCreatedOrderAsync(HarnessHost host, string orderId)
        => host.RunAsync(
            bus => bus.PublishAsync(new OrderCreated { OrderId = orderId }, TestToken));

    private static void UseAroundHandler(
        IMessageBusHostBuilder builder,
        Func<IConsumeContext, ConsumerDelegate, ValueTask> middleware)
        => builder.UseConsume(
            new ConsumerMiddlewareConfiguration(
                (_, next) => context => middleware(context, next),
                "AroundHandler"),
            before: "Instrumentation");

    public sealed class CancelledOrderHandler : IEventHandler<OrderCancelled>
    {
        public ValueTask HandleAsync(OrderCancelled message, CancellationToken cancellationToken)
            => default;
    }

    public sealed class ReturnedOrderHandler : IEventHandler<OrderReturned>
    {
        public ValueTask HandleAsync(OrderReturned message, CancellationToken cancellationToken)
            => default;
    }

    /// <summary>
    /// Holds each order until the test releases it, then fails for the order "o2".
    /// </summary>
    public sealed class RejectingOrderHandler(Gates gates) : IEventHandler<OrderPlaced>
    {
        public async ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            await gates
                .HoldAsync(message.OrderId, $"held {message.OrderId}", cancellationToken)
                .ConfigureAwait(false);

            if (message.OrderId == "o2")
            {
                throw new InvalidOperationException("declined");
            }
        }
    }

    public sealed class OrderSagaState : SagaStateBase;

    public sealed class OrderSaga : Saga<OrderSagaState>
    {
        public const string Declined = "declined";

        protected override void Configure(ISagaDescriptor<OrderSagaState> descriptor)
        {
            descriptor
                .Initially()
                .OnEvent<OrderPlaced>()
                .StateFactory(
                    placed => placed.OrderId == Declined
                        ? throw new InvalidOperationException("declined")
                        : new OrderSagaState())
                .TransitionTo("Completed");

            descriptor.Finally("Completed");
        }
    }
}
