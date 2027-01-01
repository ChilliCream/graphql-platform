using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Sagas;
using Mocha.Testing;
using Xunit;

namespace Mocha.TestHelpers;

public abstract partial class HarnessContractTests
{
    private const string ShipmentId = "7a1c2d70-0000-4000-8000-000000000001";

    private static readonly Guid s_shipmentId = new(ShipmentId);

    [Fact]
    public async Task Transitioned_Should_ListEveryStateChange_When_ASagaGoesThroughItsStates()
    {
        // arrange
        var host = await StartShipmentHostAsync(static _ => { }).ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await PublishAndWaitAsync(host, new ShipmentRequested(s_shipmentId)).ConfigureAwait(false);
        await PublishAndWaitAsync(host, new ItemPacked(s_shipmentId)).ConfigureAwait(false);
        await PublishAndWaitAsync(host, new ShipmentSealed(s_shipmentId)).ConfigureAwait(false);
        await PublishAndWaitAsync(host, new ShipmentLeft(s_shipmentId)).ConfigureAwait(false);

        // assert
        // Packing an item keeps the saga in its state, so it has no entry of its own.
        Assert.Equal(
            [
                ("__Initial", "Packing", 1),
                ("Packing", "Sealed", 2),
                ("Sealed", "Left", 2)
            ],
            host.Harness
                .Transitioned<ShipmentState>()
                .Select(t => (t.From, t.To, t.State.Items)));
        host.Harness.Verify();
    }

    [Fact]
    public async Task Transitioned_Should_MatchByAssignability_When_ReadAsAnotherType()
    {
        // arrange
        var host = await StartShipmentHostAsync(static _ => { }).ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await PublishAndWaitAsync(host, new ShipmentRequested(s_shipmentId)).ConfigureAwait(false);

        // assert
        Assert.Equal(
            ["Packing"],
            host.Harness.Transitioned<SagaStateBase>().Select(t => t.To));
        Assert.Empty(host.Harness.Transitioned<OtherState>());
    }

    [Fact]
    public async Task Transitioned_Should_Throw_When_TheHostIsBusy()
    {
        // arrange
        var gates = new Gates();
        var host = await StartShipmentHostAsync(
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
        var error = Record.Exception(host.Harness.Transitioned<ShipmentState>);

        // assert
        Assert.Equal(
            "harness.Transitioned<HarnessContractTests.ShipmentState>() was read while the host "
            + "was still busy.\n"
            + "Await harness.WaitUntilIdleAsync first.\n\n"
            + "  HarnessContractTests.OrderPlaced  published outside a handler\n"
            + "  └─ HeldOrderHandler  running for <time> s, attempt 1",
            RunningTime().Replace(error?.Message ?? "", "<time> s"));
        gates.Release("o1");
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
    }

    [Fact]
    public async Task ResetAsync_Should_ForgetTheStateChanges_When_ASagaHasRun()
    {
        // arrange
        var host = await StartShipmentHostAsync(static _ => { }).ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishAndWaitAsync(host, new ShipmentRequested(s_shipmentId)).ConfigureAwait(false);

        // act
        await host.Harness.ResetAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Empty(host.Harness.Transitioned<ShipmentState>());
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task Transitioned_Should_KeepOnlyTheStepsOfSuccessfulAttempts_When_StepsJoin(
        bool firstAttemptFails,
        int attempts)
    {
        // arrange
        var failure = new FailingAttempt(firstAttemptFails, inTransaction: true);
        var reported = new ReportedSteps();
        var host = await StartShipmentHostAsync(
                builder =>
                {
                    builder.AddDiagnosticEventListener(reported);
                    builder.AddResilience(
                        policy => policy
                            .On<InvalidOperationException>()
                            .Retry(1, TimeSpan.Zero, RetryBackoffType.Constant));
                    builder.ConfigureMessageBus(h => h.UseConsume(failure.CreateMiddleware()));
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await PublishAndWaitAsync(host, new ShipmentRequested(s_shipmentId)).ConfigureAwait(false);

        // assert
        // Every attempt reported a step that was not committed yet.
        Assert.Equal(Enumerable.Repeat(false, attempts), reported.IsCommitted);
        Assert.Equal(
            [("__Initial", "Packing")],
            host.Harness.Transitioned<ShipmentState>().Select(t => (t.From, t.To)));
    }

    [Fact]
    public async Task Transitioned_Should_KeepACommittedStep_When_ItsAttemptFails()
    {
        // arrange
        var failure = new FailingAttempt(fails: false, inTransaction: false);
        var host = await StartShipmentHostAsync(
                builder => builder.ConfigureMessageBus(
                    h => h.UseConsume(failure.CreateMiddleware())))
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishAndWaitAsync(host, new ShipmentRequested(s_shipmentId)).ConfigureAwait(false);

        // act
        failure.FailNext();
        await PublishAndWaitAsync(host, new ShipmentSealed(s_shipmentId)).ConfigureAwait(false);

        // assert
        Assert.Single(host.Harness.Failed<ShipmentSealed>());
        Assert.Equal(
            [("__Initial", "Packing"), ("Packing", "Sealed")],
            host.Harness.Transitioned<ShipmentState>().Select(t => (t.From, t.To)));
    }

    [Fact]
    public async Task ToString_Should_ShowTheStateChangeBelowItsAttempt_When_ASagaHasRun()
    {
        // arrange
        var host = await StartShipmentHostAsync(static _ => { }).ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await PublishAndWaitAsync(host, new ShipmentRequested(s_shipmentId)).ConfigureAwait(false);

        // assert
        Assert.Equal(
            "HarnessContractTests.ShipmentRequested  published\n"
            + $"  {{\"ShipmentId\":\"{ShipmentId}\"}}\n"
            + "└─ shipment-saga  consumed, attempt 1\n"
            + "     moved from __Initial to Packing",
            host.Harness.ToString());
    }

    [Fact]
    public async Task Requested_Should_HoldTheRequestOfASaga_When_TheSagaSendsIt()
    {
        // arrange
        var host = await StartCardHostAsync().ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        host.Harness.On<ChargeCardRequest>().Reply(new ChargeCardResponse("charged"));

        // act
        await PublishAndWaitAsync(host, new OrderPlaced("o1")).ConfigureAwait(false);

        // assert
        Assert.Equal(
            [new ChargeCardRequest("o1")],
            host.Harness.Requested<ChargeCardRequest>().Select(r => r.Message));
        Assert.Empty(host.Harness.Sent<ChargeCardRequest>());
        Assert.Equal(
            ["Charging", "Charged"],
            host.Harness.Transitioned<CardState>().Select(t => t.To));
        host.Harness.Verify();
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Fail_When_NothingAnswersTheRequestOfASaga()
    {
        // arrange
        var host = await StartCardHostAsync().ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);

        // act
        var error = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.WaitUntilIdleAsync(TestToken))
            .ConfigureAwait(false);

        // assert
        Assert.Equal(
            "HarnessContractTests.ChargeCardRequest was sent by card-saga, but nothing answers "
            + "it:\nno handler in 'orders', and no "
            + "harness.On<HarnessContractTests.ChargeCardRequest>() in this test.",
            error.Message);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Fail_When_ASentRequestWithAReplyAddressIsSkipped()
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.UnconsumedErrorQueue,
                builder =>
                {
                    builder.Host(info => info.ServiceName("orders"));
                    builder.AddEventHandler<TransportContractTests.FailingOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var transport = host.Services.GetRequiredService<IMessagingRuntime>().Transports.Single();
        // The queue has a handler, but not one for this request, and it has an error queue.
        var options = new SendOptions
        {
            Endpoint = transport
                .ReceiveEndpoints
                .Single(e => e.Kind == ReceiveEndpointKind.Default)
                .Source
                .Address,
            ReplyEndpoint = transport.ReplyReceiveEndpoint!.Source.Address
        };

        // act
        await host
            .RunAsync(bus => bus.SendAsync(new ChargeCardRequest("o1"), options, TestToken))
            .ConfigureAwait(false);
        var error = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.WaitUntilIdleAsync(TestToken))
            .ConfigureAwait(false);

        // assert
        Assert.Equal(
            "HarnessContractTests.ChargeCardRequest was sent outside a handler, but nothing "
            + "answers it:\nno handler in 'orders', and no "
            + "harness.On<HarnessContractTests.ChargeCardRequest>() in this test.",
            error.Message);
    }

    [Fact]
    public async Task Sent_Should_HoldARequest_When_ItIsSentWithoutAReplyAddress()
    {
        // arrange
        var host = await StartHostAsync(ContractTopology.Conventions, static _ => { })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        host.Harness.On<ChargeCardRequest>().NeverReply();

        // act
        await host
            .RunAsync(bus => bus.SendAsync(new ChargeCardRequest("o1"), TestToken))
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Single(host.Harness.Sent<ChargeCardRequest>());
        Assert.Empty(host.Harness.Requested<ChargeCardRequest>());
        host.Harness.Verify();
    }

    [Fact]
    public async Task Sent_Should_HoldAMessageThatIsNoRequest_When_ItIsSentWithAReplyAddress()
    {
        // arrange
        var host = await StartHostAsync(ContractTopology.Conventions, static _ => { })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var options = new SendOptions
        {
            ReplyEndpoint = host.Services
                .GetRequiredService<IMessagingRuntime>()
                .Transports
                .Single()
                .ReplyReceiveEndpoint!
                .Source
                .Address
        };

        // act
        await host
            .RunAsync(bus => bus.SendAsync(new OrderShipped("o1"), options, TestToken))
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Single(host.Harness.Sent<OrderShipped>());
        Assert.Empty(host.Harness.Requested<OrderShipped>());
        host.Harness.Verify();
    }

    private Task<HarnessHost> StartCardHostAsync()
        => StartHostAsync(
            ContractTopology.Conventions,
            builder =>
            {
                builder.Host(info => info.ServiceName("orders"));
                builder.Services.AddInMemorySagas();
                builder.AddSaga<CardSaga>();
            });

    private Task<HarnessHost> StartShipmentHostAsync(Action<IMessageBusHostBuilder> configure)
        => StartHostAsync(
            ContractTopology.Conventions,
            builder =>
            {
                builder.Services.AddInMemorySagas();
                builder.AddSaga<ShipmentSaga>();
                configure(builder);
            });

    private static async Task PublishAndWaitAsync<T>(HarnessHost host, T message)
        where T : notnull
    {
        await host.RunAsync(bus => bus.PublishAsync(message, TestToken)).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
    }

    public sealed record ShipmentRequested(Guid ShipmentId);

    public sealed record ItemPacked(Guid? CorrelationId) : ICorrelatable;

    public sealed record ShipmentSealed(Guid? CorrelationId) : ICorrelatable;

    public sealed record ShipmentLeft(Guid? CorrelationId) : ICorrelatable;

    public sealed class ShipmentState : SagaStateBase
    {
        public int Items { get; set; }
    }

    public sealed class OtherState : SagaStateBase;

    public sealed class ShipmentSaga : Saga<ShipmentState>
    {
        protected override void Configure(ISagaDescriptor<ShipmentState> descriptor)
        {
            descriptor
                .Initially()
                .OnEvent<ShipmentRequested>()
                .StateFactory(e => new ShipmentState { Id = e.ShipmentId, Items = 1 })
                .TransitionTo("Packing");

            descriptor
                .During("Packing")
                .OnEvent<ItemPacked>()
                .Then((state, _) => state.Items++)
                .TransitionTo("Packing");

            descriptor.During("Packing").OnEvent<ShipmentSealed>().TransitionTo("Sealed");

            descriptor.During("Sealed").OnEvent<ShipmentLeft>().TransitionTo("Left");

            descriptor.Finally("Left");
        }
    }

    public sealed class CardState : SagaStateBase
    {
        public string OrderId { get; set; } = "";
    }

    public sealed class CardSaga : Saga<CardState>
    {
        protected override void Configure(ISagaDescriptor<CardState> descriptor)
        {
            descriptor
                .Initially()
                .OnEvent<OrderPlaced>()
                .StateFactory(e => new CardState { OrderId = e.OrderId })
                .Send(state => new ChargeCardRequest(state.OrderId))
                .TransitionTo("Charging");

            descriptor.During("Charging").OnReply<ChargeCardResponse>().TransitionTo("Charged");

            descriptor.Finally("Charged");
        }
    }

    private sealed class ReportedSteps : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        public ConcurrentQueue<bool> IsCommitted { get; } = new();

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.SagaStep is { } step)
            {
                IsCommitted.Enqueue(step.IsCommitted);
            }
        }
    }

    // A middleware around the saga that can fail its attempt after the step. In a transaction of
    // its own, the saga store joins it, and the failure rolls the step back.
    private sealed class FailingAttempt(bool fails, bool inTransaction)
    {
        private int _failNext = fails ? 1 : 0;

        public void FailNext() => Interlocked.Exchange(ref _failNext, 1);

        public ConsumerMiddlewareConfiguration CreateMiddleware()
            => new(
                (_, next) => async context =>
                {
                    var transaction = inTransaction
                        ? await context.Services
                            .GetRequiredService<ISagaStore>()
                            .StartTransactionAsync(context.CancellationToken)
                            .ConfigureAwait(false)
                        : null;

                    await next(context).ConfigureAwait(false);

                    if (Interlocked.Exchange(ref _failNext, 0) == 1)
                    {
                        throw new InvalidOperationException("The attempt failed after its step.");
                    }

                    if (transaction is not null)
                    {
                        await transaction
                            .CommitAsync(context.CancellationToken)
                            .ConfigureAwait(false);
                    }
                },
                "FailingAttempt");
    }
}
