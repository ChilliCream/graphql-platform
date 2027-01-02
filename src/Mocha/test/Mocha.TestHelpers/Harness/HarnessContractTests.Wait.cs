using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Testing;
using Xunit;

namespace Mocha.TestHelpers;

public abstract partial class HarnessContractTests
{
    private const string UnansweredOutsideAHandler =
        "HarnessContractTests.ChargeCardRequest was sent outside a handler, but nothing answers "
        + "it:\nno handler in 'orders', and no "
        + "harness.On<HarnessContractTests.ChargeCardRequest>() in this test.";

    private const string UnansweredByAHandler =
        "HarnessContractTests.ChargeCardRequest was sent by ChargingOrderHandler, but nothing "
        + "answers it:\nno handler in 'orders', and no "
        + "harness.On<HarnessContractTests.ChargeCardRequest>() in this test.";

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Wait_When_OneSubscriberIsStillRunning()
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
                    builder.AddEventHandler<HeldOrderHandler>();
                    builder.AddEventHandler<BillingOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await gates.Started("o1").WaitAsync(TestToken).ConfigureAwait(false);
        await recorder
            .WaitAsync(MessageDeliveryKind.Acknowledged, 1, TestToken)
            .ConfigureAwait(false);

        // act
        var wait = host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.False(wait.IsCompleted);
        gates.Release("o1");
        await wait.ConfigureAwait(false);
        Assert.Equal(["billed o1", "held o1"], gates.Handled.Order());
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_CoverTheFurtherMessage_When_AHandlerPublishes()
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
                    builder.AddEventHandler<ShippingOrderHandler>();
                    builder.AddEventHandler<OrderShippedHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await gates.Started("o1").WaitAsync(TestToken).ConfigureAwait(false);
        var wait = host.Harness.WaitUntilIdleAsync(TestToken);

        // act
        gates.Release("o1");
        await gates.Started("shipped o1").WaitAsync(TestToken).ConfigureAwait(false);
        await recorder
            .WaitAsync(MessageDeliveryKind.Acknowledged, 1, TestToken)
            .ConfigureAwait(false);

        // assert
        Assert.False(wait.IsCompleted);
        gates.Release("shipped o1");
        await wait.ConfigureAwait(false);
        Assert.Equal(["held o1", "shipped o1"], gates.Handled);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_CoverTheReply_When_AHandlerSendsARequest()
    {
        // arrange
        var gates = new Gates();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.AddEventHandler<ChargingOrderHandler>();
                    builder.AddRequestHandler<ChargeCardHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        gates.Release("o1");
        await gates.Started("charge o1").WaitAsync(TestToken).ConfigureAwait(false);
        var wait = host.Harness.WaitUntilIdleAsync(TestToken);

        // act
        var completedBeforeTheReply = wait.IsCompleted;
        gates.Release("charge o1");
        await wait.ConfigureAwait(false);

        // assert
        Assert.False(completedBeforeTheReply);
        Assert.Equal(["held o1", "charge o1", "charged o1"], gates.Handled);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_CoverAllAttempts_When_ARetryIsDelayed()
    {
        // arrange
        var gates = new Gates();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.AddResilience(
                        policy => policy
                            .On<InvalidOperationException>()
                            .Retry(2, TimeSpan.FromMilliseconds(10), RetryBackoffType.Constant));
                    builder.AddEventHandler<TwiceFailingOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        var wait = host.Harness.WaitUntilIdleAsync(TestToken);

        // act
        await gates.Started("o1").WaitAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.False(wait.IsCompleted);
        gates.Release("o1");
        await wait.ConfigureAwait(false);
        Assert.Equal(["failed o1", "failed o1", "held o1"], gates.Handled);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Return_When_ARetryWaitsOnATestClock()
    {
        // arrange
        var gates = new Gates();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.Services.AddSingleton<TimeProvider>(new FakeTimeProvider());
                    builder.AddResilience(
                        policy => policy
                            .On<InvalidOperationException>()
                            .Retry(1, TimeSpan.FromHours(1), RetryBackoffType.Constant));
                    builder.AddEventHandler<FailingPlacedOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);

        // act
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(["failed o1"], gates.Handled);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Return_When_MessagesAreDueInOneDay()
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
                    builder.AddResilience(
                        policy => policy
                            .On<InvalidOperationException>()
                            .Redeliver([TimeSpan.FromDays(1)]));
                    builder.AddEventHandler<FailingPlacedOrderHandler>();
                    builder.AddEventHandler<OrderShippedHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await host
            .RunAsync(
                async bus => await bus
                    .SchedulePublishAsync(
                        new OrderShipped("o2"),
                        DateTimeOffset.UtcNow.AddDays(1),
                        TestToken)
                    .ConfigureAwait(false))
            .ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await recorder
            .WaitAsync(MessageDeliveryKind.Redelivered, 1, TestToken)
            .ConfigureAwait(false);

        // act
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(["failed o1"], gates.Handled);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Return_When_NothingConsumesTheMessages()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
                ContractTopology.UnconsumedQueue,
                builder => builder.AddDiagnosticEventListener(recorder))
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await host
            .RunAsync(
                async bus =>
                {
                    await bus
                        .SendAsync(new ProcessPayment { OrderId = "o1", Amount = 1 }, TestToken)
                        .ConfigureAwait(false);
                    await bus
                        .PublishAsync(new OrderPlaced("o2"), TestToken)
                        .ConfigureAwait(false);
                })
            .ConfigureAwait(false);

        // act
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(
            [$"/q/{TransportContractTests.UnconsumedQueue}"],
            recorder.Of(MessageDeliveryKind.Enqueued).Select(f => f.Queue));
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_CoverTheMessage_When_ABackgroundTaskPublishes()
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
                    builder.AddEventHandler<HeldOrderHandler>();
                    builder.AddEventHandler<OrderShippedHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await gates.Started("o1").WaitAsync(TestToken).ConfigureAwait(false);
        var wait = host.Harness.WaitUntilIdleAsync(TestToken);

        // act
        await Task
            .Run(
                () => host.RunAsync(bus => bus.PublishAsync(new OrderShipped("o2"), TestToken)),
                TestToken)
            .ConfigureAwait(false);
        await gates.Started("shipped o2").WaitAsync(TestToken).ConfigureAwait(false);
        gates.Release("o1");
        await recorder
            .WaitAsync(MessageDeliveryKind.Acknowledged, 1, TestToken)
            .ConfigureAwait(false);

        // assert
        Assert.False(wait.IsCompleted);
        gates.Release("shipped o2");
        await wait.ConfigureAwait(false);
        Assert.Equal(["held o1", "shipped o2"], gates.Handled);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_CoverBothCopies_When_TheyHaveOneMessageId()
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
                    builder.AddEventHandler<HeldOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await PublishOrderAsync(host, "o2").ConfigureAwait(false);
        await gates.Started("o1").WaitAsync(TestToken).ConfigureAwait(false);
        var wait = host.Harness.WaitUntilIdleAsync(TestToken);

        // act
        gates.Release("o1");
        await gates.Started("o2").WaitAsync(TestToken).ConfigureAwait(false);
        await recorder
            .WaitAsync(MessageDeliveryKind.Acknowledged, 1, TestToken)
            .ConfigureAwait(false);

        // assert
        Assert.False(wait.IsCompleted);
        gates.Release("o2");
        await wait.ConfigureAwait(false);
        Assert.Equal(["held o1", "held o2"], gates.Handled);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_ListTheBusyWork_When_ItIsCancelled()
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
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var wait = host.Harness.WaitUntilIdleAsync(cancellation.Token);

        // act
        await cancellation.CancelAsync().ConfigureAwait(false);
        var error = await Assert
            .ThrowsAsync<OperationCanceledException>(() => wait)
            .ConfigureAwait(false);

        // assert
        Assert.Equal(
            "The wait was cancelled while the host was still busy.\n\n"
            + "  HarnessContractTests.OrderPlaced  published outside a handler\n"
            + "  └─ HeldOrderHandler  running for <time> s, attempt 1",
            RunningTime().Replace(error.Message, "<time> s"));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        gates.Release("o1");
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Fail_When_ARequestOutsideAHandlerHasNoHandler()
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder => builder.Host(info => info.ServiceName("orders")))
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var request = host.RunAsync(
            async bus => await bus
                .RequestAsync(new ChargeCardRequest("o1"), cancellation.Token)
                .ConfigureAwait(false));

        // act
        var error = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.WaitUntilIdleAsync(TestToken))
            .ConfigureAwait(false);
        var second = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.WaitUntilIdleAsync(TestToken))
            .ConfigureAwait(false);

        // assert
        Assert.Equal(UnansweredOutsideAHandler, error.Message);
        Assert.Equal(UnansweredOutsideAHandler, second.Message);
        await cancellation.CancelAsync().ConfigureAwait(false);
        await Assert
            .ThrowsAnyAsync<OperationCanceledException>(() => request)
            .ConfigureAwait(false);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_FailRunningWait_When_AHandlerRequestIsUnanswered()
    {
        // arrange
        var gates = new Gates();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Host(info => info.ServiceName("orders"));
                    builder.Services.AddSingleton(gates);
                    builder.AddEventHandler<ChargingOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await gates.Started("o1").WaitAsync(TestToken).ConfigureAwait(false);
        var wait = host.Harness.WaitUntilIdleAsync(TestToken);

        // act
        gates.Release("o1");
        var error = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(() => wait)
            .ConfigureAwait(false);
        var later = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.WaitUntilIdleAsync(TestToken))
            .ConfigureAwait(false);

        // assert
        Assert.Equal(UnansweredByAHandler, error.Message);
        Assert.Equal(UnansweredByAHandler, later.Message);
        await gates.CancelRequestsAsync().ConfigureAwait(false);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Fail_When_ARequestIsSkipped()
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
        var runtime = host.Services.GetRequiredService<IMessagingRuntime>();
        // The queue has a handler, but not one for this request, and it has an error queue.
        var queue = runtime
            .Transports
            .Single()
            .ReceiveEndpoints
            .Single(e => e.Kind == ReceiveEndpointKind.Default)
            .Source
            .Address;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var request = host.RunAsync(
            async bus => await bus
                .RequestAsync(
                    new ProcessPayment { OrderId = "o1", Amount = 1 },
                    new SendOptions { Endpoint = queue },
                    cancellation.Token)
                .ConfigureAwait(false));

        // act
        var error = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.WaitUntilIdleAsync(TestToken))
            .ConfigureAwait(false);

        // assert
        Assert.Equal(
            "ProcessPayment was sent outside a handler, but nothing answers it:\n"
            + "no handler in 'orders', and no harness.On<ProcessPayment>() in this test.",
            error.Message);
        await cancellation.CancelAsync().ConfigureAwait(false);
        await Assert
            .ThrowsAnyAsync<OperationCanceledException>(() => request)
            .ConfigureAwait(false);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdvanceAsync_Should_Fail_When_AScheduledRequestThatNothingAnswersIsDue(
        bool hasCopy)
    {
        // arrange
        var clock = new FakeTimeProvider();
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
                ContractTopology.UnconsumedQueue,
                builder =>
                {
                    builder.Services.AddSingleton<TimeProvider>(clock);
                    builder.AddDiagnosticEventListener(recorder);
                    builder.Host(info => info.ServiceName("orders"));
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var transport = host.Services
            .GetRequiredService<IMessagingRuntime>()
            .Transports
            .Single();
        var options = new SendOptions
        {
            ScheduledTime = clock.GetUtcNow().AddHours(1),
            // A topic that no queue is bound to takes no copy of the message.
            Endpoint = hasCopy ? null : new Uri($"{transport.Schema}:///t/unbound")
        };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var request = host.RunAsync(
            async bus => await bus
                .RequestAsync(
                    new ProcessPayment { OrderId = "o1", Amount = 1 },
                    options,
                    cancellation.Token)
                .ConfigureAwait(false));
        await recorder
            .WaitAsync(MessageDeliveryKind.Scheduled, 1, TestToken)
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        var error = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.AdvanceAsync(TimeSpan.FromHours(1), TestToken))
            .ConfigureAwait(false);

        // assert
        Assert.Equal(
            "ProcessPayment was sent outside a handler, but nothing answers it:\n"
            + "no handler in 'orders', and no harness.On<ProcessPayment>() in this test.",
            error.Message);
        await cancellation.CancelAsync().ConfigureAwait(false);
        await Assert.ThrowsAnyAsync<Exception>(() => request).ConfigureAwait(false);
    }

    [Fact]
    public async Task AdvanceAsync_Should_Pass_When_AScheduledRequestWasCancelled()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
                ContractTopology.UnconsumedQueue,
                builder =>
                {
                    builder.Services.AddSingleton<TimeProvider>(clock);
                    builder.AddDiagnosticEventListener(recorder);
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var options = new SendOptions { ScheduledTime = clock.GetUtcNow().AddHours(1) };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var request = host.RunAsync(
            async bus => await bus
                .RequestAsync(
                    new ProcessPayment { OrderId = "o1", Amount = 1 },
                    options,
                    cancellation.Token)
                .ConfigureAwait(false));
        await recorder
            .WaitAsync(MessageDeliveryKind.Scheduled, 1, TestToken)
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        // A request returns no token, so the test takes it from what the bus reports.
        var token = Assert.Single(recorder.Of(MessageDeliveryKind.Scheduled)).Token!;
        var cancelled = false;
        await host.RunAsync(
                async bus => cancelled = await bus
                    .CancelScheduledMessageAsync(token, TestToken)
                    .ConfigureAwait(false))
            .ConfigureAwait(false);

        // act
        await host.Harness.AdvanceAsync(TimeSpan.FromHours(1), TestToken).ConfigureAwait(false);

        // assert
        Assert.True(cancelled);
        host.Harness.Verify();
        await cancellation.CancelAsync().ConfigureAwait(false);
        await Assert.ThrowsAnyAsync<Exception>(() => request).ConfigureAwait(false);
    }

    [GeneratedRegex(@"\d+\.\d s")]
    private static partial Regex RunningTime();

    private static Task PublishOrderAsync(HarnessHost host, string orderId)
        => host.RunAsync(bus => bus.PublishAsync(new OrderPlaced(orderId), TestToken));

    public sealed record OrderPlaced(string OrderId);

    public sealed record OrderShipped(string OrderId);

    public sealed record ChargeCardRequest(string OrderId) : IEventRequest<ChargeCardResponse>;

    public sealed record ChargeCardResponse(string OrderId);

    public sealed class HeldOrderHandler(Gates gates) : IEventHandler<OrderPlaced>
    {
        public async ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
            => await gates
                .HoldAsync(message.OrderId, $"held {message.OrderId}", cancellationToken)
                .ConfigureAwait(false);
    }

    public sealed class BillingOrderHandler(Gates gates) : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            gates.Record($"billed {message.OrderId}");
            return default;
        }
    }

    public sealed class ShippingOrderHandler(Gates gates, IMessageBus bus)
        : IEventHandler<OrderPlaced>
    {
        public async ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            await gates
                .HoldAsync(message.OrderId, $"held {message.OrderId}", cancellationToken)
                .ConfigureAwait(false);
            await bus
                .PublishAsync(new OrderShipped(message.OrderId), cancellationToken)
                .ConfigureAwait(false);
        }
    }

    public sealed class OrderShippedHandler(Gates gates) : IEventHandler<OrderShipped>
    {
        public async ValueTask HandleAsync(
            OrderShipped message,
            CancellationToken cancellationToken)
        {
            var name = $"shipped {message.OrderId}";
            await gates.HoldAsync(name, name, cancellationToken).ConfigureAwait(false);
        }
    }

    public sealed class ChargingOrderHandler(Gates gates, IMessageBus bus)
        : IEventHandler<OrderPlaced>
    {
        public async ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            await gates
                .HoldAsync(message.OrderId, $"held {message.OrderId}", cancellationToken)
                .ConfigureAwait(false);
            var response = await bus
                .RequestAsync(new ChargeCardRequest(message.OrderId), gates.RequestToken)
                .ConfigureAwait(false);
            gates.Record($"charged {response.OrderId}");
        }
    }

    public sealed class ChargeCardHandler(Gates gates)
        : IEventRequestHandler<ChargeCardRequest, ChargeCardResponse>
    {
        public async ValueTask<ChargeCardResponse> HandleAsync(
            ChargeCardRequest request,
            CancellationToken cancellationToken)
        {
            var name = $"charge {request.OrderId}";
            await gates.HoldAsync(name, name, cancellationToken).ConfigureAwait(false);
            return new ChargeCardResponse(request.OrderId);
        }
    }

    public sealed class TwiceFailingOrderHandler(Gates gates) : IEventHandler<OrderPlaced>
    {
        public async ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            if (gates.Handled.Count < 2)
            {
                gates.Record($"failed {message.OrderId}");
                throw new InvalidOperationException("declined");
            }

            await gates
                .HoldAsync(message.OrderId, $"held {message.OrderId}", cancellationToken)
                .ConfigureAwait(false);
        }
    }

    public sealed class FailingPlacedOrderHandler(Gates gates) : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            gates.Record($"failed {message.OrderId}");
            throw new InvalidOperationException("declined");
        }
    }

    /// <summary>
    /// Holds the handlers until the test releases them and lists what they did.
    /// </summary>
    public sealed class Gates
    {
        private readonly Dictionary<
            string,
            (TaskCompletionSource Started, TaskCompletionSource Release)> _gates = [];
        private readonly List<string> _handled = [];
        private readonly CancellationTokenSource _requests = new();

        /// <summary>
        /// Cancels the requests of the handlers, which would otherwise wait for their timeout.
        /// </summary>
        public CancellationToken RequestToken => _requests.Token;

        public IReadOnlyList<string> Handled
        {
            get
            {
                lock (_gates)
                {
                    return [.. _handled];
                }
            }
        }

        public Task CancelRequestsAsync() => _requests.CancelAsync();

        public Task Started(string key) => Get(key).Started.Task;

        public void MarkStarted(string key) => Get(key).Started.TrySetResult();

        public void Release(string key) => Get(key).Release.TrySetResult();

        public void Record(string entry)
        {
            lock (_gates)
            {
                _handled.Add(entry);
            }
        }

        public async Task HoldAsync(string key, string entry, CancellationToken cancellationToken)
        {
            var gate = Get(key);
            gate.Started.TrySetResult();
            await gate.Release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            Record(entry);
        }

        private (TaskCompletionSource Started, TaskCompletionSource Release) Get(string key)
        {
            lock (_gates)
            {
                if (!_gates.TryGetValue(key, out var gate))
                {
                    gate = (
                        new(TaskCreationOptions.RunContinuationsAsynchronously),
                        new(TaskCreationOptions.RunContinuationsAsynchronously));
                    _gates[key] = gate;
                }

                return gate;
            }
        }
    }
}
