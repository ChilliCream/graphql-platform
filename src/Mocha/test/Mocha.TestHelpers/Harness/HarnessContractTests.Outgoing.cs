using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Events;
using Mocha.Middlewares;
using Mocha.Testing;
using Xunit;

namespace Mocha.TestHelpers;

public abstract partial class HarnessContractTests
{
    [Theory]
    [InlineData(nameof(IMessageBus.PublishAsync), 1, 0, 0, 0, 0)]
    [InlineData(nameof(IMessageBus.SendAsync), 0, 1, 0, 0, 0)]
    [InlineData(nameof(IMessageBus.RequestAsync), 0, 0, 1, 0, 0)]
    [InlineData(nameof(IMessageBus.SchedulePublishAsync), 0, 0, 0, 1, 0)]
    [InlineData(nameof(IMessageBus.ScheduleSendAsync), 0, 0, 0, 1, 0)]
    [InlineData(nameof(IMessageBus.ReplyAsync), 0, 0, 0, 0, 1)]
    public async Task Lists_Should_HoldOneEntryInItsList_When_ABusMethodIsCalled(
        string method,
        int published,
        int sent,
        int requested,
        int scheduled,
        int replied)
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.AddEventHandler<ShipOrderHandler>();
                    builder.AddRequestHandler<CancelOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var replyQueue = ReplyQueueOf(host);

        // act
        await host
            .RunAsync(
                async bus =>
                {
                    var due = DateTimeOffset.UtcNow.AddDays(1);
                    var call = method switch
                    {
                        nameof(IMessageBus.PublishAsync) =>
                            bus.PublishAsync(new OrderPlaced("o1"), TestToken),
                        nameof(IMessageBus.SendAsync) =>
                            bus.SendAsync(new ShipOrder("o1"), TestToken),
                        nameof(IMessageBus.RequestAsync) =>
                            bus.RequestAsync(new CancelOrder("o1"), TestToken),
                        nameof(IMessageBus.SchedulePublishAsync) => Ignore(
                            bus.SchedulePublishAsync(new OrderPlaced("o1"), due, TestToken)),
                        nameof(IMessageBus.ScheduleSendAsync) => Ignore(
                            bus.ScheduleSendAsync(new ShipOrder("o1"), due, TestToken)),
                        _ => bus.ReplyAsync(
                            new ChargeCardResponse("o1"),
                            new ReplyOptions
                            {
                                ReplyAddress = replyQueue,
                                CorrelationId = Guid.NewGuid().ToString()
                            },
                            TestToken)
                    };
                    await call.ConfigureAwait(false);
                })
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal((published, sent, requested, scheduled, replied), CountsOf(host.Harness));
    }

    [Fact]
    public async Task Published_Should_HoldTheObjectAndAnOwnedEnvelope_When_MoreIsPublished()
    {
        // arrange
        var host = await StartHostAsync(ContractTopology.Conventions, static _ => { })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var order = new OrderPlaced("o1");

        // act
        await host
            .RunAsync(bus => bus.PublishAsync(order, TestToken))
            .ConfigureAwait(false);
        await PublishOrderAsync(host, "o2").ConfigureAwait(false);
        await PublishOrderAsync(host, "o3").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        var published = host.Harness.Published<OrderPlaced>();
        Assert.Same(order, published[0].Message);
        Assert.False(published[0].ViaOutbox);
        Assert.Equal(["o1", "o2", "o3"], published.Select(p => OrderIdOf(p.Envelope)));
    }

    [Fact]
    public async Task Requested_Should_ShareTheCorrelationId_When_ARequestIsAnswered()
    {
        // arrange
        var gates = new Gates();
        gates.Release("charge o1");
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.AddRequestHandler<ChargeCardHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var request = new ChargeCardRequest("o1");
        ChargeCardResponse? response = null;

        // act
        await host
            .RunAsync(
                async bus => response = await bus
                    .RequestAsync(request, TestToken)
                    .ConfigureAwait(false))
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        var requested = Assert.Single(host.Harness.Requested<ChargeCardRequest>());
        var replied = Assert.Single(host.Harness.Replied<ChargeCardResponse>());
        Assert.Equal(requested.Envelope.CorrelationId, replied.Envelope.CorrelationId);
        Assert.Same(request, requested.Message);
        Assert.Equal(response, replied.Message);
    }

    [Fact]
    public async Task Replied_Should_BeEmpty_When_TheRequestHasNoResponseType()
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder => builder.AddRequestHandler<CancelOrderHandler>())
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await host
            .RunAsync(
                async bus => await bus
                    .RequestAsync(new CancelOrder("o1"), TestToken)
                    .ConfigureAwait(false))
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Empty(host.Harness.Replied());
        Assert.Empty(host.Harness.Replied<object>());
        Assert.Single(host.Harness.Requested<CancelOrder>());
    }

    [Fact]
    public async Task Replied_Should_BeEmpty_When_TheRequestHandlerFails()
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
        Assert.Empty(host.Harness.Replied());
        Assert.Empty(host.Harness.Replied<object>());
        Assert.Single(host.Harness.Requested<CancelOrder>());
    }

    [Fact]
    public async Task Published_Should_MatchByAssignability_When_ReadAsABaseTypeOrAnInterface()
    {
        // arrange
        var host = await StartHostAsync(ContractTopology.Conventions, static _ => { })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await host
            .RunAsync(
                async bus =>
                {
                    await bus
                        .PublishAsync(new OrderCancelled("o1"), TestToken)
                        .ConfigureAwait(false);
                    await bus
                        .PublishAsync(new OrderReturned("o2"), TestToken)
                        .ConfigureAwait(false);
                    await bus
                        .PublishAsync(new OrderPlaced("o3"), TestToken)
                        .ConfigureAwait(false);
                })
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(
            ["o1", "o2"],
            host.Harness.Published<OrderEvent>().Select(p => p.Message.OrderId));
        Assert.Equal(
            ["o1"],
            host.Harness.Published<IAuditedEvent>().Select(p => p.Message.OrderId));
        Assert.Equal(
            [typeof(OrderCancelled), typeof(OrderReturned), typeof(OrderPlaced)],
            host.Harness.Published().Select(p => p.Message.GetType()));
    }

    // Nothing consumes the message, so on PostgreSQL the scheduling reaches no queue.
    [Theory]
    [InlineData(nameof(IMessageBus.SchedulePublishAsync))]
    [InlineData(nameof(IMessageBus.ScheduleSendAsync))]
    [InlineData(nameof(IMessageBus.SendAsync))]
    [InlineData(nameof(IMessageBus.RequestAsync))]
    public async Task Scheduled_Should_HoldTheOnlyEntry_When_ACallSetsAScheduledTime(string method)
    {
        // arrange
        var host = await StartHostAsync(ContractTopology.Conventions, static _ => { })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var due = DateTimeOffset.UtcNow.AddDays(1);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var options = new SendOptions { ScheduledTime = due };

        // act
        // A request waits for its response, which cannot come before the request is due.
        var call = host.RunAsync(
            async bus =>
            {
                var sending = method switch
                {
                    nameof(IMessageBus.SchedulePublishAsync) => Ignore(
                        bus.SchedulePublishAsync(new ShipOrder("o1"), due, cancellation.Token)),
                    nameof(IMessageBus.ScheduleSendAsync) => Ignore(
                        bus.ScheduleSendAsync(new ShipOrder("o1"), due, cancellation.Token)),
                    nameof(IMessageBus.SendAsync) =>
                        bus.SendAsync(new ShipOrder("o1"), options, cancellation.Token),
                    _ => bus.RequestAsync(
                        new ShipOrder("o1"),
                        options,
                        cancellation.Token)
                };
                await sending.ConfigureAwait(false);
            });
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        var scheduled = Assert.Single(host.Harness.Scheduled<ShipOrder>());
        Assert.Equal(due, scheduled.ScheduledTime);
        Assert.Equal((0, 0, 0, 1, 0), CountsOf(host.Harness));
        await cancellation.CancelAsync().ConfigureAwait(false);
        await call.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    [Fact]
    public async Task Scheduled_Should_KeepTheOnlyEntry_When_TheMessageIsDelivered()
    {
        // arrange
        var gates = new Gates();
        gates.Release("shipped o1");
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.AddDiagnosticEventListener(recorder);
                    builder.AddEventHandler<OrderShippedHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await host
            .RunAsync(
                async bus => await bus
                    .SchedulePublishAsync(
                        new OrderShipped("o1"),
                        DateTimeOffset.UtcNow,
                        TestToken)
                    .ConfigureAwait(false))
            .ConfigureAwait(false);
        await recorder
            .WaitAsync(MessageDeliveryKind.Acknowledged, 1, TestToken)
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(["shipped o1"], gates.Handled);
        Assert.Equal((0, 0, 0, 1, 0), CountsOf(host.Harness));
    }

    [Fact]
    public async Task Published_Should_HoldOneEntry_When_TheMessageEndsInTheErrorQueue()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
                ContractTopology.UnconsumedErrorQueue,
                builder =>
                {
                    builder.AddDiagnosticEventListener(recorder);
                    builder.AddResilience(
                        policy => policy
                            .On<InvalidOperationException>()
                            .Redeliver([TimeSpan.Zero]));
                    builder.AddEventHandler<TransportContractTests.FailingOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await host
            .RunAsync(
                bus => bus.PublishAsync(new OrderCreated { OrderId = "o1" }, TestToken))
            .ConfigureAwait(false);
        await recorder
            .WaitAsync(MessageDeliveryKind.DeadLettered, 1, TestToken)
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Single(recorder.Of(MessageDeliveryKind.Redelivered));
        Assert.Equal((1, 0, 0, 0, 0), CountsOf(host.Harness));
    }

    [Fact]
    public async Task Sent_Should_HoldOneEntry_When_TheMessageEndsInTheSkippedQueue()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
                ContractTopology.UnconsumedErrorQueue,
                builder =>
                {
                    builder.AddDiagnosticEventListener(recorder);
                    builder.AddEventHandler<TransportContractTests.FailingOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        // The queue has a handler, but not one for this message.
        var queue = host.Services
            .GetRequiredService<IMessagingRuntime>()
            .Transports
            .Single()
            .ReceiveEndpoints
            .Single(e => e.Kind == ReceiveEndpointKind.Default)
            .Source
            .Address;

        // act
        await host
            .RunAsync(
                bus => bus.SendAsync(
                    new ProcessPayment { OrderId = "o1", Amount = 1 },
                    new SendOptions { Endpoint = queue },
                    TestToken))
            .ConfigureAwait(false);
        await recorder
            .WaitAsync(MessageDeliveryKind.Skipped, 1, TestToken)
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal((0, 1, 0, 0, 0), CountsOf(host.Harness));
    }

    [Fact]
    public async Task Published_Should_BeEmpty_When_TheSendFails()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.AddDiagnosticEventListener(recorder);
                    builder.AddEventHandler<OrderShippedHandler>();
                    builder.Services.AddSingleton(new Gates());
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);

        // act
        await Assert
            .ThrowsAnyAsync<OperationCanceledException>(
                () => host.RunAsync(
                    bus => bus.PublishAsync(
                        new OrderShipped("o1"),
                        new CancellationToken(canceled: true))))
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Single(recorder.Of(MessageDeliveryKind.TransportFailed));
        Assert.Empty(host.Harness.Published());
    }

    [Fact]
    public async Task Lists_Should_Throw_When_AHandlerIsStillRunning()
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
        var harness = host.Harness;
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await gates.Started("o1").WaitAsync(TestToken).ConfigureAwait(false);
        const string type = "HarnessContractTests.OrderPlaced";
        (string Call, Func<object> Read)[] lists =
        [
            ($"harness.Published<{type}>", harness.Published<OrderPlaced>),
            ($"harness.Sent<{type}>", harness.Sent<OrderPlaced>),
            ($"harness.Requested<{type}>", harness.Requested<OrderPlaced>),
            ($"harness.Scheduled<{type}>", harness.Scheduled<OrderPlaced>),
            ($"harness.Replied<{type}>", harness.Replied<OrderPlaced>),
            ("harness.Published", harness.Published),
            ("harness.Sent", harness.Sent),
            ("harness.Requested", harness.Requested),
            ("harness.Scheduled", harness.Scheduled),
            ("harness.Replied", harness.Replied),
            ($"harness.Consumed<{type}>", harness.Consumed<OrderPlaced>),
            ($"harness.Failed<{type}>", harness.Failed<OrderPlaced>),
            ($"harness.DeadLettered<{type}>", harness.DeadLettered<OrderPlaced>),
            ("harness.Consumed", harness.Consumed),
            ("harness.Failed", harness.Failed),
            ("harness.DeadLettered", harness.DeadLettered)
        ];

        // act
        var messages = lists
            .Select(l => Assert.Throws<MessageBusTestHarnessException>(l.Read).Message)
            .Select(m => RunningTime().Replace(m, "<time> s"))
            .ToArray();

        // assert
        Assert.Equal(
            lists.Select(
                l => $"{l.Call}() was read while the host was still busy.\n"
                    + "Await harness.WaitUntilIdleAsync first.\n\n"
                    + $"  {type}  published outside a handler\n"
                    + "  └─ HeldOrderHandler  running for <time> s, attempt 1"),
            messages);
        gates.Release("o1");
        await harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
    }

    [Fact]
    public async Task Published_Should_NotChangeAReadList_When_MoreIsPublished()
    {
        // arrange
        var host = await StartHostAsync(ContractTopology.Conventions, static _ => { })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        var first = host.Harness.Published<OrderPlaced>();

        // act
        await PublishOrderAsync(host, "o2").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        var second = host.Harness.Published<OrderPlaced>();

        // assert
        Assert.Equal(["o1"], first.Select(p => p.Message.OrderId));
        Assert.Equal(["o1", "o2"], second.Select(p => p.Message.OrderId));
    }

    private static (int Published, int Sent, int Requested, int Scheduled, int Replied) CountsOf(
        MessageBusTestHarness harness)
        => (
            harness.Published().Count,
            harness.Sent().Count,
            harness.Requested().Count,
            harness.Scheduled().Count,
            harness.Replied().Count);

    private static Uri ReplyQueueOf(HarnessHost host)
        => host.Services
            .GetRequiredService<IMessagingRuntime>()
            .Transports
            .Single()
            .ReplyReceiveEndpoint!
            .Source
            .Address;

    private static string? OrderIdOf(MessageEnvelope envelope)
    {
        using var body = JsonDocument.Parse(envelope.Body);
        return body.RootElement.GetProperty("OrderId").GetString();
    }

    private static async ValueTask Ignore(ValueTask<SchedulingResult> scheduling)
        => await scheduling.ConfigureAwait(false);

    public interface IAuditedEvent
    {
        string OrderId { get; }
    }

    public abstract record OrderEvent(string OrderId);

    public sealed record OrderCancelled(string OrderId) : OrderEvent(OrderId), IAuditedEvent;

    public sealed record OrderReturned(string OrderId) : OrderEvent(OrderId);

    public sealed record ShipOrder(string OrderId);

    public sealed record CancelOrder(string OrderId);

    public sealed class ShipOrderHandler : IEventHandler<ShipOrder>
    {
        public ValueTask HandleAsync(ShipOrder message, CancellationToken cancellationToken)
            => default;
    }

    public sealed class CancelOrderHandler : IEventRequestHandler<CancelOrder>
    {
        public ValueTask HandleAsync(CancelOrder request, CancellationToken cancellationToken)
            => default;
    }

    public sealed class FailingCancelOrderHandler : IEventRequestHandler<CancelOrder>
    {
        public ValueTask HandleAsync(CancelOrder request, CancellationToken cancellationToken)
            => throw new InvalidOperationException("declined");
    }
}
