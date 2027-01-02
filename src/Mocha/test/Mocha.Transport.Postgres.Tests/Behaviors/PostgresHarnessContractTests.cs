using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Testing;
using Mocha.Transport.Postgres.Middlewares;
using Mocha.Transport.Postgres.Tests.Helpers;
using Npgsql;

namespace Mocha.Transport.Postgres.Tests.Behaviors;

[Collection("Postgres")]
public sealed class PostgresHarnessContractTests(PostgresFixture fixture) : HarnessContractTests
{
    private DatabaseContext? _database;

    protected override Type TransportType => typeof(PostgresMessagingTransport);

    protected override async Task<HarnessHost> CreateHostAsync(
        ContractTopology topology,
        Action<IMessageBusHostBuilder> configure)
    {
        var db = await fixture.CreateDatabaseAsync($"harness_{Guid.NewGuid():N}");
        _database = db;
        var builder = new ServiceCollection().AddMessageBusTestHarness().AddMessageBus();
        configure(builder);
        builder.AddPostgres(
            t =>
            {
                t.ConnectionString(db.ConnectionString);
                PostgresTransportContractTests.Configure(t, topology);
            });

        return new HarnessHost(builder.Services.BuildServiceProvider(), db.DisposeAsync);
    }

    [Fact]
    public async Task Verify_Should_PrintBothBlocks_When_TheTransportMovesAMessageWithoutAType()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
            ContractTopology.ConsumedErrorQueue,
            builder =>
            {
                builder.AddDiagnosticEventListener(recorder);
                builder.AddEventHandler<TransportContractTests.FailingOrderHandler>();
                builder.AddConsumer<TransportContractTests.OrderErrorConsumer>();
            });
        await using var hostDisposal = host;

        // act
        await PostgresTransportContractTests.InsertExhaustedMessageAsync(_database!, "m1");
        await recorder.WaitAsync(
            MessageDeliveryKind.Acknowledged,
            $"/q/{TransportContractTests.OrdersErrorQueue}",
            1,
            TestToken);
        await host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        var unread = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);
        var skipped = Assert.Single(host.Harness.Skipped());
        Assert.Same(skipped.Envelope, skipped.Message);
        Assert.Equal(
            "A message was moved to an error queue or dropped, although no failed handler "
            + "attempt was recorded.\n\n"
            + "  unknown message  sent outside a handler\n\n"
            + "No handler matched a message and the test never read harness.Skipped<T>().\n\n"
            + "  unknown message  sent outside a handler\n"
            + "  └─ skipped, no handler matched",
            unread.Message);
    }

    [Fact]
    public async Task Verify_Should_PrintTheError_When_TheSweepMovesARowThatNoHandlerOfTheTestFailed()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
            ContractTopology.UnconsumedErrorQueue,
            builder =>
            {
                builder.AddDiagnosticEventListener(recorder);
                builder.AddEventHandler<TransportContractTests.FailingOrderHandler>();
            });
        await using var hostDisposal = host;
        await using var connection = new NpgsqlConnection(_database!.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $$"""
            INSERT INTO mocha_message (body, queue_id, delivery_count, last_delivered, error_reason)
            SELECT
                '\x7b7d',
                id,
                10,
                now() - INTERVAL '1 hour',
                '[{"type":"TimeoutException","message":"earlier failure"}]'::jsonb
            FROM mocha_queue
            WHERE name = '{{TransportContractTests.OrdersQueue}}';
            SELECT pg_notify('mocha_queue_changed', '{{TransportContractTests.OrdersQueue}}');
            """;

        // act
        await command.ExecuteNonQueryAsync(TestToken);
        await recorder.WaitAsync(
            MessageDeliveryKind.Acknowledged,
            $"/q/{TransportContractTests.OrdersQueue}",
            1,
            TestToken);
        await host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        var unread = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);
        Assert.Equal(
            "A message was moved to an error queue or dropped, although no failed handler "
            + "attempt was recorded.\n\n"
            + "  unknown message  sent outside a handler\n"
            + "     Mocha.Events.RemoteErrorException: Remote error occurred: "
            + "'TimeoutException' - earlier failure",
            unread.Message);
    }

    [Fact]
    public async Task ScheduleSendAsync_Should_LeaveTheHostIdle_When_TheTargetIsAnUnreadErrorQueue()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var host = await StartHostAsync(
            ContractTopology.UnconsumedErrorQueue,
            builder =>
            {
                builder.Services.AddSingleton<TimeProvider>(clock);
                builder.AddDiagnosticEventListener(recorder);
                builder.AddEventHandler<TransportContractTests.FailingOrderHandler>();
            });
        await using var hostDisposal = host;
        var transport = host.Services.GetRequiredService<IMessagingRuntime>().Transports.Single();
        var errorQueue = new Uri(
            transport.Topology.Address,
            $"q/{TransportContractTests.OrdersErrorQueue}");

        // act
        await host.RunAsync(
            async bus => await bus.ScheduleSendAsync(
                new ProcessPayment { OrderId = "o1", Amount = 1 },
                clock.GetUtcNow().AddHours(1),
                new SendOptions { Endpoint = errorQueue },
                TestToken));
        await host.Harness.WaitUntilIdleAsync(TestToken);
        clock.Advance(TimeSpan.FromHours(2));
        var wait = host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.True(wait.IsCompletedSuccessfully);
        var scheduled = Assert.Single(recorder.Of(MessageDeliveryKind.Scheduled));
        var enqueued = Assert.Single(recorder.Of(MessageDeliveryKind.Enqueued));
        Assert.Equal(
            ($"/q/{TransportContractTests.OrdersErrorQueue}", scheduled.Token),
            (enqueued.Queue, enqueued.Token));
        await wait;
    }

    [Fact]
    public async Task CancelScheduledMessageAsync_Should_KeepTheReleasedCopy_When_ItWasDelivered()
    {
        // arrange
        var handled = new HandledOrders();
        var released = new HoldFirstRelease();
        await using var db = await fixture.CreateDatabaseAsync($"harness_{Guid.NewGuid():N}");
        var builder = new ServiceCollection().AddMessageBusTestHarness().AddMessageBus();
        builder.Services.AddSingleton(handled);
        // Behind the listener of the harness, which has recorded the release by then.
        builder.AddDiagnosticEventListener(released);
        builder.AddEventHandler<RecordedOrderHandler>();
        builder.AddPostgres(
            t =>
            {
                t.ConnectionString(db.ConnectionString);
                t.UseReceive(FailFirstDelivery(), after: PostgresReceiveMiddlewares.Parsing.Key);
                // With one place, no further read follows while the release is being reported.
                t.Endpoint("orders").Handler<RecordedOrderHandler>().MaxConcurrency(1);
                t.DeclareQueue("audit");
            });
        var host = new HarnessHost(
            builder.Services.BuildServiceProvider(),
            static () => default);
        await using var hostDisposal = host;
        await host.Harness.StartAsync(TestToken);
        // The message goes to a second queue too, which nothing consumes.
        await SubscribeToOrdersAsync(db, "audit");
        var token = "";
        await host.RunAsync(
            async bus =>
            {
                var scheduling = await bus.SchedulePublishAsync(
                    new OrderPlaced("o1"),
                    DateTimeOffset.UtcNow.AddSeconds(-1),
                    TestToken);
                token = scheduling.Token!;
            });
        await released.Reported.Task.WaitAsync(TestToken);

        // act
        var cancelled = false;
        await host.RunAsync(
            async bus => cancelled = await bus.CancelScheduledMessageAsync(token, TestToken));
        var wait = host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        var completedWhileReleased = wait.IsCompleted;
        released.Resume();
        await wait;
        Assert.True(cancelled);
        Assert.False(completedWhileReleased);
        Assert.Equal(["o1"], handled.Ids);
    }

    [Fact]
    public async Task DeadLettered_Should_HoldTheMessageAndHandler_When_TheTransportMovesAFailedMessage()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        await using var db = await fixture.CreateDatabaseAsync($"harness_{Guid.NewGuid():N}");
        // Without the fault middlewares the exception of the handler reaches the transport.
        var host = await StartHostAsync(
            db,
            builder => builder
                .AddDiagnosticEventListener(recorder)
                .AddEventHandler<TransportContractTests.FailingOrderHandler>(),
            t =>
            {
                MaxDeliveryCountTests.RemoveFaultMiddlewares(t);
                t.Endpoint("orders").Handler<TransportContractTests.FailingOrderHandler>();
            });
        await using var hostDisposal = host;
        await SetMaxDeliveryCountAsync(db, 1);

        // act
        await host.RunAsync(
            async bus => await bus.PublishAsync(new OrderCreated { OrderId = "o1" }, TestToken));
        await recorder.WaitAsync(MessageDeliveryKind.Acknowledged, "/q/orders", 1, TestToken);
        await host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        var dead = Assert.Single(host.Harness.DeadLettered<OrderCreated>());
        Assert.Equal(
            ("o1", typeof(TransportContractTests.FailingOrderHandler)),
            (dead.Message.OrderId, dead.Handler));
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Return_When_AMessageStaysAtTheDeliveryLimit()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        await using var db = await fixture.CreateDatabaseAsync($"harness_{Guid.NewGuid():N}");
        var host = await StartHostAsync(
            db,
            builder => builder
                .AddDiagnosticEventListener(recorder)
                .AddEventHandler<TransportContractTests.FailingOrderHandler>(),
            t =>
            {
                t.UseReceive(FailFirstDelivery(), after: PostgresReceiveMiddlewares.Parsing.Key);
                t.Endpoint("orders")
                    .Handler<TransportContractTests.FailingOrderHandler>()
                    .DisableFaultEndpoint();
            });
        await using var hostDisposal = host;
        await SetMaxDeliveryCountAsync(db, 1);

        // act
        await host.RunAsync(
            async bus => await bus.PublishAsync(new OrderCreated { OrderId = "o1" }, TestToken));
        await recorder.WaitAsync(MessageDeliveryKind.DeliveryLimitReached, "/q/orders", 1, TestToken);
        await host.Harness.WaitUntilIdleAsync(TestToken);
        var kept = await CountMessagesAsync(db);
        await host.Harness.ResetAsync(TestToken);

        // assert
        Assert.Equal((1, 0), (kept, await CountMessagesAsync(db)));
    }

    // A host whose receive pipeline the test shapes itself.
    private static async Task<HarnessHost> StartHostAsync(
        DatabaseContext db,
        Action<IMessageBusHostBuilder> configure,
        Action<IPostgresMessagingTransportDescriptor> configureTransport)
    {
        var builder = new ServiceCollection().AddMessageBusTestHarness().AddMessageBus();
        configure(builder);
        builder.AddPostgres(
            t =>
            {
                t.ConnectionString(db.ConnectionString);
                configureTransport(t);
            });
        var host = new HarnessHost(builder.Services.BuildServiceProvider(), static () => default);

        try
        {
            await host.Harness.StartAsync(TestToken);
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static async Task SetMaxDeliveryCountAsync(DatabaseContext db, int maxDeliveryCount)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"ALTER TABLE mocha_message ALTER COLUMN max_delivery_count SET DEFAULT {maxDeliveryCount}";
        await command.ExecuteNonQueryAsync(TestToken);
    }

    private static async Task<int> CountMessagesAsync(DatabaseContext db)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*)::int FROM mocha_message";
        return (int)(await command.ExecuteScalarAsync(TestToken))!;
    }

    private static ReceiveMiddlewareConfiguration FailFirstDelivery()
    {
        var deliveries = 0;

        return new ReceiveMiddlewareConfiguration(
            (factory, next) => factory.Endpoint.Name != "orders"
                ? next
                : async context =>
                {
                    if (Interlocked.Increment(ref deliveries) == 1)
                    {
                        throw new InvalidOperationException("The receive pipeline failed.");
                    }

                    await next(context);
                },
            "FailFirstDelivery");
    }

    // Subscribes the queue to whatever the orders queue is subscribed to.
    private static async Task SubscribeToOrdersAsync(DatabaseContext db, string queue)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO mocha_queue_subscription (source_id, destination_id)
            SELECT s.source_id, q.id
            FROM mocha_queue_subscription s, mocha_queue q
            WHERE q.name = @queue
              AND s.destination_id = (SELECT id FROM mocha_queue WHERE name = 'orders')
            """;
        command.Parameters.AddWithValue("queue", queue);
        await command.ExecuteNonQueryAsync(TestToken);
    }

    private sealed class HandledOrders
    {
        public ConcurrentQueue<string> Ids { get; } = new();
    }

    private sealed class RecordedOrderHandler(HandledOrders handled) : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            handled.Ids.Enqueue(message.OrderId);
            return default;
        }
    }

    // Holds the receiver in the report of the first release until the test resumes it.
    private sealed class HoldFirstRelease
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly ManualResetEventSlim _resumed = new();

        public TaskCompletionSource Reported { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Resume() => _resumed.Set();

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.Released && Reported.TrySetResult())
            {
                _resumed.Wait(TestContext.Current.CancellationToken);
            }
        }
    }
}
