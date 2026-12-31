using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Middlewares;
using Mocha.Sagas;
using Mocha.Testing;
using Xunit;

namespace Mocha.TestHelpers;

public abstract partial class HarnessContractTests
{
    [Fact]
    public async Task RedeliverAsync_Should_RunItsHandlerOnly_When_TwoHandlersConsumedTheMessage()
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
        await PublishOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        var first = Assert.Single(
            host.Harness.Consumed<OrderPlaced>(),
            c => c.Handler == typeof(BillingOrderHandler));

        // act
        await host.Harness.RedeliverAsync(first, TestToken).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        var id = first.Envelope.MessageId;
        Assert.Equal(
            [
                (typeof(BillingOrderHandler), id),
                (typeof(BillingOrderHandler), id),
                (typeof(HeldOrderHandler), id)
            ],
            host.Harness
                .Consumed<OrderPlaced>()
                .Select(c => (c.Handler, c.Envelope.MessageId))
                .OrderBy(c => c.Handler.Name, StringComparer.Ordinal));
        Assert.Single(host.Harness.Published());
        Assert.Equal(
            ["billed o1", "billed o1", "held o1"],
            gates.Handled.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task RedeliverAsync_Should_KeepTheHostBusy_When_TheHandlerIsHeld()
    {
        // arrange
        var gates = new Gates();
        var host = await StartHeldAgainHostAsync(gates).ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var first = await ConsumeOrderAsync(host, "o1").ConfigureAwait(false);
        using var start = CancellationTokenSource.CreateLinkedTokenSource(TestToken);

        // act
        await host.Harness.RedeliverAsync(first, start.Token).ConfigureAwait(false);
        var wait = host.Harness.WaitUntilIdleAsync(TestToken);
        var waiting = !wait.IsCompleted;
        await gates.Started("again").WaitAsync(TestToken).ConfigureAwait(false);
        // The token covers the start only, so the handler stays held.
        await start.CancelAsync().ConfigureAwait(false);
        var error = Record.Exception(host.Harness.Consumed<OrderPlaced>);
        gates.Release("again");
        await wait.ConfigureAwait(false);

        // assert
        Assert.True(waiting);
        Assert.Equal(
            "harness.Consumed<HarnessContractTests.OrderPlaced>() was read while the host was "
            + "still busy.\nAwait harness.WaitUntilIdleAsync first.\n\n"
            + "  HarnessContractTests.OrderPlaced  published outside a handler\n"
            + "  └─ HeldAgainOrderHandler  running for <time> s, attempt 1",
            RunningTime().Replace(error?.Message ?? "", "<time> s"));
        Assert.Equal(2, host.Harness.Consumed<OrderPlaced>().Count);
    }

    [Fact]
    public async Task RedeliverAsync_Should_KeepTheHostBusy_When_NoReceiveScopeIsOpenYet()
    {
        // arrange
        var gates = new Gates();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.AddEventHandler<BillingOrderHandler>();
                    UseAroundRedelivery(
                        builder,
                        async (context, next) =>
                        {
                            await gates
                                .HoldAsync("receive", "received", context.CancellationToken)
                                .ConfigureAwait(false);
                            await next(context).ConfigureAwait(false);
                        },
                        before: "ReceiveInstrumentation");
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var first = await ConsumeOrderAsync(host, "o1").ConfigureAwait(false);

        // act
        await host.Harness.RedeliverAsync(first, TestToken).ConfigureAwait(false);
        var wait = host.Harness.WaitUntilIdleAsync(TestToken);
        var waiting = !wait.IsCompleted;
        var error = Record.Exception(host.Harness.Consumed<OrderPlaced>);
        gates.Release("receive");
        await wait.ConfigureAwait(false);

        // assert
        Assert.True(waiting);
        Assert.Equal(
            "harness.Consumed<HarnessContractTests.OrderPlaced>() was read while the host was "
            + "still busy.\nAwait harness.WaitUntilIdleAsync first.\n\n"
            + "  HarnessContractTests.OrderPlaced  published outside a handler\n"
            + "  └─ being delivered again",
            error?.Message);
        Assert.Equal(2, host.Harness.Consumed<OrderPlaced>().Count);
    }

    [Fact]
    public async Task RedeliverAsync_Should_Return_When_TheHandlerBlocksItsThread()
    {
        // arrange
        var gates = new Gates();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.Services.AddSingleton(new CallCounter());
                    builder.AddEventHandler<BlockingAgainOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var first = await ConsumeOrderAsync(host, "o1").ConfigureAwait(false);

        // act
        await host.Harness.RedeliverAsync(first, TestToken).ConfigureAwait(false);
        await gates.Started("again").WaitAsync(TestToken).ConfigureAwait(false);
        gates.Release("again");
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(["held o1"], gates.Handled);
    }

    [Fact]
    public async Task RedeliverAsync_Should_AddAFailedEntry_When_TheHandlerFailsTheSecondTime()
    {
        // arrange
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(new CallCounter());
                    builder.AddEventHandler<FailingAgainOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var first = await ConsumeOrderAsync(host, "o1").ConfigureAwait(false);

        // act
        await host.Harness.RedeliverAsync(first, TestToken).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        var failed = Assert.Single(host.Harness.Failed<OrderPlaced>());
        Assert.Single(host.Harness.Consumed<OrderPlaced>());
        Assert.Equal(
            (first.Envelope.MessageId, typeof(FailingAgainOrderHandler), 1, "declined"),
            (failed.Envelope.MessageId, failed.Handler, failed.Attempt, failed.Exception.Message));
    }

    [Fact]
    public async Task RedeliverAsync_Should_Return_When_ARetryWaitsOnATestClock()
    {
        // arrange
        var clock = new FakeTimeProvider();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(new CallCounter());
                    builder.Services.AddSingleton<TimeProvider>(clock);
                    builder.AddResilience(
                        policy => policy
                            .On<InvalidOperationException>()
                            .Retry(1, TimeSpan.FromHours(1), RetryBackoffType.Constant));
                    builder.AddEventHandler<FailingAgainOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var first = await ConsumeOrderAsync(host, "o1").ConfigureAwait(false);

        // act
        await host.Harness.RedeliverAsync(first, TestToken).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        var failed = Assert.Single(host.Harness.Failed<OrderPlaced>());
        Assert.Equal(1, failed.Attempt);
        Assert.Single(host.Harness.Consumed<OrderPlaced>());
    }

    [Fact]
    public async Task RedeliverAsync_Should_RunTheSaga_When_ASagaStepIsDeliveredAgain()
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
        var first = await ConsumeOrderAsync(host, "o1").ConfigureAwait(false);

        // act
        await host.Harness.RedeliverAsync(first, TestToken).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(
            [typeof(ShippingSaga), typeof(ShippingSaga)],
            host.Harness.Consumed<OrderPlaced>().Select(c => c.Handler));
    }

    [Fact]
    public async Task ResetAsync_Should_LeaveACleanHost_When_ARedeliveryIsHeld()
    {
        // arrange
        var gates = new Gates();
        var host = await StartHeldAgainHostAsync(gates).ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var first = await ConsumeOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.RedeliverAsync(first, TestToken).ConfigureAwait(false);
        await gates.Started("again").WaitAsync(TestToken).ConfigureAwait(false);

        // act
        await host.Harness.ResetAsync(TestToken).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        host.Harness.Verify();

        // assert
        await PublishOrderAsync(host, "next").ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        Assert.Equal(
            ["next"],
            host.Harness.Consumed<OrderPlaced>().Select(c => c.Message.OrderId));
        Assert.Empty(host.Harness.Failed());
        Assert.Equal([], gates.Handled);
    }

    [Fact]
    public async Task ResetAsync_Should_NotFailARunningWait_When_ItCancelsARedelivery()
    {
        // arrange
        var gates = new Gates();
        var store = new WaitingStore();
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.Services.AddSingleton(new CallCounter());
                    builder.Services.AddSingleton<IPendingMessageStore>(store);
                    builder.AddEventHandler<HeldAgainOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var first = await ConsumeOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.RedeliverAsync(first, TestToken).ConfigureAwait(false);
        await gates.Started("again").WaitAsync(TestToken).ConfigureAwait(false);
        // A wait that ends after the redelivery has ended and before the record is cleared.
        store.Wait = () => host.Harness.WaitUntilIdleAsync(TestToken);

        // act
        var error = await Record
            .ExceptionAsync(() => host.Harness.ResetAsync(TestToken))
            .ConfigureAwait(false);

        // assert
        Assert.Null(error);
        Assert.Equal([], gates.Handled);
    }

    [Fact]
    public async Task RedeliverAsync_Should_Throw_When_TheEntryIsNotOfThisHost()
    {
        // arrange
        const string notRecorded =
            "harness.RedeliverAsync needs an entry from "
            + "harness.Consumed<HarnessContractTests.OrderPlaced>() of this host.";
        var gates = new Gates();
        gates.Release("o1");
        var host = await StartHeldHostAsync(gates).ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var other = await StartHeldHostAsync(gates).ConfigureAwait(false);
        await using var otherDisposal = other.ConfigureAwait(false);
        var first = await ConsumeOrderAsync(host, "o1").ConfigureAwait(false);
        var made = new Consumed<OrderPlaced>(
            first.Message,
            first.Envelope,
            first.Handler,
            first.Attempt);

        // act
        var madeError = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => host.Harness.RedeliverAsync(made, TestToken))
            .ConfigureAwait(false);
        var otherError = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(
                () => other.Harness.RedeliverAsync(first, TestToken))
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        await other.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal((notRecorded, notRecorded), (madeError.Message, otherError.Message));
        Assert.Equal(["held o1"], gates.Handled);
    }

    [Fact]
    public async Task RedeliverAsync_Should_NotRunTheHandler_When_TheTokenIsCancelled()
    {
        // arrange
        var gates = new Gates();
        var host = await StartBillingHostAsync(gates).ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var first = await ConsumeOrderAsync(host, "o1").ConfigureAwait(false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        await cancellation.CancelAsync().ConfigureAwait(false);

        // act
        var redelivery = host.Harness.RedeliverAsync(first, cancellation.Token);

        // assert
        await Assert
            .ThrowsAnyAsync<OperationCanceledException>(() => redelivery)
            .ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);
        Assert.Equal(["billed o1"], gates.Handled);
    }

    [Theory]
    [InlineData("ReceiveInstrumentation", null)]
    [InlineData(null, "ReceiveInstrumentation")]
    public async Task WaitUntilIdleAsync_Should_Throw_When_AnExceptionLeavesARedelivery(
        string? before,
        string? after)
    {
        // arrange
        var gates = new Gates();
        var failure = new InvalidOperationException("no transaction");
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(gates);
                    builder.AddEventHandler<BillingOrderHandler>();
                    UseAroundRedelivery(
                        builder,
                        async (context, _) =>
                        {
                            await gates
                                .HoldAsync("receive", "received", context.CancellationToken)
                                .ConfigureAwait(false);
                            throw failure;
                        },
                        before,
                        after);
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var first = await ConsumeOrderAsync(host, "o1").ConfigureAwait(false);
        await host.Harness.RedeliverAsync(first, TestToken).ConfigureAwait(false);
        var wait = host.Harness.WaitUntilIdleAsync(TestToken);

        // act
        gates.Release("receive");
        var error = await Assert
            .ThrowsAsync<MessageBusTestHarnessException>(() => wait)
            .ConfigureAwait(false);

        // assert
        Assert.Equal(
            "harness.RedeliverAsync of HarnessContractTests.OrderPlaced to BillingOrderHandler "
            + "failed. The inner exception says why.",
            error.Message);
        Assert.Same(failure, error.InnerException);
        Assert.Empty(host.Harness.Failed());
        host.Harness.Verify();
    }

    [Fact]
    public async Task Consumed_Should_CompareByWhatItShows_When_AnEntryWasRedelivered()
    {
        // arrange
        var host = await StartBillingHostAsync(new Gates()).ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var first = await ConsumeOrderAsync(host, "o1").ConfigureAwait(false);
        var made = new Consumed<OrderPlaced>(
            first.Message,
            first.Envelope,
            first.Handler,
            first.Attempt);

        // act
        await host.Harness.RedeliverAsync(first, TestToken).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal(made, first);
        Assert.Equal(made.GetHashCode(), first.GetHashCode());
        Assert.Equal(made.ToString(), (first with { }).ToString());
        Assert.Equal(first, host.Harness.Consumed<OrderPlaced>()[0]);
    }

    private Task<HarnessHost> StartBillingHostAsync(Gates gates)
        => StartHostAsync(
            ContractTopology.Conventions,
            builder =>
            {
                builder.Services.AddSingleton(gates);
                builder.AddEventHandler<BillingOrderHandler>();
            });

    private Task<HarnessHost> StartHeldAgainHostAsync(Gates gates)
        => StartHostAsync(
            ContractTopology.Conventions,
            builder =>
            {
                builder.Services.AddSingleton(gates);
                builder.Services.AddSingleton(new CallCounter());
                builder.AddEventHandler<HeldAgainOrderHandler>();
            });

    private static async Task<Consumed<OrderPlaced>> ConsumeOrderAsync(
        HarnessHost host,
        string orderId)
    {
        await PublishOrderAsync(host, orderId).ConfigureAwait(false);
        await host.Harness.WaitUntilIdleAsync(TestToken).ConfigureAwait(false);

        return Assert.Single(host.Harness.Consumed<OrderPlaced>());
    }

    // A receive middleware that the delivery of RedeliverAsync runs through, and no other one.
    private static void UseAroundRedelivery(
        IMessageBusHostBuilder builder,
        Func<IReceiveContext, ReceiveDelegate, ValueTask> middleware,
        string? before = null,
        string? after = null)
        => builder.UseReceive(
            new ReceiveMiddlewareConfiguration(
                (_, next) => context
                    => context.Features.Get<ReceiveConsumerFeature>()?.TargetConsumer is null
                        ? next(context)
                        : middleware(context, next),
                "AroundRedelivery"),
            before,
            after);

    /// <summary>
    /// Holds no messages and runs the wait of the test while the reset removes them.
    /// </summary>
    private sealed class WaitingStore : IPendingMessageStore
    {
        public Func<Task> Wait { get; set; } = static () => Task.CompletedTask;

        public int Order => 0;

        public ValueTask ClearAsync(CancellationToken cancellationToken) => new(Wait());
    }

    /// <summary>
    /// Holds its second call until the test releases "again".
    /// </summary>
    public sealed class HeldAgainOrderHandler(Gates gates, CallCounter calls)
        : IEventHandler<OrderPlaced>
    {
        public async ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            if (calls.Next() == 2)
            {
                await gates
                    .HoldAsync("again", $"held {message.OrderId}", cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Blocks the thread of its second call until the test releases "again".
    /// </summary>
    public sealed class BlockingAgainOrderHandler(Gates gates, CallCounter calls)
        : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            if (calls.Next() == 2)
            {
                gates
                    .HoldAsync("again", $"held {message.OrderId}", cancellationToken)
                    .GetAwaiter()
                    .GetResult();
            }

            return default;
        }
    }

    public sealed class FailingAgainOrderHandler(CallCounter calls) : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
            => calls.Next() == 1
                ? default
                : throw new InvalidOperationException("declined");
    }
}
