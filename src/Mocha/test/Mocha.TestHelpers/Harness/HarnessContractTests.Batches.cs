using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Features;
using Mocha.Testing;
using Xunit;

namespace Mocha.TestHelpers;

public abstract partial class HarnessContractTests
{
    private static readonly TimeSpan s_batchTimeout = TimeSpan.FromHours(1);

    [Fact]
    public async Task Consumed_Should_HoldOneEntryPerMessage_When_TwoMessagesFillABatch()
    {
        // arrange
        var gates = new Gates();
        gates.Release("shipped o1 o2");
        var host = await StartTimedHostAsync(
                new FakeTimeProvider(),
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    AddBatchHandler<ShippingBatchHandler>(builder, 2, TimeSpan.FromDays(1));
                    builder.AddEventHandler<OrderShippedHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await PublishOrderAsync(host, "o2").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(
            [
                ("o1", typeof(ShippingBatchHandler), 1),
                ("o2", typeof(ShippingBatchHandler), 1)
            ],
            host.Harness
                .Consumed<OrderPlaced>()
                .Select(c => (c.Message.OrderId, c.Handler, c.Attempt))
                .Order());
        Assert.Equal(
            new OrderShipped("o1 o2"),
            Assert.Single(host.Harness.Consumed<OrderShipped>()).Message);
    }

    [Fact]
    public async Task AdvanceAsync_Should_RunTheBatch_When_ItsTimeoutHasPassed()
    {
        // arrange
        var gates = new Gates();
        var host = await StartBatchHostAsync(new FakeTimeProvider(), gates, size: 2)
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        var afterTheWait = host.Harness.Consumed().Count;

        // act
        await host.Harness
            .AdvanceAsync(TimeSpan.FromMinutes(59), TestToken)
            .ConfigureAwait(false);
        var aMinuteEarly = host.Harness.Consumed().Count;
        await host.Harness
            .AdvanceAsync(TimeSpan.FromMinutes(1), TestToken)
            .ConfigureAwait(false);

        // assert
        Assert.Equal(0, afterTheWait);
        Assert.Equal(0, aMinuteEarly);
        Assert.Equal("o1", Assert.Single(host.Harness.Consumed<OrderPlaced>()).Message.OrderId);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_CoverTheBatch_When_TheTestMovesTheClockItself()
    {
        // arrange
        var gates = new Gates();
        var clock = new FakeTimeProvider();
        var host = await StartTimedHostAsync(
                clock,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    AddBatchHandler<HeldBatchHandler>(builder, 2, s_batchTimeout);
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        clock.Advance(s_batchTimeout);
        var wait = host.Harness.WaitUntilIdleAsync(TestToken);
        var completedBeforeTheBatchRan = wait.IsCompleted;
        gates.Release("o1");
        await wait.ConfigureAwait(false);

        // assert
        Assert.False(completedBeforeTheBatchRan);
        Assert.Equal("o1", Assert.Single(host.Harness.Consumed<OrderPlaced>()).Message.OrderId);
    }

    [Fact]
    public async Task Consumed_Should_HoldBothMessages_When_TheSecondFillsTheBatchAfterAWait()
    {
        // arrange
        var gates = new Gates();
        var clock = new FakeTimeProvider();
        var start = clock.GetUtcNow();
        var host = await StartBatchHostAsync(clock, gates, size: 2).ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        await PublishOrderAsync(host, "o2").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(
            ["o1", "o2"],
            host.Harness.Consumed<OrderPlaced>().Select(c => c.Message.OrderId).Order());
        Assert.Equal(["billed o1 o2"], gates.Handled);
        Assert.Equal(start, clock.GetUtcNow());
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_RunTheBatch_When_ItCollectsOnTheSystemClock()
    {
        // arrange
        var gates = new Gates();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    AddBatchHandler<OrderPlacedBatchHandler>(
                        builder,
                        2,
                        TimeSpan.FromMilliseconds(200));
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal("o1", Assert.Single(host.Harness.Consumed<OrderPlaced>()).Message.OrderId);
        Assert.Equal(["billed o1"], gates.Handled);
    }

    [Fact]
    public async Task Failed_Should_HoldEveryAttemptOfEveryMessage_When_ABatchAlwaysFails()
    {
        // arrange
        // The endpoint sees the failure of a batch wrapped, so the rule is for every exception.
        var host = await StartFailingBatchHostAsync(
                builder => builder.AddResilience(
                    policy => policy
                        .On<Exception>()
                        .Retry(1, TimeSpan.Zero, RetryBackoffType.Constant)))
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await PublishOrderAsync(host, "o2").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(
            [
                ("o1", typeof(FailingBatchHandler), 1, "declined"),
                ("o1", typeof(FailingBatchHandler), 2, "declined"),
                ("o2", typeof(FailingBatchHandler), 1, "declined"),
                ("o2", typeof(FailingBatchHandler), 2, "declined")
            ],
            host.Harness
                .Failed<OrderPlaced>()
                .Select(f => (f.Message.OrderId, f.Handler, f.Attempt, f.Exception.Message))
                .Order());
        Assert.Equal(
            [
                ("o1", typeof(FailingBatchHandler), "BatchProcessingException", "declined"),
                ("o2", typeof(FailingBatchHandler), "BatchProcessingException", "declined")
            ],
            host.Harness
                .DeadLettered<OrderPlaced>()
                .Select(
                    d => (
                        d.Message.OrderId,
                        d.Handler,
                        d.Exception.GetType().Name,
                        d.Exception.InnerException!.Message))
                .Order());
    }

    [Fact]
    public async Task Verify_Should_NameEachFailureOnce_When_NobodyReadAFailedBatch()
    {
        // arrange
        const string failed =
            "  HarnessContractTests.OrderPlaced  published outside a handler\n"
            + "  └─ FailingBatchHandler  failed, attempt 1\n"
            + "     System.InvalidOperationException: declined";
        var host = await StartFailingBatchHostAsync(static _ => { }).ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await PublishOrderAsync(host, "o2").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);
        var text = host.Harness.ToString();

        // assert
        Assert.Equal(
            FailuresNotRead + failed + "\n" + failed,
            WithoutStackTraces(error.Message));
        Assert.Equal(
            "HarnessContractTests.OrderPlaced  published\n"
            + "  {\"OrderId\":\"o1\"}\n"
            + "├─ FailingBatchHandler  failed, attempt 1\n"
            + "│    System.InvalidOperationException: declined\n"
            + "└─ moved to the error queue\n"
            + "HarnessContractTests.OrderPlaced  published\n"
            + "  {\"OrderId\":\"o2\"}\n"
            + "├─ FailingBatchHandler  failed, attempt 1\n"
            + "│    System.InvalidOperationException: declined\n"
            + "└─ moved to the error queue",
            text);
    }

    [Fact]
    public async Task ToString_Should_NameTheBatchHandler_When_ItPublishesAMessage()
    {
        // arrange
        var gates = new Gates();
        gates.Release("shipped o1 o2");
        var host = await StartTimedHostAsync(
                new FakeTimeProvider(),
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    AddBatchHandler<ShippingBatchHandler>(builder, 2, s_batchTimeout);
                    builder.AddEventHandler<OrderShippedHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await PublishOrderAsync(host, "o2").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        var text = host.Harness.ToString();

        // assert
        Assert.Equal(
            "HarnessContractTests.OrderPlaced  published\n"
            + "  {\"OrderId\":\"o1\"}\n"
            + "└─ ShippingBatchHandler  consumed, attempt 1\n"
            + "HarnessContractTests.OrderPlaced  published\n"
            + "  {\"OrderId\":\"o2\"}\n"
            + "└─ ShippingBatchHandler  consumed, attempt 1\n"
            + "HarnessContractTests.OrderShipped  published by ShippingBatchHandler\n"
            + "  {\"OrderId\":\"o1 o2\"}\n"
            + "└─ OrderShippedHandler  consumed, attempt 1",
            text);
    }

    [Fact]
    public async Task ResetAsync_Should_LeaveACleanHost_When_ABatchCollects()
    {
        // arrange
        var gates = new Gates();
        var host = await StartBatchHostAsync(new FakeTimeProvider(), gates, size: 2)
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        await host.Harness.ResetAsync(TestToken).ConfigureAwait(false);
        await host.Harness.AdvanceAsync(TimeSpan.FromHours(2), TestToken).ConfigureAwait(false);
        var handledAfterTheReset = gates.Handled;
        var consumedAfterTheReset = host.Harness.Consumed().Count;
        // The next batch must not hold the removed message.
        await PublishOrderAsync(host, "o2").ConfigureAwait(false);
        await PublishOrderAsync(host, "o3").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Empty(handledAfterTheReset);
        Assert.Equal(0, consumedAfterTheReset);
        Assert.Equal(["billed o2 o3"], gates.Handled);
    }

    [Fact]
    public async Task Consumed_Should_HoldOneEntryPerMessageAndHandler_When_TwoBatchHandlersRun()
    {
        // arrange
        var gates = new Gates();
        var host = await StartTimedHostAsync(
                new FakeTimeProvider(),
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    AddBatchHandler<OrderPlacedBatchHandler>(builder, 2, s_batchTimeout);
                    AddBatchHandler<AuditingBatchHandler>(builder, 2, s_batchTimeout);
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await PublishOrderAsync(host, "o2").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(
            [
                ("o1", nameof(AuditingBatchHandler), 1),
                ("o1", nameof(OrderPlacedBatchHandler), 1),
                ("o2", nameof(AuditingBatchHandler), 1),
                ("o2", nameof(OrderPlacedBatchHandler), 1)
            ],
            host.Harness
                .Consumed<OrderPlaced>()
                .Select(c => (c.Message.OrderId, c.Handler.Name, c.Attempt))
                .Order());
    }

    [Fact]
    public async Task Consumed_Should_HoldOneEntryPerMessageAndHandler_When_BatchHandlersShareAQueue()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var host = await StartSharedQueueBatchHostAsync(clock, new Timeline(clock))
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await PublishCreatedOrderAsync(host, "o1").ConfigureAwait(false);
        await PublishCreatedOrderAsync(host, "o2").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(
            [
                ("o1", nameof(FirstCreatedBatchHandler), 1),
                ("o1", nameof(SecondCreatedBatchHandler), 1),
                ("o2", nameof(FirstCreatedBatchHandler), 1),
                ("o2", nameof(SecondCreatedBatchHandler), 1)
            ],
            host.Harness
                .Consumed<OrderCreated>()
                .Where(c => c.Handler.Name.EndsWith("BatchHandler", StringComparison.Ordinal))
                .Select(c => (c.Message.OrderId, c.Handler.Name, c.Attempt))
                .Order());
    }

    // The second handler of the queue collects once the first one has run.
    [Fact]
    public async Task AdvanceAsync_Should_RunEachBatchAtItsDueTime_When_TheHandlersShareAQueue()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var timeline = new Timeline(clock);
        var host = await StartSharedQueueBatchHostAsync(clock, timeline)
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishCreatedOrderAsync(host, "o1").ConfigureAwait(false);

        // act
        await host.Harness.AdvanceAsync(TimeSpan.FromHours(3), TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(
            [TimeSpan.FromHours(1), TimeSpan.FromHours(2)],
            timeline.Entries.Select(e => e.At));
        Assert.Equal(
            ["first o1", "second o1"],
            timeline.Entries.Select(e => e.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AdvanceToNextRetryAsync_Should_RunTheBatchAtItsTime_When_ItIsDueFirst()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var timeline = new Timeline(clock);
        var host = await StartTimedHostAsync(
                clock,
                builder =>
                {
                    builder.Services.AddSingleton(timeline);
                    builder.AddResilience(
                        policy => policy
                            .On<InvalidOperationException>()
                            .Retry([TimeSpan.FromMinutes(10)]));
                    builder.AddEventHandler<TimedFailingOrderHandler>();
                    AddBatchHandler<TimedShippedBatchHandler>(
                        builder,
                        2,
                        TimeSpan.FromMinutes(5));
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host
            .RunAsync(bus => bus.PublishAsync(new OrderShipped("o2"), TestToken))
            .ConfigureAwait(false);

        // act
        await host.Harness
            .AdvanceToNextRetryAsync<OrderPlaced>(TestToken)
            .ConfigureAwait(false);

        // assert
        Assert.Equal(
            [
                ("o1", TimeSpan.Zero),
                ("shipped o2", TimeSpan.FromMinutes(5)),
                ("o1", TimeSpan.FromMinutes(10))
            ],
            timeline.Entries);
    }

    [Fact]
    public async Task AdvanceToNextRetryAsync_Should_ListTheBatch_When_OnlyABatchCollects()
    {
        // arrange
        var host = await StartBatchHostAsync(new FakeTimeProvider(), new Gates(), size: 2)
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);

        // act
        var error = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.AdvanceToNextRetryAsync<OrderPlaced>(TestToken))
            .ConfigureAwait(false);

        // assert
        Assert.Equal(
            "harness.AdvanceToNextRetryAsync<HarnessContractTests.OrderPlaced>() found no parked "
            + "retry of HarnessContractTests.OrderPlaced.\n"
            + "Parked instead:\n\n"
            + "  HarnessContractTests.OrderPlaced  batch, due in 1 h",
            error.Message);
        Assert.Empty(host.Harness.Consumed());
    }

    [Fact]
    public async Task Verify_Should_SayThatABatchCollects_When_ItCollectsOnTheSystemClock()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(new Gates());
                    builder.AddDiagnosticEventListener(recorder);
                    AddBatchHandler<OrderPlacedBatchHandler>(builder, 2, s_batchTimeout);
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await recorder
            .WaitAsync(MessageDeliveryKind.BatchWaiting, 1, TestToken)
            .ConfigureAwait(false);

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);

        // assert
        Assert.Equal(
            "The test ended while the host was still busy.\n\n"
            + "  HarnessContractTests.OrderPlaced  published outside a handler\n"
            + "  └─ OrderPlacedBatchHandler  collecting a batch, due in <time> s",
            RunningTime().Replace(error.Message, "<time> s"));
        await host.Harness.ResetAsync(TestToken).ConfigureAwait(false);
    }

    // A batch that is larger than the places of its endpoint cannot fill.
    [Fact]
    public async Task WaitUntilIdleAsync_Should_NameTheWaitingBatch_When_ItHoldsTheOnlyPlace()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var gates = new Gates();
        var host = await StartTimedHostAsync(
                clock,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.AddConvention(new OneDeliveryAtATime());
                    AddBatchHandler<OrderPlacedBatchHandler>(builder, 2, s_batchTimeout);
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        await PublishOrderAsync(host, "o2").ConfigureAwait(false);

        // act
        var error = await Assert
            .ThrowsAnyAsync<OperationCanceledException>(
                () => host.Harness.WaitUntilIdleAsync(new CancellationToken(true)))
            .ConfigureAwait(false);
        // The test moves the clock itself, which frees the place.
        clock.Advance(s_batchTimeout);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        var queue = host.Services
            .GetRequiredService<IMessagingRuntime>()
            .Transports
            .Single()
            .ReceiveEndpoints
            .Single(e => e.Kind == ReceiveEndpointKind.Default)
            .Name;
        Assert.Equal(
            "The wait was cancelled while the host was still busy.\n\n"
            + "  HarnessContractTests.OrderPlaced  published outside a handler\n"
            + $"  └─ collecting a batch, holds a place of '{queue}'\n"
            + "  HarnessContractTests.OrderPlaced  published outside a handler\n"
            + $"  └─ queued on '{queue}'",
            error.Message);
        Assert.Equal(["billed o1"], gates.Handled);
    }

    private static void AddBatchHandler<THandler>(
        IMessageBusHostBuilder builder,
        int size,
        TimeSpan timeout)
        where THandler : class, IBatchEventHandler
        => builder.AddBatchHandler<THandler>(
            o =>
            {
                o.MaxBatchSize = size;
                o.BatchTimeout = timeout;
            });

    private Task<HarnessHost> StartBatchHostAsync(FakeTimeProvider clock, Gates gates, int size)
        => StartTimedHostAsync(
            clock,
            builder =>
            {
                builder.Services.AddSingleton(gates);
                AddBatchHandler<OrderPlacedBatchHandler>(builder, size, s_batchTimeout);
            });

    // The batch handlers join the queue that the handlers of the topology have for the event.
    private Task<HarnessHost> StartSharedQueueBatchHostAsync(
        FakeTimeProvider clock,
        Timeline timeline)
        => StartHostAsync(
            ContractTopology.SharedQueue,
            builder =>
            {
                builder.Services.AddSingleton<TimeProvider>(clock);
                builder.Services.AddSingleton(timeline);
                builder.Services.AddSingleton(new TransportContractTests.Outage());
                builder.AddEventHandler<TransportContractTests.FirstOrderHandler>();
                builder.AddEventHandler<TransportContractTests.OutageOrderHandler>();
                builder.AddConsumer<TransportContractTests.OrderErrorConsumer>();
                AddBatchHandler<FirstCreatedBatchHandler>(builder, 2, s_batchTimeout);
                AddBatchHandler<SecondCreatedBatchHandler>(builder, 2, s_batchTimeout);
            });

    private Task<HarnessHost> StartFailingBatchHostAsync(Action<IMessageBusHostBuilder> configure)
        => StartTimedHostAsync(
            new FakeTimeProvider(),
            builder =>
            {
                builder.AddConvention(new ErrorQueueForEveryEndpoint());
                configure(builder);
                AddBatchHandler<FailingBatchHandler>(builder, 2, s_batchTimeout);
            });

    private static string OrderIdsOf(IMessageBatch<OrderPlaced> batch)
        => string.Join(' ', batch.Select(o => o.OrderId).Order(StringComparer.Ordinal));

    public sealed class OrderPlacedBatchHandler(Gates gates) : IBatchEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(
            IMessageBatch<OrderPlaced> batch,
            CancellationToken cancellationToken)
        {
            gates.Record($"billed {OrderIdsOf(batch)}");
            return default;
        }
    }

    public sealed class AuditingBatchHandler(Gates gates) : IBatchEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(
            IMessageBatch<OrderPlaced> batch,
            CancellationToken cancellationToken)
        {
            gates.Record($"audited {OrderIdsOf(batch)}");
            return default;
        }
    }

    public sealed class ShippingBatchHandler(IMessageBus bus) : IBatchEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(
            IMessageBatch<OrderPlaced> batch,
            CancellationToken cancellationToken)
            => bus.PublishAsync(new OrderShipped(OrderIdsOf(batch)), cancellationToken);
    }

    // Holds each batch under the id of its first message.
    public sealed class HeldBatchHandler(Gates gates) : IBatchEventHandler<OrderPlaced>
    {
        public async ValueTask HandleAsync(
            IMessageBatch<OrderPlaced> batch,
            CancellationToken cancellationToken)
            => await gates
                .HoldAsync(batch[0].OrderId, $"held {batch[0].OrderId}", cancellationToken)
                .ConfigureAwait(false);
    }

    public sealed class FailingBatchHandler : IBatchEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(
            IMessageBatch<OrderPlaced> batch,
            CancellationToken cancellationToken)
            => throw new InvalidOperationException("declined");
    }

    public sealed class TimedShippedBatchHandler(Timeline timeline)
        : IBatchEventHandler<OrderShipped>
    {
        public ValueTask HandleAsync(
            IMessageBatch<OrderShipped> batch,
            CancellationToken cancellationToken)
        {
            timeline.Record($"shipped {batch[0].OrderId}");
            return default;
        }
    }

    public sealed class FirstCreatedBatchHandler(Timeline timeline)
        : IBatchEventHandler<OrderCreated>
    {
        public ValueTask HandleAsync(
            IMessageBatch<OrderCreated> batch,
            CancellationToken cancellationToken)
        {
            timeline.Record($"first {batch[0].OrderId}");
            return default;
        }
    }

    public sealed class SecondCreatedBatchHandler(Timeline timeline)
        : IBatchEventHandler<OrderCreated>
    {
        public ValueTask HandleAsync(
            IMessageBatch<OrderCreated> batch,
            CancellationToken cancellationToken)
        {
            timeline.Record($"second {batch[0].OrderId}");
            return default;
        }
    }

    // Not every transport gives a queue an error queue by convention.
    private sealed class ErrorQueueForEveryEndpoint
        : IEndpointConfigurationConvention<ReceiveEndpointConfiguration>
    {
        public void Configure(
            IMessagingConfigurationContext context,
            MessagingTransport transport,
            ReceiveEndpointConfiguration configuration)
        {
            if (configuration.Kind == ReceiveEndpointKind.Default)
            {
                var feature = configuration.Features.GetOrSet<ReceiveFaultEndpointFeature>();
                feature.Address ??= new Uri($"{transport.Schema}:///q/harness_error");
            }
        }
    }
}
