using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Mocha.Transport.Postgres.Middlewares;
using Mocha.Transport.Postgres.Tasks;
using Mocha.Transport.Postgres.Tests.Helpers;
using Npgsql;
using static Mocha.MessageDeliveryKind;

namespace Mocha.Transport.Postgres.Tests.Behaviors;

[Collection("Postgres")]
public sealed class PostgresTransportContractTests(PostgresFixture fixture) : TransportContractTests
{
    private const string Queue = $"/q/{OrdersQueue}";
    private const string ErrorQueue = $"/q/{OrdersErrorQueue}";
    private const string Poison = "poison";
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(60);

    protected override async Task<ContractBus> CreateBusAsync(
        ContractTopology topology,
        Action<IMessageBusHostBuilder> configure)
    {
        var db = await CreateDatabaseAsync();
        return CreateBus(db, configure, t => Configure(t, topology), db.DisposeAsync);
    }

    [Fact]
    public async Task Receive_Should_ReportReleasedThenAcknowledged_When_ReceivePipelineThrowsOnce()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var middleware = new PoisonMiddleware(failures: 1);
        await using var bus = await StartAsync(db, recorder, middleware, ErrorQueueMode.Default);

        // act
        await PublishAsync(bus, Poison);
        await recorder.WaitAsync(Released, Queue, 1, TestToken);
        await MakeMessagesDueAsync(db);
        await recorder.WaitAsync(Acknowledged, Queue, 1, TestToken);

        // assert
        var messageId = recorder.Of(TransportSending).Single().MessageId!;
        var released = recorder.Of(Released).Single();
        Assert.Equal(
            [$"Acknowledged {Queue}", $"Enqueued {Queue}", $"Released {Queue}"],
            QueueFacts(recorder, messageId));
        Assert.IsType<InvalidOperationException>(released.Exception);
        Assert.False(released.HasContext);
        Assert.True(released.Sequence < recorder.Of(Acknowledged).Single().Sequence);
    }

    [Fact]
    public async Task Receive_Should_ReportMoveThenAcknowledgeSource_When_MaxDeliveryCountIsReached()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var middleware = new PoisonMiddleware();
        await using var bus = await StartAsync(db, recorder, middleware, ErrorQueueMode.Default);
        await SetMaxDeliveryCountAsync(db, 1);

        // act
        await PublishAsync(bus, Poison);
        await recorder.WaitAsync(Acknowledged, Queue, 1, TestToken);

        // assert
        var messageId = recorder.Of(TransportSending).Single().MessageId!;
        var moved = recorder.Of(DeadLettered).Single();
        Assert.Equal(
            [$"Acknowledged {Queue}", $"DeadLettered {ErrorQueue}", $"Enqueued {Queue}"],
            QueueFacts(recorder, messageId));
        Assert.IsType<InvalidOperationException>(moved.Exception);
        Assert.True(moved.Sequence < recorder.Of(Acknowledged).Single().Sequence);
        Assert.Equal([(OrdersErrorQueue, 0)], await ReadQueuedAsync(db));
    }

    [Fact]
    public async Task Receive_Should_ReportEnqueuedAtErrorQueue_When_MovedMessageIsConsumedThere()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var middleware = new PoisonMiddleware();
        await using var bus = await StartAsync(db, recorder, middleware, ErrorQueueMode.Consumed);
        await SetMaxDeliveryCountAsync(db, 1);

        // act
        await PublishAsync(bus, Poison);
        await recorder.WaitAsync(Acknowledged, ErrorQueue, 1, TestToken);
        await recorder.WaitAsync(Acknowledged, Queue, 1, TestToken);

        // assert
        var messageId = recorder.Of(TransportSending).Single().MessageId!;
        var facts = recorder.Facts
            .Where(f => f.MessageId == messageId && f.Address is not null)
            .Select(f => $"{f.Kind} {f.Queue}")
            .ToArray();
        var moved = facts.Where(f => f != $"Enqueued {Queue}" && f != $"Acknowledged {ErrorQueue}");
        Assert.Equal(
            [$"Enqueued {ErrorQueue}", $"DeadLettered {ErrorQueue}", $"Acknowledged {Queue}"],
            moved);
        Assert.Single(facts, f => f == $"Enqueued {Queue}");
        Assert.Single(facts, f => f == $"Acknowledged {ErrorQueue}");
    }

    [Fact]
    public async Task Receive_Should_ReportMoveWithMessageId_When_SweepMovesAnExhaustedMessage()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var middleware = new PoisonMiddleware();
        await using var bus = await StartAsync(db, recorder, middleware, ErrorQueueMode.Default);

        // act
        await InsertExhaustedMessageAsync(db, "swept");
        await recorder.WaitAsync(Acknowledged, Queue, 1, TestToken);

        // assert
        var facts = recorder.Facts.Where(f => f.MessageId == "swept").ToArray();
        Assert.Equal(
            [$"DeadLettered {ErrorQueue}", $"Acknowledged {Queue}"],
            facts.Select(f => $"{f.Kind} {f.Queue}"));
        Assert.All(facts, f => Assert.Null(f.Exception));
        Assert.Equal([(OrdersErrorQueue, 0)], await ReadQueuedAsync(db));
    }

    [Fact]
    public async Task Receive_Should_ReportEnqueuedAtErrorQueue_When_SweepMovesToAConsumedErrorQueue()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var middleware = new PoisonMiddleware();
        await using var bus = await StartAsync(db, recorder, middleware, ErrorQueueMode.Consumed);

        // act
        await InsertExhaustedMessageAsync(db, "swept");
        await recorder.WaitAsync(Acknowledged, ErrorQueue, 1, TestToken);
        await recorder.WaitAsync(Acknowledged, Queue, 1, TestToken);

        // assert
        var facts = recorder.Facts
            .Where(f => f.MessageId == "swept")
            .Select(f => $"{f.Kind} {f.Queue}")
            .ToArray();
        Assert.Equal(
            [$"Enqueued {ErrorQueue}", $"DeadLettered {ErrorQueue}", $"Acknowledged {Queue}"],
            facts.Where(f => f != $"Acknowledged {ErrorQueue}"));
        Assert.Single(facts, f => f == $"Acknowledged {ErrorQueue}");
    }

    [Fact]
    public async Task Receive_Should_ReportEveryMoveFact_When_ErrorQueueAcknowledgesBeforeTheSweepReports()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var gate = new ErrorQueueGate(recorder, TestToken);
        var middleware = new PoisonMiddleware();
        await using var bus = await StartAsync(db, gate, middleware, ErrorQueueMode.Consumed);

        // act
        await InsertExhaustedMessageAsync(db, "swept");
        await recorder.WaitAsync(Acknowledged, ErrorQueue, 1, TestToken);
        var held = SweptFacts(recorder);
        gate.Release();
        await recorder.WaitAsync(Acknowledged, Queue, 1, TestToken);

        // assert
        Assert.Equal([$"Acknowledged {ErrorQueue}"], held);
        Assert.Equal(
            [
                $"Acknowledged {ErrorQueue}",
                $"Enqueued {ErrorQueue}",
                $"DeadLettered {ErrorQueue}",
                $"Acknowledged {Queue}"
            ],
            SweptFacts(recorder));
    }

    [Fact]
    public async Task Receive_Should_ReportReleasedWithoutTerminalFact_When_MessageIsKeptAfterMaxDeliveryCount()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var middleware = new PoisonMiddleware();
        await using var bus = await StartAsync(db, recorder, middleware, ErrorQueueMode.Disabled);
        await SetMaxDeliveryCountAsync(db, 1);

        // act
        await PublishAsync(bus, Poison);
        await recorder.WaitAsync(Released, Queue, 1, TestToken);
        await MakeMessagesDueAsync(db);
        await PublishAsync(bus, "handled");
        await recorder.WaitAsync(Acknowledged, Queue, 1, TestToken);

        // assert
        var poisonId = recorder.Of(TransportSending)[0].MessageId!;
        var handledId = recorder.Of(TransportSending)[1].MessageId!;
        Assert.Equal([$"Enqueued {Queue}", $"Released {Queue}"], QueueFacts(recorder, poisonId));
        Assert.Equal([$"Acknowledged {Queue}", $"Enqueued {Queue}"], QueueFacts(recorder, handledId));
        Assert.IsType<InvalidOperationException>(recorder.Of(Released).Single().Exception);
        Assert.Equal([(OrdersQueue, 1)], await ReadQueuedAsync(db));
    }

    [Fact]
    public async Task Receive_Should_ReportSettlementFailedThenReleased_When_DeleteFails()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var middleware = new PoisonMiddleware(failures: 0);
        await using var bus = await StartAsync(db, recorder, middleware, ErrorQueueMode.Default);
        await ExecuteAsync(
            db,
            """
            CREATE FUNCTION reject_delete() RETURNS trigger AS $$
            BEGIN
                RAISE EXCEPTION 'delete rejected';
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER reject_delete BEFORE DELETE ON mocha_message
            FOR EACH ROW EXECUTE FUNCTION reject_delete();
            """);

        // act
        await PublishAsync(bus, "handled");
        await recorder.WaitAsync(Released, Queue, 1, TestToken);
        await ExecuteAsync(db, "DROP TRIGGER reject_delete ON mocha_message");
        await MakeMessagesDueAsync(db);
        await recorder.WaitAsync(Acknowledged, Queue, 1, TestToken);

        // assert
        var messageId = recorder.Of(TransportSending).Single().MessageId!;
        var settlement = recorder.Facts
            .Where(f => f.MessageId == messageId && f.Address is not null && f.Kind is not Enqueued)
            .Select(f => $"{f.Kind} {f.Queue}");
        var failed = recorder.Of(SettlementFailed).Single();
        Assert.Equal(
            [$"SettlementFailed {Queue}", $"Released {Queue}", $"Acknowledged {Queue}"],
            settlement);
        Assert.IsType<PostgresException>(failed.Exception);
        Assert.Same(failed.Exception, recorder.Of(Released).Single().Exception);
        Assert.Single(recorder.Of(Enqueued));
    }

    [Fact]
    public async Task StopAsync_Should_ReportNoSettlement_When_HandlerIsInterrupted()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var gate = new HandlerGate();
        await using var bus = CreateBus(
            db,
            b =>
            {
                b.Services.AddSingleton(gate);
                b.AddDiagnosticEventListener(recorder).AddEventHandler<BlockingOrderHandler>();
            },
            t => t.Endpoint(OrdersQueue).Handler<BlockingOrderHandler>(),
            static () => default);
        await bus.Runtime.StartAsync(TestToken);
        await PublishAsync(bus, "blocked");
        await gate.Entered.Task.WaitAsync(s_timeout, TestToken);

        // act
        await bus.Runtime.StopAsync(TestToken);

        // assert
        var messageId = recorder.Of(TransportSending).Single().MessageId!;
        Assert.Equal([$"Enqueued {Queue}"], QueueFacts(recorder, messageId));
        Assert.Single(recorder.Of(ReceiverStopped), f => f.Queue == Queue);
        Assert.Equal([(OrdersQueue, 0)], await ReadQueuedAsync(db));
    }

    [Fact]
    public async Task PublishAsync_Should_ReportTheSameQueueAddressOnBothHosts_When_HostsShareTheDatabase()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var consumerFacts = new DeliveryRecorder();
        var publisherFacts = new DeliveryRecorder();
        await using var consumer = await StartAsync(
            db,
            consumerFacts,
            new PoisonMiddleware(failures: 0),
            ErrorQueueMode.Default);
        await using var publisher = CreateBus(
            db,
            b => b.AddDiagnosticEventListener(publisherFacts),
            static _ => { },
            static () => default);
        await publisher.Runtime.StartAsync(TestToken);

        // act
        await PublishAsync(publisher, "shared");
        await consumerFacts.WaitAsync(Acknowledged, Queue, 1, TestToken);

        // assert
        var enqueued = publisherFacts.Of(Enqueued).Single();
        var acknowledged = consumerFacts.Of(Acknowledged).Single();
        Assert.Equal(enqueued.Address, acknowledged.Address);
        Assert.Equal(enqueued.MessageId, acknowledged.MessageId);
        Assert.Contains(consumerFacts.Of(ReceiverStarted), f => f.Address == enqueued.Address);
        Assert.Empty(consumerFacts.Of(Enqueued));
        Assert.Empty(publisherFacts.Of(Acknowledged));
    }

    [Fact]
    public async Task ScheduleSendAsync_Should_ReportEnqueuedWithToken_When_ScheduledTimeIsDue()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        await using var bus = await StartScheduledAsync(db, recorder);
        var due = TimeProvider.System.GetUtcNow().AddMinutes(-1);
        var message = new ProcessPayment { OrderId = "scheduled", Amount = 1 };
        string? token = null;

        // act
        await bus.DispatchAsync(
            async b => token = (await b.ScheduleSendAsync(message, due, TestToken)).Token);
        await recorder.WaitAsync(Acknowledged, 1, TestToken);

        // assert
        var enqueued = recorder.Of(Enqueued).Single();
        var acknowledged = recorder.Of(Acknowledged).Single();
        Assert.Equal((token, due), (enqueued.Token, enqueued.ScheduledTime!.Value));
        Assert.Equal(
            (enqueued.MessageId, enqueued.Address),
            (acknowledged.MessageId, acknowledged.Address));
        Assert.Equal([token], recorder.Of(Scheduled).Select(f => f.Token));
        Assert.Empty(recorder.Of(ScheduleReleased));
    }

    [Fact]
    public async Task SchedulePublishAsync_Should_ReportEnqueuedWithTokenPerQueue_When_TwoQueuesSubscribe()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        await using var bus = await StartScheduledAsync(db, recorder);
        var due = TimeProvider.System.GetUtcNow().AddMinutes(-1);
        var message = new OrderCreated { OrderId = "scheduled" };
        string? token = null;

        // act
        await bus.DispatchAsync(
            async b => token = (await b.SchedulePublishAsync(message, due, TestToken)).Token);
        await recorder.WaitAsync(Acknowledged, 2, TestToken);

        // assert
        var enqueued = recorder.Of(Enqueued);
        var acknowledged = recorder.Of(Acknowledged);
        Assert.Equal(2, enqueued.Select(f => f.Address).Distinct().Count());
        Assert.Equal(
            [(token, due), (token, due)],
            enqueued.Select(f => (f.Token, f.ScheduledTime!.Value)));
        Assert.Equal(
            enqueued.Select(f => (f.MessageId, f.Queue)).Order(),
            acknowledged.Select(f => (f.MessageId, f.Queue)).Order());
        Assert.Equal([token], recorder.Of(Scheduled).Select(f => f.Token));
        Assert.Empty(recorder.Of(ScheduleReleased));
    }

    [Fact]
    public async Task CancelScheduledMessageAsync_Should_ReportScheduleCancelledWithToken_When_CopiesAreQueued()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        await using var bus = await StartScheduledAsync(db, recorder);
        var due = TimeProvider.System.GetUtcNow().AddDays(1);
        var message = new OrderCreated { OrderId = "cancelled" };
        string? token = null;
        await bus.DispatchAsync(
            async b => token = (await b.SchedulePublishAsync(message, due, TestToken)).Token);
        var cancelled = false;

        // act
        await bus.DispatchAsync(
            async b => cancelled = await b.CancelScheduledMessageAsync(token!, TestToken));

        // assert
        Assert.True(cancelled);
        Assert.Equal([token, token], recorder.Of(Enqueued).Select(f => f.Token));
        Assert.Equal([token], recorder.Of(ScheduleCancelled).Select(f => f.Token));
        Assert.Empty(recorder.Of(Acknowledged, Discarded, ScheduleReleased));
        Assert.Empty(await ReadQueuedAsync(db));
    }

    [Fact]
    public async Task QueueOverflowCleanup_Should_ReportDiscardedForUnleasedMessages_When_QueueExceedsItsLimit()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        await using var bus = CreateBus(
            db,
            b => b.AddDiagnosticEventListener(recorder),
            t => Configure(t, ContractTopology.UnconsumedQueue),
            static () => default);
        await bus.Runtime.StartAsync(TestToken);
        var transport = (PostgresMessagingTransport)bus.Transport;
        await InsertMessagesAsync(
            db,
            ("oldest", "NULL", "NULL"),
            ("leased", "gen_random_uuid()", "NULL"),
            ("newest", "NULL", "NULL"));
        var task = new QueueOverflowCleanupTask(
            transport.ConnectionManager,
            new PostgresSchemaOptions(),
            NullLogger.Instance,
            new PostgresDroppedMessageReporter(transport, transport.Observers!),
            messageLimit: 1);

        // act
        await RunAsync(task);

        // assert
        var discarded = recorder.Of(Discarded).Single();
        Assert.Equal("oldest", discarded.MessageId);
        Assert.Equal($"/q/{UnconsumedQueue}", discarded.Queue);
        Assert.Equal([(UnconsumedQueue, 0)], await ReadQueuedAsync(db));
    }

    [Fact]
    public async Task MessageCleanup_Should_ReportDiscarded_When_MessageHasExpired()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        await using var bus = CreateBus(
            db,
            b => b.AddDiagnosticEventListener(recorder),
            t => Configure(t, ContractTopology.UnconsumedQueue),
            static () => default);
        await bus.Runtime.StartAsync(TestToken);
        var transport = (PostgresMessagingTransport)bus.Transport;
        await InsertMessagesAsync(
            db,
            ("expired", "NULL", "now() - INTERVAL '1 hour'"),
            ("current", "NULL", "NULL"));
        var task = new MessageCleanupTask(
            transport.ConnectionManager,
            new PostgresSchemaOptions(),
            NullLogger.Instance,
            new PostgresDroppedMessageReporter(transport, transport.Observers!));

        // act
        await RunAsync(task);

        // assert
        var discarded = recorder.Of(Discarded).Single();
        Assert.Equal("expired", discarded.MessageId);
        Assert.Equal($"/q/{UnconsumedQueue}", discarded.Queue);
        Assert.Equal([(UnconsumedQueue, 0)], await ReadQueuedAsync(db));
    }

    private Task<DatabaseContext> CreateDatabaseAsync()
        => fixture.CreateDatabaseAsync($"contract_{Guid.NewGuid():N}");

    private async Task<ContractBus> StartAsync(
        DatabaseContext db,
        IMessagingDiagnosticEventListener listener,
        PoisonMiddleware middleware,
        ErrorQueueMode errorQueue)
    {
        var bus = CreateBus(
            db,
            b =>
            {
                b.AddDiagnosticEventListener(listener).AddEventHandler<FirstOrderHandler>();

                if (errorQueue == ErrorQueueMode.Consumed)
                {
                    b.AddConsumer<OrderErrorConsumer>();
                }
            },
            t =>
            {
                t.UseReceive(middleware.Create(), after: PostgresReceiveMiddlewares.Parsing.Key);
                var endpoint = t.Endpoint(OrdersQueue).Handler<FirstOrderHandler>().MaxConcurrency(1);

                if (errorQueue == ErrorQueueMode.Disabled)
                {
                    endpoint.DisableFaultEndpoint();
                }

                if (errorQueue == ErrorQueueMode.Consumed)
                {
                    t.Queue(OrdersErrorQueue).Kind(ReceiveEndpointKind.Error).Consumer<OrderErrorConsumer>();
                }
            },
            static () => default);

        await bus.Runtime.StartAsync(TestToken);
        return bus;
    }

    private static async Task<ContractBus> StartScheduledAsync(
        DatabaseContext db,
        DeliveryRecorder recorder)
    {
        var bus = CreateBus(
            db,
            b => b.AddDiagnosticEventListener(recorder)
                .AddEventHandler<FirstOrderHandler>()
                .AddEventHandler<SecondOrderHandler>()
                .AddRequestHandler<PaymentHandler>(),
            static _ => { },
            static () => default);

        await bus.Runtime.StartAsync(TestToken);
        return bus;
    }

    private static ContractBus CreateBus(
        DatabaseContext db,
        Action<IMessageBusHostBuilder> configure,
        Action<IPostgresMessagingTransportDescriptor> configureTransport,
        Func<ValueTask> cleanup)
    {
        var builder = new ServiceCollection().AddMessageBus();
        configure(builder);
        builder.AddPostgres(
            t =>
            {
                t.ConnectionString(db.ConnectionString);
                configureTransport(t);
            });

        return new ContractBus(builder.Services.BuildServiceProvider(), cleanup);
    }

    private static void Configure(IPostgresMessagingTransportDescriptor transport, ContractTopology topology)
    {
        switch (topology)
        {
            case ContractTopology.UnconsumedQueue:
                transport.DeclareQueue(UnconsumedQueue);
                transport
                    .DispatchEndpoint("contract-unconsumed-dispatch")
                    .ToQueue(UnconsumedQueue)
                    .Send<ProcessPayment>();
                break;

            case ContractTopology.UnhandledMessage:
                transport.Endpoint(OrdersQueue).Handler<FirstOrderHandler>();
                transport
                    .DispatchEndpoint("contract-unhandled-dispatch")
                    .ToQueue(OrdersQueue)
                    .Send<ProcessPayment>();
                break;

            case ContractTopology.NoErrorQueue:
                transport.Endpoint(OrdersQueue).Handler<FailingOrderHandler>().DisableFaultEndpoint();
                break;

            case ContractTopology.UnconsumedErrorQueue:
                transport.Endpoint(OrdersQueue).Handler<FailingOrderHandler>();
                break;

            case ContractTopology.ConsumedErrorQueue:
                transport.Endpoint(OrdersQueue).Handler<FailingOrderHandler>();
                transport
                    .Queue(OrdersErrorQueue)
                    .Kind(ReceiveEndpointKind.Error)
                    .Consumer<OrderErrorConsumer>();
                break;
        }
    }

    private static Task RunAsync(PostgresBackgroundTask task)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var execute = task.GetType().GetMethod("ExecuteAsync", flags)!;
        return (Task)execute.Invoke(task, [TestToken])!;
    }

    private static Task InsertMessagesAsync(
        DatabaseContext db,
        params (string MessageId, string ConsumerId, string ExpirationTime)[] messages)
    {
        var values = string.Join(
            ", ",
            messages.Select(
                (m, i) => $"('{m.MessageId}', ({m.ConsumerId})::uuid, ({m.ExpirationTime})::timestamptz, {i})"));

        return ExecuteAsync(
            db,
            $"""
            INSERT INTO mocha_message
                (body, headers, queue_id, consumer_id, expiration_time, sent_time, scheduled_time)
            SELECT
                '\x7b7d',
                jsonb_build_object('messageId', v.id),
                q.id,
                v.consumer_id,
                v.expiration_time,
                now() + v.position * INTERVAL '1 second',
                now() + INTERVAL '1 day'
            FROM (VALUES {values}) AS v(id, consumer_id, expiration_time, position)
            JOIN mocha_queue q ON q.name = '{UnconsumedQueue}'
            """);
    }

    private static string[] SweptFacts(DeliveryRecorder recorder)
        =>
        [
            .. recorder.Facts
                .Where(f => f.MessageId == "swept")
                .Select(f => $"{f.Kind} {f.Queue}")
        ];

    private static Task InsertExhaustedMessageAsync(DatabaseContext db, string messageId)
    {
        return ExecuteAsync(
            db,
            $$"""
            INSERT INTO mocha_message (body, headers, queue_id, delivery_count, last_delivered)
            SELECT '\x7b7d', '{"messageId":"{{messageId}}"}', id, 10, now() - INTERVAL '1 hour'
            FROM mocha_queue
            WHERE name = '{{OrdersQueue}}';
            SELECT pg_notify('mocha_queue_changed', '{{OrdersQueue}}');
            """);
    }

    private static Task SetMaxDeliveryCountAsync(DatabaseContext db, int maxDeliveryCount)
        => ExecuteAsync(
            db,
            $"ALTER TABLE mocha_message ALTER COLUMN max_delivery_count SET DEFAULT {maxDeliveryCount}");

    private static Task MakeMessagesDueAsync(DatabaseContext db)
        => ExecuteAsync(
            db,
            $"""
            UPDATE mocha_message
            SET last_delivered = now() - INTERVAL '3 hours'
            WHERE last_delivered IS NOT NULL;
            SELECT pg_notify('mocha_queue_changed', '{OrdersQueue}');
            """);

    private static async Task ExecuteAsync(DatabaseContext db, string sql)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(TestToken);
    }

    private static async Task<(string Queue, int DeliveryCount)[]> ReadQueuedAsync(DatabaseContext db)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT q.name, m.delivery_count
            FROM mocha_message m
            JOIN mocha_queue q ON q.id = m.queue_id
            WHERE m.consumer_id IS NULL
            ORDER BY q.name, m.delivery_count
            """;
        await using var reader = await command.ExecuteReaderAsync(TestToken);
        var messages = new List<(string, int)>();
        while (await reader.ReadAsync(TestToken))
        {
            messages.Add((reader.GetString(0), reader.GetInt32(1)));
        }

        return [.. messages];
    }

    private enum ErrorQueueMode
    {
        Default,
        Disabled,
        Consumed
    }

    public sealed class HandlerGate
    {
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class BlockingOrderHandler(HandlerGate gate) : IEventHandler<OrderCreated>
    {
        public async ValueTask HandleAsync(OrderCreated message, CancellationToken cancellationToken)
        {
            gate.Entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }

    private sealed class ErrorQueueGate(
        DeliveryRecorder recorder,
        CancellationToken cancellationToken)
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly ManualResetEventSlim _released = new();

        public void Release() => _released.Set();

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind is Enqueued && delivery.Address?.AbsolutePath == ErrorQueue)
            {
                _released.Wait(s_timeout, cancellationToken);
            }

            recorder.OnDelivery(delivery);
        }
    }

    private sealed class PoisonMiddleware(int failures = int.MaxValue)
    {
        private int _remaining = failures;

        public ReceiveMiddlewareConfiguration Create()
        {
            return new ReceiveMiddlewareConfiguration(
                (factoryContext, next) =>
                    factoryContext.Endpoint.Name != OrdersQueue
                        ? next
                        : async context =>
                        {
                            if (context.Envelope is { } envelope
                                && envelope.Body.Span.IndexOf("poison"u8) >= 0
                                && Interlocked.Decrement(ref _remaining) >= 0)
                            {
                                throw new InvalidOperationException("The receive pipeline failed.");
                            }

                            await next(context);
                        },
                "contract-poison");
        }
    }
}
