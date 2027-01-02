using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Middlewares;
using Mocha.Sagas;
using Mocha.Testing;
using Xunit;

namespace Mocha.TestHelpers;

public abstract partial class HarnessContractTests
{
    private const string ResetCancelled =
        "harness.ResetAsync was cancelled while work was still running. This host cannot be used "
        + "any more.\nBuild a new host.\n\n"
        + "  HarnessContractTests.OrderPlaced  published outside a handler\n"
        + "  └─ IgnoringOrderHandler  running for <time> s, attempt 1";

    [Fact]
    public async Task ResetAsync_Should_LeaveACleanHost_When_EveryKindOfWorkIsLeft()
    {
        // arrange
        var gates = new Gates();
        var recorder = new DeliveryRecorder();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var host = await StartHostAsync(
                ContractTopology.UnconsumedErrorQueue,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.Services.AddSingleton<TimeProvider>(clock);
                    builder.AddDiagnosticEventListener(recorder);
                    builder.AddConvention(new OneDeliveryAtATime());
                    builder.AddResilience(
                        policy =>
                        {
                            policy.On<TimeoutException>().Redeliver([TimeSpan.FromHours(1)]);
                            // The default retry would wait on the test clock.
                            policy
                                .On<InvalidOperationException>()
                                .Retry(1, TimeSpan.Zero, RetryBackoffType.Constant);
                        });
                    builder.AddEventHandler<HeldOrderHandler>();
                    builder.AddEventHandler<OrderShippedHandler>();
                    builder.AddEventHandler<UnreachableOrderHandler>();
                    builder.AddEventHandler<TransportContractTests.FailingOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        // A running handler and a message that is queued behind it.
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await gates.Started("o1").WaitAsync(TestToken).ConfigureAwait(false);
        await PublishOrderAsync(host, "o2").ConfigureAwait(false);
        // A dead letter, which stays in a queue without a consumer.
        await PublishCreatedOrderAsync(host, "o3").ConfigureAwait(false);
        await recorder
            .WaitAsync(MessageDeliveryKind.DeadLettered, 1, TestToken)
            .ConfigureAwait(false);
        // A parked redelivery and a scheduled message.
        await host
            .RunAsync(bus => bus.PublishAsync(new OrderCancelled("o4"), TestToken))
            .ConfigureAwait(false);
        await recorder
            .WaitAsync(MessageDeliveryKind.Redelivered, 1, TestToken)
            .ConfigureAwait(false);
        await host
            .RunAsync(
                async bus => await bus
                    .SchedulePublishAsync(
                        new OrderShipped("o5"),
                        clock.GetUtcNow().AddHours(1),
                        TestToken)
                    .ConfigureAwait(false))
            .ConfigureAwait(false);
        var queuedBehind = !gates.Started("o2").IsCompleted;

        // act
        await host.Harness.ResetAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.True(queuedBehind);
        // What is left would be handled now, and the queued message before the new one.
        gates.Release("o1");
        gates.Release("o2");
        gates.Release("shipped o5");
        clock.Advance(TimeSpan.FromHours(2));
        await AssertCleanAsync(host, gates).ConfigureAwait(false);
        Assert.Equal(["held next"], gates.Handled);
    }

    [Fact]
    public async Task ResetAsync_Should_ForgetTheRequest_When_NothingAnswersIt()
    {
        // arrange
        var gates = new Gates();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Host(info => info.ServiceName("orders"));
                    builder.Services.AddSingleton(gates);
                    builder.AddEventHandler<HeldOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var request = host.RunAsync(
            async bus => await bus
                .RequestAsync(new ChargeCardRequest("o1"), cancellation.Token)
                .ConfigureAwait(false));
        var error = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.WaitUntilIdleAsync(TestToken))
            .ConfigureAwait(false);

        // act
        await host.Harness.ResetAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(UnansweredOutsideAHandler, error.Message);
        await AssertCleanAsync(host, gates).ConfigureAwait(false);
        await cancellation.CancelAsync().ConfigureAwait(false);
        await Assert
            .ThrowsAnyAsync<OperationCanceledException>(() => request)
            .ConfigureAwait(false);
    }

    [Fact]
    public async Task ResetAsync_Should_LeaveACleanHost_When_CalledTwiceOnAnIdleHost()
    {
        // arrange
        var gates = new Gates();
        gates.Release("o1");
        var host = await StartHeldHostAsync(gates).ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        await host.Harness.ResetAsync(TestToken).ConfigureAwait(false);
        await host.Harness.ResetAsync(TestToken).ConfigureAwait(false);

        // assert
        await AssertCleanAsync(host, gates).ConfigureAwait(false);
    }

    [Fact]
    public async Task ResetAsync_Should_CompleteTheRunningWait_When_TwoResetsRunAtOnce()
    {
        // arrange
        var gates = new Gates();
        var host = await StartHeldHostAsync(gates).ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await gates.Started("o1").WaitAsync(TestToken).ConfigureAwait(false);
        var wait = host.Harness.WaitUntilIdleAsync(TestToken);

        // act
        await Task
            .WhenAll(
                host.Harness.ResetAsync(TestToken),
                host.Harness.ResetAsync(TestToken))
            .ConfigureAwait(false);
        await wait.ConfigureAwait(false);

        // assert
        await AssertCleanAsync(host, gates).ConfigureAwait(false);
    }

    [Fact]
    public async Task ResetAsync_Should_NameTheWork_When_AHandlerIgnoresItsToken()
    {
        // arrange
        var gates = new Gates();
        var host = await StartIgnoringHostAsync(gates).ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        var error = await CancelResetAsync(host, gates).ConfigureAwait(false);
        var text = host.Harness.ToString();

        // assert
        gates.Release("o1");
        Assert.Equal(ResetCancelled, RunningTime().Replace(error.Message, "<time> s"));
        Assert.Equal(
            "HarnessContractTests.OrderPlaced  published\n  {\"OrderId\":\"o1\"}",
            text);
    }

    [Fact]
    public async Task Harness_Should_RefuseEveryCall_When_AResetWasCancelled()
    {
        // arrange
        var gates = new Gates();
        var host = await StartIgnoringHostAsync(gates).ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await CancelResetAsync(host, gates).ConfigureAwait(false);
        gates.Release("o1");
        var calls = CallsOf(host.Harness);

        // act
        var messages = new List<string?>();
        foreach (var (_, call) in calls)
        {
            var error = await Record.ExceptionAsync(call).ConfigureAwait(false);
            messages.Add((error as MessageBusTestHarnessException)?.Message);
        }

        // assert
        Assert.Equal(calls.Select(c => Unusable(c.Name)), messages);
    }

    [Fact]
    public async Task ResetAsync_Should_ThrowTheError_When_AStoreFails()
    {
        // arrange
        // A store can throw what a transport throws that cannot be emptied.
        var failure = new NotSupportedException("The store is broken.");
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder => builder.Services.AddSingleton<IPendingMessageStore>(
                    new FailingStore(failure)))
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        var error = await Record
            .ExceptionAsync(() => host.Harness.ResetAsync(TestToken))
            .ConfigureAwait(false);
        var list = Record.Exception(host.Harness.Published<OrderPlaced>);

        // assert
        Assert.Same(failure, error);
        Assert.Equal(
            Unusable("harness.Published<HarnessContractTests.OrderPlaced>()"),
            list?.Message);
    }

    [Fact]
    public async Task ResetAsync_Should_EndTheRetry_When_ItWaitsOnATestClock()
    {
        // arrange
        var gates = new Gates();
        var clock = new FakeTimeProvider();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.Services.AddSingleton<TimeProvider>(clock);
                    builder.AddResilience(
                        policy => policy
                            .On<InvalidOperationException>()
                            .Retry(1, TimeSpan.FromHours(1), RetryBackoffType.Constant));
                    builder.AddEventHandler<FailingPlacedOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        await host.Harness.ResetAsync(TestToken).ConfigureAwait(false);
        clock.Advance(TimeSpan.FromHours(2));
        await PublishOrderAsync(host, "o2").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(["failed o1", "failed o2"], gates.Handled);
        var failed = Assert.Single(host.Harness.Failed<OrderPlaced>());
        Assert.Equal(("o2", 1), (failed.Message.OrderId, failed.Attempt));
    }

    [Fact]
    public async Task ResetAsync_Should_KeepTheSagaInstance_When_ItIsInTheStore()
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddInMemorySagas();
                    builder.AddSaga<ShippingSaga>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        await host.Harness.ResetAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(1, host.Services.GetRequiredService<InMemorySagaStateStorage>().Count);
    }

    [Fact]
    public async Task ResetAsync_Should_KeepTheListsOfTheOtherHost_When_OneOfTwoIsReset()
    {
        // arrange
        var gates = new Gates();
        gates.Release("o1");
        gates.Release("o2");
        var first = await StartHeldHostAsync(gates).ConfigureAwait(false);
        await using var firstDisposal = first.ConfigureAwait(false);
        var second = await StartHeldHostAsync(gates).ConfigureAwait(false);
        await using var secondDisposal = second.ConfigureAwait(false);
        await PublishOrderAsync(first, "o1").ConfigureAwait(false);
        await PublishOrderAsync(second, "o2").ConfigureAwait(false);
        await first.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        await second.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        await first.Harness.ResetAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Empty(first.Harness.Consumed());
        Assert.Equal(["o2"], second.Harness.Consumed().Select(c => OrderIdOf(c.Envelope)));
        Assert.Equal(["o2"], second.Harness.Published().Select(p => OrderIdOf(p.Envelope)));
    }

    private Task<HarnessHost> StartHeldHostAsync(Gates gates)
        => StartHostAsync(
            ContractTopology.Conventions,
            builder =>
            {
                builder.Services.AddSingleton(gates);
                builder.AddEventHandler<HeldOrderHandler>();
            });

    private Task<HarnessHost> StartIgnoringHostAsync(Gates gates)
        => StartHostAsync(
            ContractTopology.Conventions,
            builder =>
            {
                builder.Services.AddSingleton(gates);
                builder.AddEventHandler<IgnoringOrderHandler>();
            });

    // Cancels a reset that waits for the handler of the order "o1".
    private static async Task<MessageBusTestHarnessException> CancelResetAsync(
        HarnessHost host,
        Gates gates)
    {
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await gates.Started("o1").WaitAsync(TestToken).ConfigureAwait(false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var reset = host.Harness.ResetAsync(cancellation.Token);
        await gates.Started("cancelled o1").WaitAsync(TestToken).ConfigureAwait(false);
        await cancellation.CancelAsync().ConfigureAwait(false);

        return await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(() => reset)
            .ConfigureAwait(false);
    }

    // Clean: every list is empty, Verify passes, the wait returns and a new publish is consumed
    // once. The host has to handle OrderPlaced with the HeldOrderHandler.
    private static async Task AssertCleanAsync(HarnessHost host, Gates gates)
    {
        var harness = host.Harness;
        Assert.Equal(
            (0, "Nothing was recorded."),
            (
                harness.Published().Count
                    + harness.Sent().Count
                    + harness.Requested().Count
                    + harness.Scheduled().Count
                    + harness.Replied().Count
                    + harness.Consumed().Count
                    + harness.Failed().Count
                    + harness.DeadLettered().Count,
                harness.ToString()
            ));
        harness.Verify();
        await harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        gates.Release("next");
        await PublishOrderAsync(host, "next").ConfigureAwait(false);
        await harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        var consumed = Assert.Single(harness.Consumed());
        Assert.Equal(new OrderPlaced("next"), consumed.Message);
    }

    // Every public method of the harness except ToString, with the name in its messages.
    private static (string Name, Func<Task> Call)[] CallsOf(MessageBusTestHarness harness)
    {
        const string order = "<HarnessContractTests.OrderPlaced>()";

        return
        [
            ("harness.StartAsync", () => harness.StartAsync(TestToken)),
            ("harness.WaitUntilIdleAsync", () => harness.WaitUntilIdleAsync(TestToken)),
            ("harness.ResetAsync", () => harness.ResetAsync(TestToken)),
            (
                "harness.RedeliverAsync",
                () => harness.RedeliverAsync(
                    new Consumed<OrderPlaced>(
                        new OrderPlaced("o1"),
                        new MessageEnvelope(),
                        typeof(IgnoringOrderHandler),
                        1),
                    TestToken)
            ),
            ("harness.Verify", () => Task.Run(harness.Verify, TestToken)),
            ("harness.On<HarnessContractTests.OrderPlaced>()", Read(harness.On<OrderPlaced>)),
            ("harness.Published" + order, Read(harness.Published<OrderPlaced>)),
            ("harness.Sent" + order, Read(harness.Sent<OrderPlaced>)),
            ("harness.Requested" + order, Read(harness.Requested<OrderPlaced>)),
            ("harness.Scheduled" + order, Read(harness.Scheduled<OrderPlaced>)),
            ("harness.Replied" + order, Read(harness.Replied<OrderPlaced>)),
            ("harness.Consumed" + order, Read(harness.Consumed<OrderPlaced>)),
            ("harness.Failed" + order, Read(harness.Failed<OrderPlaced>)),
            ("harness.DeadLettered" + order, Read(harness.DeadLettered<OrderPlaced>)),
            ("harness.Published()", Read(harness.Published)),
            ("harness.Sent()", Read(harness.Sent)),
            ("harness.Requested()", Read(harness.Requested)),
            ("harness.Scheduled()", Read(harness.Scheduled)),
            ("harness.Replied()", Read(harness.Replied)),
            ("harness.Consumed()", Read(harness.Consumed)),
            ("harness.Failed()", Read(harness.Failed)),
            ("harness.DeadLettered()", Read(harness.DeadLettered))
        ];

        static Func<Task> Read<T>(Func<T> list) => () => Task.Run(list, TestToken);
    }

    private static string Unusable(string call)
        => $"{call} cannot be used: an earlier harness.ResetAsync did not finish.\n"
            + "Build a new host.";

    public sealed class IgnoringOrderHandler(Gates gates) : IEventHandler<OrderPlaced>
    {
        public async ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            var registration = cancellationToken.Register(
                () => gates.MarkStarted($"cancelled {message.OrderId}"));
            await using var registrationDisposal = registration.ConfigureAwait(false);
            await gates
                .HoldAsync(message.OrderId, $"held {message.OrderId}", CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    public sealed class UnreachableOrderHandler : IEventHandler<OrderCancelled>
    {
        public ValueTask HandleAsync(OrderCancelled message, CancellationToken cancellationToken)
            => throw new TimeoutException("unreachable");
    }

    public sealed class ShippingSagaState : SagaStateBase;

    public sealed class ShippingSaga : Saga<ShippingSagaState>
    {
        protected override void Configure(ISagaDescriptor<ShippingSagaState> descriptor)
        {
            descriptor
                .Initially()
                .OnEvent<OrderPlaced>()
                .StateFactory(static _ => new ShippingSagaState())
                .TransitionTo("Placed");

            descriptor.During("Placed").OnEvent<OrderShipped>().TransitionTo("Shipped");

            descriptor.Finally("Shipped");
        }
    }

    internal sealed class OneDeliveryAtATime : IReceiveEndpointConvention
    {
        public void Configure(
            IMessagingConfigurationContext context,
            ReceiveEndpointConfiguration configuration)
            => configuration.MaxConcurrency = 1;
    }

    private sealed class FailingStore(Exception failure) : IPendingMessageStore
    {
        public int Order => 0;

        public ValueTask ClearAsync(CancellationToken cancellationToken) => throw failure;
    }
}
