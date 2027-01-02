using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Events;
using Mocha.Testing;
using Xunit;

namespace Mocha.TestHelpers;

public abstract partial class HarnessContractTests
{
    private const string FailuresNotRead =
        "A handler failed and the test never read harness.Failed<T>() or "
        + "harness.DeadLettered<T>().\n\n";

    private const string LostWithoutFailure =
        "A message was moved to an error queue or dropped, although no failed handler attempt "
        + "was recorded.\n\n";

    private const string FailedPlacedOrder =
        FailuresNotRead
        + "  HarnessContractTests.OrderPlaced  published outside a handler\n"
        + "  └─ FailingPlacedOrderHandler  failed, attempt 1\n"
        + "     System.InvalidOperationException: declined";

    private const string HeldPlacedOrder =
        "The test ended while the host was still busy.\n\n"
        + "  HarnessContractTests.OrderPlaced  published outside a handler\n"
        + "  └─ HeldOrderHandler  running for <time> s, attempt 1";

    [Fact]
    public async Task Verify_Should_Pass_When_NothingFailed()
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
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        var error = Record.Exception(host.Harness.Verify);

        // assert
        Assert.Null(error);
    }

    [Fact]
    public async Task Verify_Should_PrintTheFailureEveryTime_When_NobodyReadIt()
    {
        // arrange
        var host = await StartFailingHostAsync().ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        var first = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);
        var second = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);

        // assert
        Assert.Equal(FailedPlacedOrder, WithoutStackTraces(first.Message));
        Assert.Matches(
            @"declined\n        at [^\n]*FailingPlacedOrderHandler\.HandleAsync",
            first.Message);
        Assert.Equal(first.Message, second.Message);
    }

    [Fact]
    public async Task Verify_Should_PrintEveryAttempt_When_TwoAttemptsFailed()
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
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);

        // assert
        Assert.Equal(
            FailuresNotRead
            + "  HarnessContractTests.OrderPlaced  published outside a handler\n"
            + "  ├─ TwiceFailingOrderHandler  failed, attempt 1\n"
            + "  │  System.InvalidOperationException: declined\n"
            + "  └─ TwiceFailingOrderHandler  failed, attempt 2\n"
            + "     System.InvalidOperationException: declined",
            WithoutStackTraces(error.Message));
    }

    [Theory]
    [InlineData("Failed<OrderPlaced>")]
    [InlineData("Failed")]
    [InlineData("DeadLettered<OrderPlaced>")]
    [InlineData("DeadLettered")]
    public async Task Verify_Should_Pass_When_TheFailureWasRead(string read)
    {
        // arrange
        var host = await StartFailingHostAsync().ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        Read(host.Harness, read);

        // act
        var error = Record.Exception(host.Harness.Verify);

        // assert
        Assert.Null(error);
    }

    [Theory]
    [InlineData("Failed<OrderShipped>")]
    [InlineData("DeadLettered<OrderShipped>")]
    [InlineData("Consumed")]
    public async Task Verify_Should_Throw_When_TheReadDoesNotCoverTheFailure(string read)
    {
        // arrange
        var host = await StartFailingHostAsync().ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        Read(host.Harness, read);

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);

        // assert
        Assert.Equal(FailedPlacedOrder, WithoutStackTraces(error.Message));
    }

    [Theory]
    [InlineData("Failed<OrderEvent>")]
    [InlineData("Failed<IAuditedEvent>")]
    [InlineData("DeadLettered<OrderEvent>")]
    [InlineData("DeadLettered<IAuditedEvent>")]
    public async Task Verify_Should_Pass_When_ABaseTypeOrAnInterfaceWasRead(string read)
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder => builder.AddEventHandler<FailingCancelledOrderHandler>())
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await host
            .RunAsync(bus => bus.PublishAsync(new OrderCancelled("o1"), TestToken))
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        Read(host.Harness, read);

        // act
        var error = Record.Exception(host.Harness.Verify);

        // assert
        Assert.Null(error);
    }

    [Fact]
    public async Task Verify_Should_PrintTheLaterFailureOnly_When_TheListWasReadBeforeIt()
    {
        // arrange
        var host = await StartFailingHostAsync().ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        Assert.Single(host.Harness.Failed<OrderPlaced>());
        await PublishOrderAsync(host, "o2").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);

        // assert
        Assert.Equal(FailedPlacedOrder, WithoutStackTraces(error.Message));
    }

    [Fact]
    public async Task Verify_Should_PrintNoHandlerLine_When_AReceiveMiddlewareFailsBeforeAHandler()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
                ContractTopology.UnconsumedErrorQueue,
                builder =>
                {
                    builder.AddDiagnosticEventListener(recorder);
                    builder.AddEventHandler<TransportContractTests.FailingOrderHandler>();
                    UseFailingReceive(builder);
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishCreatedOrderAsync(host, "o1").ConfigureAwait(false);
        await recorder
            .WaitAsync(MessageDeliveryKind.DeadLettered, 1, TestToken)
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        // Neither list holds such a dead letter, so reading them does not cover it.
        Assert.Empty(host.Harness.Failed());
        Assert.Empty(host.Harness.DeadLettered());

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);

        // assert
        Assert.Equal(
            LostWithoutFailure
            + "  OrderCreated  published outside a handler\n"
            + "     System.InvalidOperationException: broken",
            WithoutStackTraces(error.Message));
    }

    [Fact]
    public async Task Verify_Should_PrintTheDroppedMessage_When_TheQueueHasNoErrorQueue()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
                ContractTopology.NoErrorQueue,
                builder =>
                {
                    builder.AddDiagnosticEventListener(recorder);
                    builder.AddEventHandler<TransportContractTests.FailingOrderHandler>();
                    UseFailingReceive(builder);
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishCreatedOrderAsync(host, "o1").ConfigureAwait(false);
        await recorder
            .WaitAsync(MessageDeliveryKind.Discarded, 1, TestToken)
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        // Neither list holds a dropped message, so reading them does not cover it.
        Assert.Empty(host.Harness.Failed());
        Assert.Empty(host.Harness.DeadLettered());

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);

        // assert
        Assert.Equal(
            LostWithoutFailure
            + "  OrderCreated  published outside a handler\n"
            + "     System.InvalidOperationException: broken",
            WithoutStackTraces(error.Message));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Verify_Should_PrintTheDeadLetter_When_NoAttemptOfItsDeliveryFailed(
        bool afterTheHandler)
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
                ContractTopology.ReturningHandlerErrorQueue,
                builder =>
                {
                    builder.AddDiagnosticEventListener(recorder);
                    builder.AddEventHandler<TransportContractTests.ReturningOrderHandler>();
                    if (afterTheHandler)
                    {
                        UseFailingReceiveAfterTheHandler(builder);
                    }
                    else
                    {
                        UseFailingConsumeBeforeTheAttempt(builder);
                    }
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishCreatedOrderAsync(host, "o1").ConfigureAwait(false);
        await recorder
            .WaitAsync(MessageDeliveryKind.DeadLettered, 1, TestToken)
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        var unread = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);
        Assert.Single(host.Harness.DeadLettered<OrderCreated>());
        var read = Record.Exception(host.Harness.Verify);

        // assert
        Assert.Equal(
            LostWithoutFailure
            + "  OrderCreated  published outside a handler\n"
            + "     System.InvalidOperationException: broken",
            WithoutStackTraces(unread.Message));
        Assert.Null(read);
        Assert.Equal(afterTheHandler ? 1 : 0, host.Harness.Consumed().Count);
    }

    [Theory]
    [InlineData("Failed", true)]
    [InlineData("DeadLettered", true)]
    [InlineData("Failed<OrderCreated>", false)]
    [InlineData("Failed<object>", false)]
    [InlineData("DeadLettered<OrderCreated>", false)]
    public async Task Verify_Should_CoverAnUnreadableMessageOnly_When_TheReadHasNoTypeArgument(
        string read,
        bool passes)
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
                ContractTopology.UnconsumedErrorQueue,
                builder =>
                {
                    builder.AddDiagnosticEventListener(recorder);
                    builder.AddEventHandler<TransportContractTests.FailingOrderHandler>();
                    UseCorruptBody(builder);
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishCreatedOrderAsync(host, "o1").ConfigureAwait(false);
        await recorder
            .WaitAsync(MessageDeliveryKind.DeadLettered, 1, TestToken)
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        Read(host.Harness, read);

        // act
        var error = Record.Exception(host.Harness.Verify);

        // assert
        Assert.Equal(passes ? null : typeof(MessageBusTestHarnessException), error?.GetType());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Verify_Should_Pass_When_UnreadFailuresAreAllowed(bool beforeAHandler)
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
                ContractTopology.UnconsumedErrorQueue,
                builder =>
                {
                    builder.Services.AddMessageBusTestHarness(o => o.AllowUnreadFailures());
                    builder.AddDiagnosticEventListener(recorder);
                    builder.AddEventHandler<TransportContractTests.FailingOrderHandler>();
                    if (beforeAHandler)
                    {
                        UseFailingReceive(builder);
                    }
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishCreatedOrderAsync(host, "o1").ConfigureAwait(false);
        await recorder
            .WaitAsync(MessageDeliveryKind.DeadLettered, 1, TestToken)
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        var error = Record.Exception(host.Harness.Verify);

        // assert
        Assert.Null(error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Verify_Should_ListTheBusyWork_When_AHandlerIsHeld(bool failuresAllowed)
    {
        // arrange
        var gates = new Gates();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    if (failuresAllowed)
                    {
                        builder.Services.AddMessageBusTestHarness(o => o.AllowUnreadFailures());
                    }

                    builder.Services.AddSingleton(gates);
                    builder.AddEventHandler<HeldOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await gates.Started("o1").WaitAsync(TestToken).ConfigureAwait(false);

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);

        // assert
        Assert.Equal(HeldPlacedOrder, RunningTime().Replace(error.Message, "<time> s"));
        gates.Release("o1");
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        Assert.Null(Record.Exception(host.Harness.Verify));
    }

    [Theory]
    [InlineData("Failed")]
    [InlineData("DeadLettered")]
    public async Task Verify_Should_StillSeeTheFailure_When_TheListWasReadWhileTheHostWasBusy(
        string read)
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
                    builder.AddEventHandler<FailingPlacedOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await gates.Started("o1").WaitAsync(TestToken).ConfigureAwait(false);
        // The held handler acknowledges nothing, so this is the copy of the failed one.
        await recorder
            .WaitAsync(MessageDeliveryKind.Acknowledged, 1, TestToken)
            .ConfigureAwait(false);

        // act
        // The busy host comes first, although an attempt has failed already.
        var busy = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);
        Assert.Throws<MessageBusTestHarnessException>(() => Read(host.Harness, read));
        gates.Release("o1");
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        var error = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);
        Assert.Equal(HeldPlacedOrder, RunningTime().Replace(busy.Message, "<time> s"));
        Assert.Equal(FailedPlacedOrder, WithoutStackTraces(error.Message));
    }

    [Fact]
    public async Task Verify_Should_Pass_When_ARetryWaitsOnATestClock()
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(new Gates());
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
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        Assert.Single(host.Harness.Failed<OrderPlaced>());

        // act
        var error = Record.Exception(host.Harness.Verify);

        // assert
        Assert.Null(error);
    }

    [Fact]
    public async Task Verify_Should_Throw_When_OnlyTheCallerSawTheRequestHandlerFail()
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder => builder.AddRequestHandler<FailingCancelOrderHandler>())
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        await Assert
            .ThrowsAsync<RemoteErrorException>(
                () => host.RunAsync(
                    async bus => await bus
                        .RequestAsync(new CancelOrder("o1"), TestToken)
                        .ConfigureAwait(false)))
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);

        // assert
        Assert.Equal(
            FailuresNotRead
            + "  HarnessContractTests.CancelOrder  requested outside a handler\n"
            + "  └─ FailingCancelOrderHandler  failed, attempt 1\n"
            + "     System.InvalidOperationException: declined",
            WithoutStackTraces(error.Message));
    }

    [Fact]
    public async Task DisposeAsync_Should_KeepTheTestsOwnFailure_When_AFailureWasNotRead()
    {
        // arrange
        var host = await StartFailingHostAsync().ConfigureAwait(false);
        var failure = new InvalidOperationException("the assertion the test made");

        // act
        var observed = await Record
            .ExceptionAsync(
                async () =>
                {
                    await using var hostDisposal = host.ConfigureAwait(false);
                    await PublishOrderAsync(host, "o1").ConfigureAwait(false);
                    await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
                    throw failure;
                })
            .ConfigureAwait(false);

        // assert
        Assert.Same(failure, observed);
    }

    [GeneratedRegex(@"\n[ │]*(at |--- )[^\n]*")]
    private static partial Regex StackTraceLine();

    private static string WithoutStackTraces(string text) => StackTraceLine().Replace(text, "");

    private Task<HarnessHost> StartFailingHostAsync()
        => StartHostAsync(
            ContractTopology.Conventions,
            builder =>
            {
                builder.Services.AddSingleton(new Gates());
                builder.AddEventHandler<FailingPlacedOrderHandler>();
            });

    private static void Read(MessageBusTestHarness harness, string list)
    {
        _ = list switch
        {
            "Consumed" => (object)harness.Consumed(),
            "Skipped" => harness.Skipped(),
            "Skipped<object>" => harness.Skipped<object>(),
            "Skipped<OrderPlaced>" => harness.Skipped<OrderPlaced>(),
            "Skipped<OrderShipped>" => harness.Skipped<OrderShipped>(),
            "Failed" => harness.Failed(),
            "Failed<object>" => harness.Failed<object>(),
            "Failed<OrderPlaced>" => harness.Failed<OrderPlaced>(),
            "Failed<OrderShipped>" => harness.Failed<OrderShipped>(),
            "Failed<OrderCreated>" => harness.Failed<OrderCreated>(),
            "Failed<OrderEvent>" => harness.Failed<OrderEvent>(),
            "Failed<IAuditedEvent>" => harness.Failed<IAuditedEvent>(),
            "DeadLettered" => harness.DeadLettered(),
            "DeadLettered<OrderPlaced>" => harness.DeadLettered<OrderPlaced>(),
            "DeadLettered<OrderShipped>" => harness.DeadLettered<OrderShipped>(),
            "DeadLettered<OrderCreated>" => harness.DeadLettered<OrderCreated>(),
            "DeadLettered<OrderEvent>" => harness.DeadLettered<OrderEvent>(),
            "DeadLettered<IAuditedEvent>" => harness.DeadLettered<IAuditedEvent>(),
            _ => throw new ArgumentOutOfRangeException(nameof(list), list, "Unknown list.")
        };
    }

    private static void UseFailingReceive(IMessageBusHostBuilder builder)
        => builder.UseReceive(
            new ReceiveMiddlewareConfiguration(
                static (_, _) => static _ => throw new InvalidOperationException("broken"),
                "Broken"));

    private static void UseFailingReceiveAfterTheHandler(IMessageBusHostBuilder builder)
        => builder.UseReceive(
            new ReceiveMiddlewareConfiguration(
                static (_, next) => async context =>
                {
                    await next(context).ConfigureAwait(false);
                    throw new InvalidOperationException("broken");
                },
                "Broken"));

    private static void UseFailingConsumeBeforeTheAttempt(IMessageBusHostBuilder builder)
        => builder.UseConsume(
            new ConsumerMiddlewareConfiguration(
                static (_, _) => static _ => throw new InvalidOperationException("broken"),
                "Broken"),
            before: "Retry");

    public sealed class FailingCancelledOrderHandler : IEventHandler<OrderCancelled>
    {
        public ValueTask HandleAsync(OrderCancelled message, CancellationToken cancellationToken)
            => throw new InvalidOperationException("declined");
    }
}
